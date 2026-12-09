using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// An airport information pylon beside each entrance: a free-standing display on two legs with a bezel, a back box and a light
/// strip, set well off the wall. Its screen changes by itself, a page every few seconds: the busiest routes, the busiest
/// airports, a map of the routes (a picture drawn in code) and a summary of the network. It is made at runtime from the data in
/// memory and stays inside the app (nothing is written or logged; the map texture is never saved). Adds itself when the scene
/// has the ExpoHall. Built once per load: a replay or a live day does not refresh it.
/// </summary>
public class HallBoard : MonoBehaviour
{
    [Tooltip("Routes and airports listed on a page.")]
    public int rows = 8;
    [Tooltip("Where the pylons stand: sideways from the entrance's middle, height of the screen's centre, in front of the wall (m).")]
    public Vector3 placement = new Vector3(6.4f, 2.5f, 1.6f);
    [Tooltip("Seconds a page stays on the screen.")]
    public float pageSeconds = 8f;
    [Tooltip("Cross-fade between two pages (s). With Reduce motion the pages change in one cut.")]
    public float fadeSeconds = 0.6f;

    private static readonly Vector2 Size = new Vector2(1500f, 1000f); // 1.5 x 1 m before scaling
    private const float Scale = 2.2f;
    private const int MapWidth = 1380, MapHeight = 740;
    private const int MapArcs = 350;
    private const int PageCount = 4;
    private static readonly Color Amber = new Color(1f, 0.76f, 0.28f);
    private static readonly Color Cyan = new Color(0.3f, 0.75f, 1f);

    private sealed class Row { public string fromCode, fromName, toCode, toName; public int value; }
    private sealed class Stop { public string code, name; public int value; }
    private sealed class Info
    {
        public readonly List<Row> routes = new List<Row>();
        public readonly List<Stop> airports = new List<Stop>();
        public readonly List<KeyValuePair<string, Vector2>> labels = new List<KeyValuePair<string, Vector2>>(); // code, pixel on the map
        public int airportCount, routeCount;
        public long flights;
        public Texture2D map;
        public string credit = "";
    }

    private sealed class Board
    {
        public GameObject root;
        public readonly List<CanvasGroup> pages = new List<CanvasGroup>();
        public readonly List<Image> dots = new List<Image>();
    }

    private readonly List<Board> boards = new List<Board>();
    private readonly List<Material> materials = new List<Material>();
    private Info info;
    private GraphLoader graph;
    private int page, previous = -1;
    private float changedAt;

    /// <summary>Routes written on the first page of each board (0 until the graph is loaded).</summary>
    public int RowCount { get; private set; }

    /// <summary>Pages that come round on each screen.</summary>
    public int Pages => PageCount;

    /// <summary>The page shown now (the one fading in during a change).</summary>
    public int CurrentPage => page;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AddToScene()
    {
        if (GameObject.Find("ExpoHall") == null || FindFirstObjectByType<HallBoard>() != null) return;
        if (FindFirstObjectByType<GraphLoader>() == null) return;
        new GameObject("HallBoard").AddComponent<HallBoard>();
    }

    private void Update()
    {
        if (info == null)
        {
            if (graph == null) graph = FindFirstObjectByType<GraphLoader>();
            if (graph == null || !graph.IsLoaded) return;
            Build();
            return;
        }
        if (boards.Count == 0) return;
        float now = Time.unscaledTime;
        if (now - changedAt >= pageSeconds)
        {
            previous = page;
            page = (page + 1) % PageCount;
            changedAt = now;
        }
        bool cut = Comfort.ReduceMotion || fadeSeconds <= 0f;
        float f = cut ? 1f : Mathf.Clamp01((now - changedAt) / fadeSeconds);
        if (f >= 1f) previous = -1;
        foreach (Board board in boards) Show(board, f);
    }

    private void Show(Board board, float f)
    {
        for (int i = 0; i < board.pages.Count; i++)
        {
            float alpha = i == page ? f : i == previous ? 1f - f : 0f;
            CanvasGroup group = board.pages[i];
            group.alpha = alpha;
            bool visible = alpha > 0.001f;
            if (group.gameObject.activeSelf != visible) group.gameObject.SetActive(visible);
        }
        for (int i = 0; i < board.dots.Count; i++) board.dots[i].color = i == page ? Amber : new Color(1f, 1f, 1f, 0.25f);
    }

    private void OnDestroy() => Clear();

    private void Clear()
    {
        foreach (Board board in boards) if (board.root != null) Destroy(board.root);
        boards.Clear();
        foreach (Material m in materials) if (m != null) Destroy(m);
        materials.Clear();
        if (info != null && info.map != null) Destroy(info.map);
        info = null;
    }

    // ---- Data ---------------------------------------------------------------------

    private void Build()
    {
        GameObject hall = GameObject.Find("ExpoHall");
        if (hall == null) { enabled = false; return; }
        info = Collect();
        RowCount = info.routes.Count;
        foreach (string name in new[] { "Entrance_90", "Entrance_270" })
        {
            Transform entrance = hall.transform.Find(name);
            Renderer renderer = entrance != null ? entrance.GetComponentInChildren<Renderer>() : null;
            if (renderer == null) continue;
            Vector3 door = renderer.bounds.center;
            Vector3 outward = Vector3.ProjectOnPlane(door, Vector3.up).normalized;
            Vector3 side = Vector3.Cross(Vector3.up, outward);
            Vector3 position = new Vector3(door.x, placement.y, door.z) + side * placement.x - outward * placement.z;
            boards.Add(MakeBoard(position, Quaternion.LookRotation(outward)));
        }
        changedAt = Time.unscaledTime;
        foreach (Board board in boards) Show(board, 1f);
    }

    private Info Collect()
    {
        var result = new Info { credit = DataSource.Credit(graph) };
        var edges = new List<GraphEdge>();
        foreach (GraphEdge edge in graph.Edges)
        {
            if (!graph.Nodes.ContainsKey(edge.sourceId) || !graph.Nodes.ContainsKey(edge.targetId)) continue;
            edges.Add(edge);
            result.flights += edge.weight;
        }
        edges.Sort((a, b) => b.weight.CompareTo(a.weight));
        result.routeCount = edges.Count;
        for (int i = 0; i < edges.Count && i < rows; i++)
        {
            GraphNode from = graph.Nodes[edges[i].sourceId], to = graph.Nodes[edges[i].targetId];
            result.routes.Add(new Row { fromCode = from.ShortCode, fromName = Name(from), toCode = to.ShortCode, toName = Name(to), value = edges[i].weight });
        }

        var nodes = new List<GraphNode>(graph.Nodes.Values);
        nodes.Sort((a, b) => b.value.CompareTo(a.value));
        result.airportCount = nodes.Count;
        for (int i = 0; i < nodes.Count && i < rows; i++)
        {
            result.airports.Add(new Stop { code = nodes[i].ShortCode, name = Name(nodes[i]), value = nodes[i].value });
        }

        // The map: airports as dots, the busiest routes as arcs.
        var index = new Dictionary<string, int>();
        var lonLat = new List<Vector2>();
        var sizes = new List<float>();
        var codes = new List<string>();
        int most = Mathf.Max(1, nodes.Count > 0 ? nodes[0].value : 1);
        foreach (GraphNode node in nodes)
        {
            if (Mathf.Approximately(node.lat, 0f) && Mathf.Approximately(node.lon, 0f)) continue;
            index[node.id] = lonLat.Count;
            lonLat.Add(new Vector2(node.lon, node.lat));
            sizes.Add(Mathf.Sqrt((float)node.value / most));
            codes.Add(node.ShortCode);
        }
        var arcs = new List<Vector3>(); // from index, to index, weight
        for (int i = 0; i < edges.Count && arcs.Count < MapArcs; i++)
        {
            if (index.TryGetValue(edges[i].sourceId, out int a) && index.TryGetValue(edges[i].targetId, out int b))
            {
                arcs.Add(new Vector3(a, b, edges[i].weight));
            }
        }
        float topWeight = edges.Count > 0 ? Mathf.Max(1, edges[0].weight) : 1f;
        result.map = DrawMap(lonLat, sizes, codes, arcs, topWeight, result.labels);
        return result;
    }

    private static string Name(GraphNode node)
    {
        string name = node.label ?? "";
        int bracket = name.LastIndexOf('(');
        return bracket > 0 ? name.Substring(0, bracket).Trim() : name;
    }

    // ---- The map picture ----------------------------------------------------------

    private static Texture2D DrawMap(List<Vector2> lonLat, List<float> sizes, List<string> codes, List<Vector3> arcs,
                                     float topWeight, List<KeyValuePair<string, Vector2>> labels)
    {
        var texture = new Texture2D(MapWidth, MapHeight, TextureFormat.RGBA32, false)
        {
            name = "Hall Board Map (runtime)",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };
        var pixels = new Color[MapWidth * MapHeight];
        var background = new Color(0.015f, 0.022f, 0.04f, 1f);
        for (int i = 0; i < pixels.Length; i++) pixels[i] = background;
        if (lonLat.Count < 2)
        {
            texture.SetPixels(pixels);
            texture.Apply(false, true);
            return texture;
        }

        // The view: the middle 96 % of the airports, so one far island does not shrink everything.
        var lons = new List<float>();
        var lats = new List<float>();
        foreach (Vector2 p in lonLat) { lons.Add(p.x); lats.Add(p.y); }
        lons.Sort();
        lats.Sort();
        int lo = Mathf.FloorToInt(lons.Count * 0.02f), hi = Mathf.Max(lo + 1, Mathf.CeilToInt(lons.Count * 0.98f) - 1);
        float minLon = lons[lo], maxLon = lons[hi], minLat = lats[lo], maxLat = lats[hi];
        float midLon = (minLon + maxLon) * 0.5f, midLat = (minLat + maxLat) * 0.5f;
        float cos = Mathf.Max(0.2f, Mathf.Cos(midLat * Mathf.Deg2Rad));
        float spanX = Mathf.Max(0.5f, (maxLon - minLon) * cos), spanY = Mathf.Max(0.5f, maxLat - minLat);
        float scale = Mathf.Min((MapWidth - 80f) / spanX, (MapHeight - 80f) / spanY);
        Vector2 ToPixel(Vector2 p) => new Vector2(MapWidth * 0.5f + (p.x - midLon) * cos * scale, MapHeight * 0.5f + (p.y - midLat) * scale);

        // A faint grid every 10 degrees.
        for (float lon = Mathf.Ceil(minLon / 10f) * 10f - 20f; lon <= maxLon + 20f; lon += 10f)
        {
            int x = Mathf.RoundToInt(ToPixel(new Vector2(lon, midLat)).x);
            if (x >= 0 && x < MapWidth) for (int y = 0; y < MapHeight; y++) pixels[y * MapWidth + x] += new Color(0.05f, 0.07f, 0.1f, 0f);
        }
        for (float lat = Mathf.Ceil(minLat / 10f) * 10f - 20f; lat <= maxLat + 20f; lat += 10f)
        {
            int y = Mathf.RoundToInt(ToPixel(new Vector2(midLon, lat)).y);
            if (y >= 0 && y < MapHeight) for (int x = 0; x < MapWidth; x++) pixels[y * MapWidth + x] += new Color(0.05f, 0.07f, 0.1f, 0f);
        }

        // The routes: curved, the busier the brighter.
        foreach (Vector3 arc in arcs)
        {
            Vector2 a = ToPixel(lonLat[(int)arc.x]), b = ToPixel(lonLat[(int)arc.y]);
            float length = Vector2.Distance(a, b);
            if (length < 2f) continue;
            Vector2 mid = (a + b) * 0.5f + new Vector2(-(b.y - a.y), b.x - a.x) * 0.16f;
            float strength = Mathf.Lerp(0.12f, 0.55f, Mathf.Sqrt(arc.z / topWeight));
            int steps = Mathf.CeilToInt(length * 1.6f);
            for (int i = 0; i <= steps; i++)
            {
                float t = (float)i / steps, u = 1f - t;
                Vector2 p = u * u * a + 2f * u * t * mid + t * t * b;
                Splat(pixels, p.x, p.y, new Color(Cyan.r, Cyan.g, Cyan.b, 0f) * strength);
            }
        }

        // The airports: amber dots, the busiest the biggest.
        for (int i = 0; i < lonLat.Count; i++)
        {
            Vector2 p = ToPixel(lonLat[i]);
            float radius = 2f + 8f * sizes[i];
            int x0 = Mathf.Max(0, Mathf.FloorToInt(p.x - radius - 1f)), x1 = Mathf.Min(MapWidth - 1, Mathf.CeilToInt(p.x + radius + 1f));
            int y0 = Mathf.Max(0, Mathf.FloorToInt(p.y - radius - 1f)), y1 = Mathf.Min(MapHeight - 1, Mathf.CeilToInt(p.y + radius + 1f));
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), p);
                    float k = Mathf.Clamp01((radius + 0.5f - d) / 1.5f); // soft edge
                    if (k <= 0f) continue;
                    Color c = pixels[y * MapWidth + x];
                    pixels[y * MapWidth + x] = Color.Lerp(c, Amber, k * Mathf.Lerp(0.55f, 1f, sizes[i]));
                }
            }
            if (i < 6) labels.Add(new KeyValuePair<string, Vector2>(codes[i], p));
        }
        for (int i = 0; i < pixels.Length; i++) pixels[i].a = 1f;
        texture.SetPixels(pixels);
        texture.Apply(false, true);
        return texture;
    }

    // Adds `color` at a point, shared between the four pixels around it.
    private static void Splat(Color[] pixels, float x, float y, Color color)
    {
        int x0 = Mathf.FloorToInt(x - 0.5f), y0 = Mathf.FloorToInt(y - 0.5f);
        float fx = x - 0.5f - x0, fy = y - 0.5f - y0;
        for (int dy = 0; dy <= 1; dy++)
        {
            for (int dx = 0; dx <= 1; dx++)
            {
                int px = x0 + dx, py = y0 + dy;
                if (px < 0 || py < 0 || px >= MapWidth || py >= MapHeight) continue;
                float w = (dx == 0 ? 1f - fx : fx) * (dy == 0 ? 1f - fy : fy);
                pixels[py * MapWidth + px] += color * w;
            }
        }
    }

    // ---- One pylon ----------------------------------------------------------------

    private Board MakeBoard(Vector3 position, Quaternion rotation)
    {
        var board = new Board { root = new GameObject("Departure Board") };
        board.root.transform.SetPositionAndRotation(position, rotation);

        // The housing (local +Z points to the wall behind the screen).
        float floor = Physics.Raycast(position, Vector3.down, out RaycastHit hit, 6f) ? hit.point.y : 0f;
        float drop = position.y - floor;
        Material metal = Material(new Color(0.06f, 0.065f, 0.08f), 0.7f, 0.55f, null);
        Material strip = Material(new Color(0.1f, 0.08f, 0.04f), 0f, 0.3f, Amber * 2.2f);
        const float width = 3.3f, height = 2.2f, frame = 0.1f;
        Part(board.root.transform, "Bezel Top", metal, new Vector3(width + frame * 2f, frame, 0.2f), new Vector3(0f, height * 0.5f + frame * 0.5f, 0.1f));
        Part(board.root.transform, "Bezel Bottom", metal, new Vector3(width + frame * 2f, frame, 0.2f), new Vector3(0f, -height * 0.5f - frame * 0.5f, 0.1f));
        Part(board.root.transform, "Bezel Left", metal, new Vector3(frame, height, 0.2f), new Vector3(-width * 0.5f - frame * 0.5f, 0f, 0.1f));
        Part(board.root.transform, "Bezel Right", metal, new Vector3(frame, height, 0.2f), new Vector3(width * 0.5f + frame * 0.5f, 0f, 0.1f));
        Part(board.root.transform, "Back Plate", metal, new Vector3(width, height, 0.04f), new Vector3(0f, 0f, 0.06f));
        Part(board.root.transform, "Back Box", metal, new Vector3(2.4f, 1.5f, 0.3f), new Vector3(0f, 0f, 0.25f));
        Part(board.root.transform, "Light Strip", strip, new Vector3(width + frame * 2f, 0.05f, 0.14f), new Vector3(0f, height * 0.5f + frame + 0.03f, 0.1f));
        foreach (float x in new[] { -1.0f, 1.0f })
        {
            float top = height * 0.5f - 0.1f;
            Part(board.root.transform, "Leg", metal, new Vector3(0.14f, drop + top, 0.22f), new Vector3(x, (top - drop) * 0.5f, 0.2f));
            Part(board.root.transform, "Foot", metal, new Vector3(0.5f, 0.04f, 0.7f), new Vector3(x, -drop + 0.02f, 0.2f));
        }

        // The screen.
        Canvas canvas = UIKit.WorldCanvas("Screen", Size);
        canvas.transform.SetParent(board.root.transform, false);
        canvas.transform.localPosition = Vector3.zero;
        canvas.transform.localRotation = Quaternion.identity;
        canvas.transform.localScale *= Scale;
        Transform screen = canvas.transform;
        UIKit.Stretch(UIKit.Box(screen, "Background", new Color(0.015f, 0.02f, 0.035f, 1f), 28f).rectTransform);

        for (int i = 0; i < PageCount; i++)
        {
            RectTransform rect = UIKit.NewRect("Page " + (i + 1), screen);
            UIKit.Stretch(rect);
            CanvasGroup group = rect.gameObject.AddComponent<CanvasGroup>();
            group.interactable = false;
            group.blocksRaycasts = false;
            board.pages.Add(group);
            switch (i)
            {
                case 0: PageRoutes(rect); break;
                case 1: PageAirports(rect); break;
                case 2: PageMap(rect); break;
                default: PageSummary(rect); break;
            }
        }

        UIKit.Text(screen, info.credit, 24f, UIKit.MutedTextColor, 60f, Size.y - 64f, Size.x - 340f, 40f);
        float dotsX = Size.x - 60f - PageCount * 34f;
        for (int i = 0; i < PageCount; i++)
        {
            Image dot = UIKit.Box(screen, "Dot " + (i + 1), Color.white, 9f);
            UIKit.Place(dot.rectTransform, dotsX + i * 34f, Size.y - 56f, 18f, 18f);
            board.dots.Add(dot);
        }
        return board;
    }

    private Material Material(Color color, float metallic, float smoothness, Color? emission)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Standard");
        var material = new Material(shader) { name = "Hall Board (runtime)", color = color };
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", metallic);
        if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", smoothness);
        if (emission.HasValue)
        {
            material.EnableKeyword("_EMISSION");
            material.SetColor("_EmissionColor", emission.Value);
        }
        materials.Add(material);
        return material;
    }

    private static void Part(Transform parent, string name, Material material, Vector3 size, Vector3 localPosition)
    {
        GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);
        part.name = name;
        Destroy(part.GetComponent<Collider>()); // must never block XR rays or teleporting
        part.transform.SetParent(parent, false);
        part.transform.localPosition = localPosition;
        part.transform.localScale = size;
        Renderer r = part.GetComponent<Renderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    // ---- Pages --------------------------------------------------------------------

    private static void Title(Transform page, string title)
    {
        UIKit.Text(page, title, 76f, Amber, 60f, 40f, Size.x - 120f, 90f).fontStyle = FontStyles.Bold;
    }

    private void PageRoutes(Transform page)
    {
        Title(page, "BUSIEST ROUTES");
        UIKit.Text(page, "FROM", 34f, UIKit.MutedTextColor, 60f, 150f, 400f, 44f);
        UIKit.Text(page, "TO", 34f, UIKit.MutedTextColor, 610f, 150f, 400f, 44f);
        UIKit.Text(page, "FLIGHTS", 34f, UIKit.MutedTextColor, 1160f, 150f, 280f, 44f, TextAlignmentOptions.TopRight);
        float y = 208f;
        float rowHeight = Mathf.Min(84f, (Size.y - y - 90f) / Mathf.Max(1, info.routes.Count));
        for (int i = 0; i < info.routes.Count; i++)
        {
            Row row = info.routes[i];
            if (i % 2 == 0) UIKit.Place(UIKit.Box(page, "Row", new Color(1f, 1f, 1f, 0.05f), 8f).rectTransform, 40f, y, Size.x - 80f, rowHeight);
            Cell(page, row.fromCode, row.fromName, 60f, y, rowHeight);
            Cell(page, row.toCode, row.toName, 610f, y, rowHeight);
            UIKit.Text(page, Number(row.value), 48f, Amber, 1160f, y, 280f, rowHeight, TextAlignmentOptions.Right);
            y += rowHeight;
        }
    }

    private void PageAirports(Transform page)
    {
        Title(page, "BUSIEST AIRPORTS");
        UIKit.Text(page, "AIRPORT", 34f, UIKit.MutedTextColor, 60f, 150f, 400f, 44f);
        UIKit.Text(page, "FLIGHTS", 34f, UIKit.MutedTextColor, 1160f, 150f, 280f, 44f, TextAlignmentOptions.TopRight);
        float y = 208f;
        float rowHeight = Mathf.Min(84f, (Size.y - y - 90f) / Mathf.Max(1, info.airports.Count));
        float most = info.airports.Count > 0 ? Mathf.Max(1f, info.airports[0].value) : 1f;
        for (int i = 0; i < info.airports.Count; i++)
        {
            Stop stop = info.airports[i];
            if (i % 2 == 0) UIKit.Place(UIKit.Box(page, "Row", new Color(1f, 1f, 1f, 0.05f), 8f).rectTransform, 40f, y, Size.x - 80f, rowHeight);
            Cell(page, stop.code, stop.name, 60f, y, rowHeight);
            float bar = Mathf.Max(8f, 430f * stop.value / most);
            UIKit.Place(UIKit.Box(page, "Bar", new Color(Cyan.r, Cyan.g, Cyan.b, 0.85f), 8f).rectTransform, 680f, y + rowHeight * 0.3f, bar, rowHeight * 0.4f);
            UIKit.Text(page, Number(stop.value), 48f, Amber, 1160f, y, 280f, rowHeight, TextAlignmentOptions.Right);
            y += rowHeight;
        }
    }

    private void PageMap(Transform page)
    {
        Title(page, "ROUTE MAP");
        UIKit.Text(page, "The busiest routes between airports", 34f, UIKit.MutedTextColor, 700f, 62f, 740f, 44f, TextAlignmentOptions.TopRight);
        var rect = UIKit.NewRect("Map", page);
        UIKit.Place(rect, 60f, 150f, MapWidth, MapHeight);
        RawImage image = rect.gameObject.AddComponent<RawImage>();
        image.texture = info.map;
        image.raycastTarget = false;
        foreach (KeyValuePair<string, Vector2> label in info.labels)
        {
            TextMeshProUGUI text = UIKit.Text(page, label.Key, 30f, UIKit.TextColor, 60f + label.Value.x + 14f, 150f + (MapHeight - label.Value.y) - 20f, 120f, 40f);
            text.fontStyle = FontStyles.Bold;
            text.textWrappingMode = TextWrappingModes.NoWrap;
        }
    }

    private void PageSummary(Transform page)
    {
        Title(page, "THE NETWORK");
        string[] names = { "AIRPORTS", "ROUTES", "FLIGHTS" };
        string[] values = { Number(info.airportCount), Number(info.routeCount), Number(info.flights) };
        for (int i = 0; i < 3; i++)
        {
            float x = 60f + i * 470f;
            UIKit.Card(page, x, 170f, 440f, 280f, UIKit.SurfaceColor);
            TextMeshProUGUI number = UIKit.Text(page, values[i], values[i].Length > 8 ? 72f : 100f, Amber, x + 20f, 210f, 400f, 150f, TextAlignmentOptions.Center);
            number.fontStyle = FontStyles.Bold;
            number.textWrappingMode = TextWrappingModes.NoWrap;
            UIKit.Text(page, names[i], 38f, UIKit.MutedTextColor, x + 20f, 370f, 400f, 50f, TextAlignmentOptions.Center);
        }
        UIKit.Card(page, 60f, 490f, 1380f, 380f, UIKit.SurfaceColor);
        if (info.airports.Count > 0)
        {
            Stop top = info.airports[0];
            UIKit.Text(page, "BUSIEST AIRPORT", 34f, UIKit.MutedTextColor, 100f, 520f, 600f, 44f);
            UIKit.Text(page, top.code, 150f, Amber, 100f, 570f, 420f, 190f).fontStyle = FontStyles.Bold;
            TextMeshProUGUI name = UIKit.Text(page, top.name, 54f, UIKit.TextColor, 530f, 600f, 880f, 80f);
            name.textWrappingMode = TextWrappingModes.NoWrap;
            UIKit.Text(page, Number(top.value) + " flights", 44f, UIKit.MutedTextColor, 530f, 680f, 880f, 60f);
        }
        if (info.routes.Count > 0)
        {
            Row top = info.routes[0];
            UIKit.Text(page, $"Busiest route: {top.fromCode} to {top.toCode}, {Number(top.value)} flights", 38f, UIKit.TextColor, 100f, 790f, 1300f, 56f);
        }
    }

    // "FRA  Frankfurt ...": the code large, the rest of the name after it, cut when too long.
    private static void Cell(Transform page, string code, string name, float x, float y, float height)
    {
        UIKit.Text(page, code, 52f, Amber, x, y, 150f, height, TextAlignmentOptions.Left).fontStyle = FontStyles.Bold;
        TextMeshProUGUI text = UIKit.Text(page, name, 34f, UIKit.TextColor, x + 160f, y, 370f, height, TextAlignmentOptions.Left);
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Ellipsis;
    }

    private static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    // ---- Layout preview with made-up data (editor tools; never real flight data) --------

    /// <summary>One pylon filled with placeholder rows and a made-up map, for checking the look. Call Clear() afterwards.</summary>
    public GameObject BuildPreview(Vector3 position, Quaternion rotation)
    {
        Clear();
        info = new Info { credit = "Preview with placeholder data", airportCount = 1234, routeCount = 5678, flights = 9876543 };
        for (int i = 0; i < rows; i++)
        {
            info.routes.Add(new Row { fromCode = "AAA", fromName = "Placeholder Airport", toCode = "BBB", toName = "Another Placeholder", value = 9000 - i * 700 });
            info.airports.Add(new Stop { code = "CCC", name = "Placeholder Airport " + (i + 1), value = 9000 - i * 900 });
        }
        var random = new System.Random(3);
        var points = new List<Vector2>();
        var sizes = new List<float>();
        var codes = new List<string>();
        var arcs = new List<Vector3>();
        for (int i = 0; i < 120; i++)
        {
            points.Add(new Vector2(-10f + (float)random.NextDouble() * 45f, 35f + (float)random.NextDouble() * 25f));
            sizes.Add((float)random.NextDouble() * (float)random.NextDouble());
            codes.Add("P" + i);
        }
        for (int i = 0; i < 200; i++) arcs.Add(new Vector3(random.Next(120), random.Next(120), 100 + random.Next(900)));
        info.map = DrawMap(points, sizes, codes, arcs, 1000f, info.labels);
        Board board = MakeBoard(position, rotation);
        boards.Add(board);
        page = 0;
        previous = -1;
        Show(board, 1f);
        return board.root;
    }

    /// <summary>Shows one page of the preview.</summary>
    public void PreviewPage(int index)
    {
        page = Mathf.Clamp(index, 0, PageCount - 1);
        previous = -1;
        foreach (Board board in boards) Show(board, 1f);
    }

    /// <summary>Removes what BuildPreview made.</summary>
    public void ClearPreview()
    {
        foreach (Board board in boards) if (board.root != null) DestroyImmediate(board.root);
        boards.Clear();
        foreach (Material m in materials) if (m != null) DestroyImmediate(m);
        materials.Clear();
        if (info != null && info.map != null) DestroyImmediate(info.map);
        info = null;
    }
}
