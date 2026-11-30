using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Teleportation;

/// <summary>
/// A grid dome over the scene's floor (GraphLoader.floor, else the largest teleport area): round at the top,
/// it straightens out on the way down and meets the floor on its four edges and corners. Nothing leaves it.
/// Viewer: teleporting, thumbstick moves or walking through the dome puts you back inside (horizontally).
/// While playing (start screen closed, not the geographic Dome view) the dome shows faintly (showRoom), and the
/// side you come near gets brighter (warnDistance). Graph: its centre stays inside the floor's edges, between
/// graphMinHeight and graphMaxHeight above the floor. The dome follows the floor when GraphRecenter moves it.
/// Self-contained: it adds itself when the scene has a GraphLoader and changes no other script.
/// </summary>
public class MovementBounds : MonoBehaviour
{
    public GraphLoader graph;
    [Tooltip("Floor whose edges the dome stands on. Empty = GraphLoader.floor, else the largest teleport area.")]
    public Collider floor;

    [Header("Dome")]
    [Tooltip("Height (m) of the top. 0 = half of the floor's shorter side, at least 3 m.")]
    public float domeHeight = 0f;
    [Tooltip("Spacing (m) at the floor of the lines running up to the top.")]
    public float gridSpacing = 1f;
    [Tooltip("Rings above the floor ring.")]
    public int rings = 8;
    public Color gridColor = new Color(0.3f, 0.75f, 1f, 1f);
    [Tooltip("Show the whole dome faintly while playing, not only near its side (not on a round floor: the hall's walls show the room).")]
    public bool showRoom = true;
    [Tooltip("A round floor (its corners are empty, e.g. a round hall) gets round limits: a circle inside its edges.")]
    public bool detectRoundFloor = true;
    [Tooltip("Round floor: the limit circle is this far (m) inside the floor's edge (the hall wall's thickness).")]
    public float roundInset = 0.6f;
    [Tooltip("Round floor: highest height (m) of the warning dome. 0 = its radius.")]
    public float roundDomeMaxHeight = 11f;
    [Tooltip("Opacity of the dome far from its sides.")]
    [Range(0f, 1f)] public float roomAlpha = 0.14f;
    [Tooltip("Opacity of a side you stand right at.")]
    [Range(0f, 1f)] public float nearAlpha = 0.6f;
    [Tooltip("A side gets brighter from this far (m) from it.")]
    public float warnDistance = 1.5f;
    [Tooltip("Seconds the dome takes to fade in or out.")]
    public float roomFadeSeconds = 1.5f;

    [Header("Limits")]
    [Tooltip("The viewer's head stays this far (m) inside the floor's edges.")]
    public float viewerMargin = 0.4f;
    [Tooltip("The rig is put back on the floor when it is more than this (m) above it, or 0.5 m below it " +
             "(above the ExpoHall's mezzanine, which is 5 m up).")]
    public float maxRiseAboveFloor = 6.5f;
    [Tooltip("The graph's centre stays this far (m) inside the floor's edges.")]
    public float graphMargin = 0.5f;
    [Tooltip("Lowest height (m) of the graph's centre above the floor.")]
    public float graphMinHeight = 0.3f;
    [Tooltip("Highest height (m) of the graph's centre above the floor.")]
    public float graphMaxHeight = 3f;

    private bool ready;
    private Vector2 min;
    private Vector2 max;
    private XROrigin origin;
    private Transform room;
    private readonly List<Material> materials = new List<Material>();
    private readonly List<Mesh> meshes = new List<Mesh>();
    private readonly List<MeshRenderer> renderers = new List<MeshRenderer>();
    private StartAmbience intro;
    private GeoMapView map;
    private float shown; // 0 = dome hidden, 1 = shown
    private bool round;   // limits are a circle of this radius around the floor's centre
    private float radius;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AddToScene()
    {
        if (FindFirstObjectByType<MovementBounds>() != null) return;
        GraphLoader loader = FindFirstObjectByType<GraphLoader>();
        if (loader != null) loader.gameObject.AddComponent<MovementBounds>();
    }

    private void Awake()
    {
        if (graph == null) graph = FindFirstObjectByType<GraphLoader>();
    }

    private void OnDestroy()
    {
        if (room != null) Destroy(room.gameObject);
        foreach (Material m in materials) if (m != null) Destroy(m);
        foreach (Mesh m in meshes) if (m != null) Destroy(m);
    }

    private void LateUpdate()
    {
        if (graph == null || !graph.IsLoaded) return;
        if (!ready && !Setup()) return;
        float floorY = floor.bounds.max.y;
        room.position = new Vector3((min.x + max.x) * 0.5f, floorY, (min.y + max.y) * 0.5f); // GraphRecenter moves the floor up / down
        UpdateShown();
        KeepGraphInside(floorY);
        KeepViewerInside();
        KeepViewerOnFloor(floorY);
    }

    /// <summary>The rig never ends up under the floor or high above it (a fall through it, a bad teleport).</summary>
    private void KeepViewerOnFloor(float floorY)
    {
        if (origin == null) return;
        Vector3 p = origin.transform.position;
        if (p.y < floorY - 0.5f || p.y > floorY + maxRiseAboveFloor)
        {
            origin.transform.position = new Vector3(p.x, floorY, p.z);
            Debug.Log($"MovementBounds: viewer was at y {p.y:F2} m; put back on the floor (y {floorY:F2} m).");
        }
    }

    /// <summary>Fades the always-visible dome in while playing.</summary>
    private void UpdateShown()
    {
        // Added at runtime by other components, so look again until found.
        if (intro == null) intro = FindAnyObjectByType<StartAmbience>();
        if (map == null) map = FindAnyObjectByType<GeoMapView>();
        bool playing = showRoom && !round && (intro == null || !intro.Wanted) && (map == null || !map.IsDome);
        shown = Mathf.MoveTowards(shown, playing ? 1f : 0f, Time.unscaledDeltaTime / Mathf.Max(0.05f, roomFadeSeconds));
    }

    private bool Setup()
    {
        ready = true;
        if (floor == null && graph.floor != null) floor = graph.floor.GetComponentInChildren<Collider>();
        if (floor == null) floor = LargestTeleportArea();
        if (floor == null)
        {
            Debug.LogWarning("MovementBounds: no floor (GraphLoader.floor or a teleport area) found; no dome.");
            enabled = false;
            return false;
        }
        Bounds b = floor.bounds;
        min = new Vector2(b.min.x, b.min.z);
        max = new Vector2(b.max.x, b.max.z);
        round = detectRoundFloor && IsRound(floor);
        radius = Mathf.Max(1f, Mathf.Min(max.x - min.x, max.y - min.y) * 0.5f - roundInset);
        origin = FindFirstObjectByType<XROrigin>();
        BuildDome();
        return true;
    }

    private static Collider LargestTeleportArea()
    {
        Collider best = null;
        float bestArea = 0f;
        foreach (BaseTeleportationInteractable area in FindObjectsByType<BaseTeleportationInteractable>(FindObjectsSortMode.None))
        {
            Collider c = area.GetComponentInChildren<Collider>();
            if (c == null || !c.enabled) continue;
            float footprint = c.bounds.size.x * c.bounds.size.z;
            if (footprint > bestArea)
            {
                bestArea = footprint;
                best = c;
            }
        }
        return best;
    }

    /// <summary>True when rays straight down near all four corners of the floor's bounds miss it.</summary>
    private static bool IsRound(Collider c)
    {
        Bounds b = c.bounds;
        float top = b.max.y + 1f, depth = b.size.y + 2f;
        for (int i = 0; i < 4; i++)
        {
            float x = b.center.x + b.extents.x * 0.9f * (i % 2 == 0 ? -1f : 1f);
            float z = b.center.z + b.extents.z * 0.9f * (i < 2 ? -1f : 1f);
            if (c.Raycast(new Ray(new Vector3(x, top, z), Vector3.down), out _, depth)) return false;
        }
        return true;
    }

    /// <summary>Round floor: p moved back inside the circle of radius r (minus margin) around the floor's centre.</summary>
    private Vector2 ClampRound(Vector2 p, float margin)
    {
        Vector2 centre = (min + max) * 0.5f, offset = p - centre;
        float r = Mathf.Max(0f, radius - margin);
        return offset.magnitude > r ? centre + offset.normalized * r : p;
    }

    private void KeepGraphInside(float floorY)
    {
        Transform t = graph.transform;
        Vector3 p = t.position;
        if (round)
        {
            Vector2 q = ClampRound(new Vector2(p.x, p.z), graphMargin);
            var target = new Vector3(q.x, Mathf.Clamp(p.y, floorY + graphMinHeight, floorY + graphMaxHeight), q.y);
            if ((target - p).sqrMagnitude > 1e-8f) t.position = target;
            return;
        }
        var inside = new Vector3(
            ClampInside(p.x, min.x, max.x, graphMargin),
            Mathf.Clamp(p.y, floorY + graphMinHeight, floorY + graphMaxHeight),
            ClampInside(p.z, min.y, max.y, graphMargin));
        if ((inside - p).sqrMagnitude > 1e-8f) t.position = inside;
    }

    private void KeepViewerInside()
    {
        if (origin == null || origin.Camera == null) return;
        Vector3 head = origin.Camera.transform.position;
        if (round)
        {
            Vector2 h = new Vector2(head.x, head.z), inside = ClampRound(h, viewerMargin);
            if (inside != h) origin.transform.position += new Vector3(inside.x - h.x, 0f, inside.y - h.y);
            // Each quarter of the ring brightens as you come near the wall in its direction.
            Vector2 offset = inside - (min + max) * 0.5f;
            SetSideAlpha(0, radius - Vector2.Dot(offset, Vector2.down));
            SetSideAlpha(1, radius - Vector2.Dot(offset, Vector2.right));
            SetSideAlpha(2, radius - Vector2.Dot(offset, Vector2.up));
            SetSideAlpha(3, radius - Vector2.Dot(offset, Vector2.left));
            return;
        }
        float x = ClampInside(head.x, min.x, max.x, viewerMargin);
        float z = ClampInside(head.z, min.y, max.y, viewerMargin);
        // Move the whole rig back so the head is inside (works for teleports, thumbstick and walking).
        if (x != head.x || z != head.z) origin.transform.position += new Vector3(x - head.x, 0f, z - head.z);

        // Order as built: south, east, north, west.
        SetSideAlpha(0, z - min.y);
        SetSideAlpha(1, max.x - x);
        SetSideAlpha(2, max.y - z);
        SetSideAlpha(3, x - min.x);
    }

    private static float ClampInside(float v, float lo, float hi, float margin)
    {
        if (hi - lo <= 2f * margin) return (lo + hi) * 0.5f;
        return Mathf.Clamp(v, lo + margin, hi - margin);
    }

    private void SetSideAlpha(int side, float distance)
    {
        float near = 1f - Mathf.Clamp01(distance / warnDistance);
        Color c = gridColor;
        c.a = Mathf.Lerp(roomAlpha * Mathf.SmoothStep(0f, 1f, shown), nearAlpha, near);
        materials[side].color = c;
        renderers[side].enabled = c.a > 0.005f;
    }

    // ---- Dome ----------------------------------------------------------------

    /// <summary>One line mesh per side of the floor, from that edge up to the shared top.</summary>
    private void BuildDome()
    {
        Vector2 half = (max - min) * 0.5f;
        float height = domeHeight > 0f ? domeHeight : Mathf.Max(3f, Mathf.Min(half.x, half.y));
        if (round)
        {
            half = new Vector2(radius, radius); // the circle's quarters take the sides' places
            if (domeHeight <= 0f) height = roundDomeMaxHeight > 0f ? Mathf.Min(radius, roundDomeMaxHeight) : radius;
        }
        room = new GameObject("MovementBounds Room").transform;
        Shader shader = Shader.Find("Sprites/Default");
        Vector2[] corners = { -half, new Vector2(half.x, -half.y), half, new Vector2(-half.x, half.y) };
        const int up = 24, across = 4; // pieces per line up, and per ring step between two of them

        for (int side = 0; side < 4; side++)
        {
            var vertices = new List<Vector3>();
            var colors = new List<Color>();

            // p: a point on the floor's edge, from the centre; v: height angle (0 = floor, 1 = top).
            // The shape goes from the rectangle at the floor to round near the top.
            void Point(Vector2 p, float v)
            {
                float e = v * 0.5f * Mathf.PI;
                Vector2 round = Vector2.Scale(new Vector2(p.x / half.x, p.y / half.y).normalized, half);
                Vector2 q = Vector2.Lerp(p, round, Mathf.Sin(e)) * Mathf.Cos(e);
                vertices.Add(new Vector3(q.x, height * Mathf.Sin(e), q.y));
                colors.Add(new Color(1f, 1f, 1f, 1f - 0.4f * v));
            }

            Vector2 a = corners[side], b = corners[(side + 1) % 4];
            // Round floor: a quarter of the circle between the two corner directions.
            Vector2 Edge(float f) => round ? (Vector2)Vector3.Slerp(a, b, f).normalized * radius : Vector2.Lerp(a, b, f);
            float length = round ? 0.5f * Mathf.PI * radius : Vector2.Distance(a, b);
            int columns = Mathf.Max(6, Mathf.RoundToInt(length / gridSpacing));
            for (int i = 0; i < columns; i++)
            {
                Vector2 p = Edge((float)i / columns), next = Edge((i + 1f) / columns);
                for (int k = 0; k < up; k++) { Point(p, (float)k / up); Point(p, (k + 1f) / up); }
                for (int j = 0; j <= rings; j++)
                {
                    float v = (float)j / (rings + 1);
                    for (int k = 0; k < across; k++)
                    {
                        Point(Vector2.Lerp(p, next, (float)k / across), v);
                        Point(Vector2.Lerp(p, next, (k + 1f) / across), v);
                    }
                }
            }

            var indices = new int[vertices.Count];
            for (int i = 0; i < indices.Length; i++) indices[i] = i;
            var mesh = new Mesh { name = "MovementBounds Dome " + side };
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetIndices(indices, MeshTopology.Lines, 0);
            meshes.Add(mesh);

            var go = new GameObject("Dome " + side);
            go.transform.SetParent(room, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = go.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.enabled = false;
            var material = new Material(shader) { name = "MovementBounds Dome (runtime)" };
            renderer.sharedMaterial = material;
            materials.Add(material);
            renderers.Add(renderer);
        }
        Debug.Log($"MovementBounds: dome over '{floor.name}', {max.x - min.x:F1} x {max.y - min.y:F1} m, {height:F1} m high.");
    }
}
