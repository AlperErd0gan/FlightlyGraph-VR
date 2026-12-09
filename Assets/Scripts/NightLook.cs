using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// "Night look", a visual option that is off at every start (so the study conditions look as before):
/// night map (coasts glow), routes coloured by traffic from deep blue to orange, light dots on the busiest
/// routes, a soft halo round every airport and short tails behind the aircraft (AircraftTrails, drawn by
/// LiveFlights and FlightSimulator). No post-processing. Only the button on dashboard -> Controls switches it (no key,
/// so a study participant cannot change the look by accident).
/// Everything is changed at runtime and put back when it is switched off; nothing in the scene changes.
/// Adds itself when the scene has a GraphLoader.
/// </summary>
public class NightLook : MonoBehaviour
{
    [Tooltip("Halo radius relative to the airport's diameter.")]
    public float haloSize = 1.7f;
    [Tooltip("Halo strength.")]
    [Range(0f, 1f)] public float haloAlpha = 0.4f;
    [Tooltip("Light dots only on this share of the routes, the busiest ones.")]
    [Range(0f, 1f)] public float flowShare = 0.2f;

    public static bool On { get; private set; }
    private static NightLook instance;

    private GraphLoader graph;
    private GraphSelector selector;
    private GraphLoader.RouteFlowMode flowBefore;
    // Map materials switched to the night shader, with the shader they had.
    private readonly Dictionary<Material, Shader> swapped = new Dictionary<Material, Shader>();
    private float nextMapCheck;
    private Shader nightShader;
    private readonly List<MeshRenderer> mapRenderers = new List<MeshRenderer>();
    private readonly Dictionary<GraphNode, Renderer> renderers = new Dictionary<GraphNode, Renderer>();
    private Material haloMaterial;
    private Mesh haloMesh;
    private readonly List<Vector3> vertices = new List<Vector3>();
    private readonly List<Vector2> uvs = new List<Vector2>();
    private readonly List<Color32> colors = new List<Color32>();
    private readonly List<int> triangles = new List<int>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AddToScene()
    {
        On = false;
        if (FindFirstObjectByType<NightLook>() != null) return;
        if (FindFirstObjectByType<GraphLoader>() == null) return;
        new GameObject("NightLook").AddComponent<NightLook>();
    }

    private void Awake()
    {
        instance = this;
        graph = FindFirstObjectByType<GraphLoader>();
        selector = FindFirstObjectByType<GraphSelector>();
    }

    private void OnDestroy()
    {
        if (haloMaterial != null) Destroy(haloMaterial);
        if (haloMesh != null) Destroy(haloMesh);
        if (instance == this)
        {
            instance = null;
            On = false;
        }
    }

    /// <summary>Switches the look (the dashboard's button).</summary>
    public static void Toggle()
    {
        if (instance != null) instance.Set(!On);
    }

    private void Set(bool on)
    {
        if (on == On || graph == null || !graph.IsLoaded) return;
        On = on;
        if (on)
        {
            flowBefore = graph.routeFlow;
            graph.routeFlow = GraphLoader.RouteFlowMode.AllRoutes; // still off with Reduce motion
            graph.FlowFrom = BusiestFrom();
            graph.SetEdgePalette(RouteColor);
        }
        else
        {
            graph.routeFlow = flowBefore;
            graph.FlowFrom = 0f;
            graph.SetEdgePalette(null);
        }
        if (selector != null) selector.RefreshSelection(); // the routes were restyled
        nextMapCheck = 0f;
        UpdateMap();
        Debug.Log($"NightLook: {(on ? "on" : "off")}");
    }

    // The dot strength (GraphLoader's: 0.15 .. 1 on a log scale of the flights) above which flowShare of the routes lie.
    private float BusiestFrom()
    {
        var logs = new List<float>(graph.Edges.Count);
        foreach (GraphEdge edge in graph.Edges) logs.Add(Mathf.Log(Mathf.Max(1, edge.weight)));
        if (logs.Count == 0) return 0f;
        logs.Sort();
        float min = logs[0], max = logs[logs.Count - 1];
        if (max <= min) return 0f;
        float at = logs[Mathf.Clamp((int)(logs.Count * (1f - flowShare)), 0, logs.Count - 1)];
        return Mathf.Max(0f, Mathf.Lerp(0.15f, 1f, (at - min) / (max - min)) - 0.001f);
    }

    // Quiet routes: faint deep blue; then teal, amber and for the busiest a warm orange.
    // Not the selection's yellow.
    private static Color RouteColor(float traffic)
    {
        Color blue = new Color(0.14f, 0.30f, 0.80f, 0.12f);
        Color teal = new Color(0.10f, 0.72f, 0.82f, 0.28f);
        Color amber = new Color(1f, 0.62f, 0.20f, 0.55f);
        Color hot = new Color(1f, 0.34f, 0.22f, 0.80f);
        if (traffic < 0.5f) return Color.Lerp(blue, teal, traffic / 0.5f);
        if (traffic < 0.85f) return Color.Lerp(teal, amber, (traffic - 0.5f) / 0.35f);
        return Color.Lerp(amber, hot, (traffic - 0.85f) / 0.15f);
    }

    private void LateUpdate()
    {
        if (!On || graph == null || !graph.IsLoaded) return;
        // The map is built anew when it changes between flat and dome.
        if (Time.unscaledTime >= nextMapCheck) UpdateMap();
        DrawHalos();
    }

    private void UpdateMap()
    {
        nextMapCheck = Time.unscaledTime + 0.2f;
        if (!On)
        {
            foreach (KeyValuePair<Material, Shader> pair in swapped)
            {
                if (pair.Key != null) pair.Key.shader = pair.Value;
            }
            swapped.Clear();
            return;
        }
        Transform map = graph.transform.Find("Geo Map"); // GeoMapView's visual
        if (map == null) return;
        if (nightShader == null) nightShader = Resources.Load<Shader>("NightMap");
        if (nightShader == null) return;
        map.GetComponentsInChildren(true, mapRenderers); // into the same list: no garbage
        foreach (MeshRenderer renderer in mapRenderers)
        {
            Material material = renderer.sharedMaterial;
            if (material == null || material.shader == nightShader || !material.name.StartsWith("Geo Map (runtime)")) continue;
            swapped[material] = material.shader;
            material.shader = nightShader;
        }
    }

    // One camera-facing quad per drawn airport, in its current colour (so a dimmed airport glows less).
    private void DrawHalos()
    {
        Camera cam = Camera.main;
        if (cam == null || !CreateHalos()) return;
        vertices.Clear();
        uvs.Clear();
        colors.Clear();
        triangles.Clear();
        Vector3 eye = cam.transform.position;
        foreach (GraphNode node in graph.Nodes.Values)
        {
            if (!renderers.TryGetValue(node, out Renderer renderer)) renderers[node] = renderer = node.GetComponent<Renderer>();
            if (renderer == null || !renderer.enabled || !node.gameObject.activeInHierarchy) continue;
            Vector3 position = node.transform.position;
            float radius = node.transform.lossyScale.y * haloSize;
            Vector3 away = position - eye;
            if (away.sqrMagnitude < radius * radius * 4f) continue; // right in your face: no halo
            Color color = renderer.sharedMaterial != null ? renderer.sharedMaterial.color : node.baseColor;
            float brightness = color.maxColorComponent;
            if (brightness <= 0.01f) continue;
            color /= Mathf.Max(1f, brightness);
            color.a = haloAlpha * Mathf.Clamp01(brightness);

            Quaternion facing = Quaternion.LookRotation(away, cam.transform.up);
            Vector3 right = facing * Vector3.right * radius;
            Vector3 up = facing * Vector3.up * radius;
            int first = vertices.Count;
            vertices.Add(position - right - up);
            vertices.Add(position - right + up);
            vertices.Add(position + right + up);
            vertices.Add(position + right - up);
            uvs.Add(new Vector2(0f, 0f));
            uvs.Add(new Vector2(0f, 1f));
            uvs.Add(new Vector2(1f, 1f));
            uvs.Add(new Vector2(1f, 0f));
            for (int i = 0; i < 4; i++) colors.Add(color);
            triangles.Add(first);
            triangles.Add(first + 1);
            triangles.Add(first + 2);
            triangles.Add(first);
            triangles.Add(first + 2);
            triangles.Add(first + 3);
        }
        if (vertices.Count == 0) return;
        bool resized = vertices.Count != haloMesh.vertexCount; // else the triangles are the same
        if (resized) haloMesh.Clear();
        haloMesh.SetVertices(vertices);
        haloMesh.SetUVs(0, uvs);
        haloMesh.SetColors(colors);
        if (resized) haloMesh.SetTriangles(triangles, 0, false);
        var parameters = new RenderParams(haloMaterial)
        {
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
            worldBounds = new Bounds(Vector3.zero, Vector3.one * 100000f),
        };
        Graphics.RenderMesh(parameters, haloMesh, 0, Matrix4x4.identity);
    }

    private bool CreateHalos()
    {
        if (haloMaterial != null) return true;
        Shader shader = Resources.Load<Shader>("NightGlow");
        if (shader == null) return false;
        haloMaterial = new Material(shader) { name = "Night Look Halo (runtime)" };
        // Right after the routes, before panels and labels.
        haloMaterial.renderQueue = (int)RenderQueue.Transparent - 9;
        haloMesh = new Mesh { name = "Night Look Halos" };
        haloMesh.MarkDynamic();
        return true;
    }
}
