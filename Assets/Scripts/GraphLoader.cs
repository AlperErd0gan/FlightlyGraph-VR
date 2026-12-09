using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Teleportation;

/// <summary>
/// Loads nodes.json / edges.json from StreamingAssets and renders the graph:
/// one sphere per node (sized by sqrt(value), coloured by value or community)
/// and one arc per undirected airport pair. All arcs live in a single mesh drawn
/// with the FlightlyVR/EdgeRibbon shader (camera-facing ribbons), so thousands of
/// edges cost one draw call and one GameObject. Nodes share one material per
/// colour instead of one material copy each.
/// Both files are always read through UnityWebRequest so the same code path
/// works in the Editor, on desktop and on Android/Quest (where StreamingAssets
/// lives inside the APK and plain File I/O fails).
/// </summary>
public class GraphLoader : MonoBehaviour
{
    [Header("Files (relative to Application.streamingAssetsPath)")]
    public string nodesFileName = "nodes.json";
    public string edgesFileName = "edges.json";
    [Tooltip("Optional time axis (meta file of build_graph_ectrl.py: months, days, flights). Missing = no timeline; the graph shows all months together.")]
    public string metaFileName = "meta_ectrl.json";

    [Header("Nodes")]
    [Tooltip("Optional. If unset, a sphere primitive is created per node.")]
    public GameObject nodePrefab;
    [Tooltip("Optional material for nodes (e.g. URP Unlit for a neon look). If unset, the sphere's default Lit material is kept.")]
    public Material nodeMaterial;
    [Tooltip("Node colour multiplier. >1 gives HDR colours that glow with Bloom (best with an Unlit nodeMaterial).")]
    public float nodeIntensity = 1f;
    [Tooltip("Multiplier applied to the (x, y, z) read from nodes.json. Node sizes are NOT scaled, so a larger value spreads dense regions (Europe) apart.")]
    public float positionScale = 4f;
    [Tooltip("Multiplier for the altitude-derived y. 0 = flat on the map (recommended with MapPlane).")]
    public float altitudeScale = 0f;
    [Tooltip("Sphere diameter = nodeBaseSize + nodeSizePerSqrtValue * sqrt(value).")]
    public float nodeBaseSize = 0.04f;
    public float nodeSizePerSqrtValue = 0.006f;
    public Color nodeLowColor = new Color(0.35f, 0.65f, 1f);
    public Color nodeHighColor = new Color(1f, 0.55f, 0.15f);
    [Tooltip("Colour nodes by their `community` field (layout_3d.py) instead of the value gradient.")]
    public bool colorByCommunity = false;
    [Tooltip("How traffic maps to the low -> high colour gradient (nodes and edges). Rank spreads colours evenly; " +
             "Linear leaves almost everything at the low colour because a few hubs dwarf the rest.")]
    public ColorScale colorScale = ColorScale.Rank;

    public enum ColorScale { Linear, Sqrt, Rank }
    public Color[] communityColors =
    {
        new Color(0.30f, 0.69f, 0.96f), new Color(1.00f, 0.60f, 0.20f), new Color(0.45f, 0.85f, 0.45f),
        new Color(0.90f, 0.40f, 0.65f), new Color(0.75f, 0.65f, 1.00f), new Color(0.95f, 0.85f, 0.35f),
    };

    [Header("Edges")]
    [Tooltip("Material using the FlightlyVR/EdgeRibbon shader. Assign it so the shader is included in builds; if unset, the shader is looked up by name (Editor only works reliably).")]
    public Material edgeMaterial;
    [Tooltip("Edge colour multiplier. >1 gives HDR edges that glow with Bloom. Applied to a runtime copy of the edge material.")]
    public float edgeIntensity = 1f;
    public float edgeWidth = 0.012f;
    [Tooltip("Arc peak height as a fraction of the chord length.")]
    public float edgeArcHeight = 0.18f;
    [Range(2, 32)]
    public int edgeSegments = 12;
    public Color edgeLowColor = new Color(0.5f, 0.7f, 1f, 0.25f);
    public Color edgeHighColor = new Color(1f, 0.45f, 0.2f, 0.6f);
    [Tooltip("LiftedArc: map view, arcs rise along +Y. AroundCenter: immersive view, arcs bend around this object's position so no edge passes through the viewer's head.")]
    public EdgeShape edgeShape = EdgeShape.LiftedArc;

    public enum EdgeShape { LiftedArc, AroundCenter }

    [Tooltip("AroundCenter only. GreatCircle: natural arcs over / under the viewer (arcs that would reach the floor are lifted smoothly so they just touch minEdgeHeight above it). Horizontal: arcs go round the viewer at the endpoints' heights.")]
    public AroundCenterPath aroundCenterPath = AroundCenterPath.GreatCircle;

    public enum AroundCenterPath { GreatCircle, Horizontal }

    [Tooltip("Lowest height (m) of any edge point above the floor's top surface.")]
    public float minEdgeHeight = 0.05f;
    [Tooltip("Floor the edges stay above (the top of its collider). Empty = the largest teleport area in the scene, else y = 0. " +
             "When the floor moves (e.g. Go to graph centre with Match Eye Height) the edges are rebuilt.")]
    public Transform floor;

    /// <summary>World height of the floor's top surface that edges keep minEdgeHeight above.</summary>
    public float FloorY { get; private set; }
    private float MinEdgeY => FloorY + minEdgeHeight;
    private Collider floorCollider;
    private bool floorResolved;

    public enum RouteFlowMode { Off, HighlightedRoutes, AllRoutes }
    [Header("Route flow (B14)")]
    [Tooltip("Small light dots moving along the routes. HighlightedRoutes: only on routes the selection lights up (calm, the default). " +
             "AllRoutes: on every visible route (busy). Always off with Reduce motion.")]
    public RouteFlowMode routeFlow = RouteFlowMode.HighlightedRoutes;
    [Tooltip("Distance between dots (m) on the busiest / the quietest route.")]
    public Vector2 flowSpacing = new Vector2(0.14f, 0.5f);
    [Tooltip("Speed of the dots (m/s) on the quietest / the busiest route.")]
    public Vector2 flowSpeed = new Vector2(0.18f, 0.55f);
    [Tooltip("Dot colour. Above 1 (HDR) glows with Bloom.")]
    [ColorUsage(false, true)] public Color flowColor = new Color(1f, 0.97f, 0.85f, 1f);
    [Tooltip("How long the dots' fading tail is: higher = shorter dot.")]
    [Range(2f, 30f)] public float flowSharpness = 10f;

    [Header("Edge filtering / community colours")]
    [Tooltip("-1 = all edges. 0 = none at rest: edges appear only for the selection. N = the N most important edges (weight, then the smaller endpoint value, so hub-to-hub links win ties).")]
    public int maxVisibleEdges = -1;
    [Tooltip("With colorByCommunity: edges inside a community take its colour at this alpha.")]
    [Range(0f, 1f)] public float communityEdgeAlpha = 0.35f;
    [Tooltip("With colorByCommunity: colour of edges between two different communities.")]
    public Color interCommunityEdgeColor = new Color(0.7f, 0.7f, 0.7f, 0.08f);
    [Tooltip("Regional view: how many of the most important edges between communities stay visible (faint), next to the maxVisibleEdges edges inside communities.")]
    public int regionalInterEdges = 60;

    private const string EdgeShaderName = "FlightlyVR/EdgeRibbon";
    // Gradient colours are rounded to this many steps so nodes can share materials.
    private const int GradientSteps = 16;

    // Runtime state
    private readonly Dictionary<string, GraphNode> nodeInstances = new Dictionary<string, GraphNode>();
    private readonly List<GraphEdge> edgeInstances = new List<GraphEdge>();
    // Edges shown when nothing is selected (maxVisibleEdges + weight threshold).
    private readonly HashSet<GraphEdge> restVisibleEdges = new HashSet<GraphEdge>();
    private float edgeWeightThreshold = float.MinValue;
    private readonly Dictionary<string, List<GraphEdge>> edgesByNode = new Dictionary<string, List<GraphEdge>>();
    private Transform nodesRoot;

    // Shared node materials, one per displayed (HDR) colour.
    private readonly Dictionary<Color, Material> nodeMaterialCache = new Dictionary<Color, Material>();
    private Material nodeMaterialTemplate;

    // Edge mesh: per edge (builtSegments + 1) points, 2 vertices each.
    private GameObject edgesObject;
    private Mesh edgeMesh;
    private Material runtimeEdgeMaterial;
    private Vector3[] edgeVertices;
    private Vector3[] edgeDirections;
    private Vector2[] edgeUVs;
    private Color32[] edgeColors;
    // Route flow (B14), mesh channel 1 per vertex: x = metres along the route from its source end,
    // y = strength of the flow source -> target, z = strength target -> source (0 = none).
    private Vector3[] edgeFlow;
    // Edges kept hidden whatever the filter or selection (RebuildEdges callers, e.g. inside a collapsed city).
    private readonly HashSet<GraphEdge> suppressedEdges = new HashSet<GraphEdge>();
    private int builtSegments;
    private bool edgesDirty;
    // Stream build (StreamGraph): while not null, only these airports and routes are drawn.
    private HashSet<GraphEdge> streamEdges;
    private HashSet<GraphNode> streamNodes;

    public IReadOnlyDictionary<string, GraphNode> Nodes => nodeInstances;
    public IReadOnlyList<GraphEdge> Edges => edgeInstances;
    public int LoadedNodeCount => nodeInstances.Count;
    public int LoadedEdgeCount => edgeInstances.Count;
    public bool IsLoaded { get; private set; }
    /// <summary>Regional view (SetRegionalView): community colours, edges inside communities first.</summary>
    public bool RegionalView { get; private set; }

    private int maxNodeValue = 1;
    private int maxEdgeWeight = 1;
    // Sorted values, for the Rank colour scale.
    private int[] sortedNodeValues = System.Array.Empty<int>();
    private int[] sortedEdgeWeights = System.Array.Empty<int>();
    // Community id -> airports, biggest first (for names and labels).
    private readonly Dictionary<int, List<GraphNode>> communityMembers = new Dictionary<int, List<GraphNode>>();

    // Data filter (SetFilter, used by the data dashboard). No filter = unchanged behaviour.
    public string FilterSegment { get; private set; }
    public string FilterCountry { get; private set; }
    public int FilterMinWeight { get; private set; }
    public bool HasFilter => FilterSegment != null || FilterCountry != null || FilterMinWeight > 0;
    /// <summary>Raised after SetFilter has restyled the graph.</summary>
    public event System.Action FilterChanged;
    [Tooltip("Brightness of airports outside the current filter (data dashboard).")]
    [Range(0f, 1f)] public float filteredNodeBrightness = 0.2f;

    // Time axis (metaFileName) and the month shown (SetPeriod, used by the timeline).
    /// <summary>Months, days and flights per month, or null when the dataset has none (e.g. OpenFlights).</summary>
    public MetaData Meta { get; private set; }
    /// <summary>True when Meta is complete and the airports carry monthly counts on the same axis.</summary>
    public bool HasTimeAxis { get; private set; }
    /// <summary>Month shown (index into Meta.periods), or -1 = all months together.</summary>
    public int Period { get; private set; } = -1;
    public bool HasPeriod => Period >= 0;
    /// <summary>Raised after SetPeriod has restyled the graph.</summary>
    public event System.Action PeriodChanged;
    public int PeriodCount => HasTimeAxis ? Meta.periods.Length : 0;

    /// <summary>Layout overriding airport homes and route shapes (SetLayout), or null = the data's own positions.</summary>
    public IGraphLayout Layout { get; private set; }
    /// <summary>Raised after SetLayout has restyled the graph.</summary>
    public event System.Action LayoutChanged;
    // _Tint of the edge material before SetEdgeFade / SetEdgeDimming, and those two factors.
    private Color edgeTint = Color.white;
    private float edgeFade = 1f;
    private float edgeDimming = 1f;
    // Size scales of the current view, set by ApplyNodeStyle (see ShownValue).
    private float periodScale = 1f;
    private float segmentScale = 1f;
    /// <summary>Days in the current view: the month's length, or the whole time axis (0 without one).</summary>
    public int CurrentDays => !HasTimeAxis ? 0 : HasPeriod ? Meta.periodDays[Period] : Meta.days;

    public IReadOnlyList<GraphEdge> EdgesOf(string nodeId)
    {
        return edgesByNode.TryGetValue(nodeId, out List<GraphEdge> list) ? list : System.Array.Empty<GraphEdge>();
    }

    private void Start()
    {
        StartCoroutine(LoadGraph());
    }

    private void LateUpdate()
    {
        ApplyRouteFlow();
        // The floor can move at runtime (GraphRecenter.matchEyeHeight moves the teleport floors): keep edges above it.
        if (floorResolved && edgeMesh != null)
        {
            float y = ReadFloorY();
            if (Mathf.Abs(y - FloorY) > 0.005f)
            {
                Debug.Log($"GraphLoader: floor moved from {FloorY:F2} m to {y:F2} m; edges rebuilt above it.");
                FloorY = y;
                RebuildEdges(edgeInstances);
            }
        }
        if (edgesDirty && edgeMesh != null)
        {
            UploadEdgeDisplay();
        }
    }

    private void OnDestroy()
    {
        // Runtime-created assets are not scene objects: without this they pile up in the Editor every Play.
        foreach (Material m in nodeMaterialCache.Values)
        {
            Destroy(m);
        }
        nodeMaterialCache.Clear();
        if (runtimeEdgeMaterial != null) Destroy(runtimeEdgeMaterial);
        if (edgeMesh != null) Destroy(edgeMesh);
        if (edgesObject != null) Destroy(edgesObject);
    }

    private IEnumerator LoadGraph()
    {
        string nodesJson = null;
        string edgesJson = null;

        yield return ReadStreamingAsset(nodesFileName, text => nodesJson = text);
        if (nodesJson == null)
        {
            yield break; // error already logged
        }

        yield return ReadStreamingAsset(edgesFileName, text => edgesJson = text);
        if (edgesJson == null)
        {
            yield break;
        }

        string metaJson = null;
        if (!string.IsNullOrEmpty(metaFileName))
        {
            yield return ReadStreamingAsset(metaFileName, text => metaJson = text, optional: true);
        }

        // No yield inside try/catch: C# does not allow yield statements in catch blocks.
        List<NodeData> nodes = null;
        List<EdgeData> edges = null;
        string parseError = null;
        try
        {
            nodes = JsonConvert.DeserializeObject<List<NodeData>>(nodesJson);
            edges = JsonConvert.DeserializeObject<List<EdgeData>>(edgesJson);
        }
        catch (JsonException ex)
        {
            parseError = ex.Message;
        }

        if (parseError != null)
        {
            Debug.LogError($"GraphLoader: JSON parse failed: {parseError}");
            yield break;
        }
        if (nodes == null || edges == null)
        {
            Debug.LogError("GraphLoader: deserialized null (empty or malformed file).");
            yield break;
        }

        BuildNodes(nodes);
        BuildEdges(edges);
        LoadTimeAxis(metaJson);
        ApplyEdgeFilter();
        IsLoaded = true;

        Debug.Log($"GraphLoader: loaded {nodeInstances.Count} nodes, {edgeInstances.Count} edges " +
                  $"({nodes.Count} nodes / {edges.Count} edges in files)" +
                  (HasTimeAxis ? $", time axis {Meta.periods[0]} .. {Meta.periods[Meta.periods.Length - 1]} ({Meta.periods.Length} months)." : ", no time axis."));
    }

    /// <summary>Parses the optional meta file; the time axis is used only if the airports' monthly counts match it.</summary>
    private void LoadTimeAxis(string metaJson)
    {
        Meta = null;
        HasTimeAxis = false;
        if (string.IsNullOrEmpty(metaJson)) return;
        try
        {
            Meta = JsonConvert.DeserializeObject<MetaData>(metaJson);
        }
        catch (JsonException ex)
        {
            Debug.LogWarning($"GraphLoader: could not read {metaFileName}: {ex.Message}");
            return;
        }
        if (Meta == null || Meta.periods == null || Meta.periods.Length == 0 || Meta.periodDays == null ||
            Meta.periodFlights == null || Meta.periodDays.Length != Meta.periods.Length ||
            Meta.periodFlights.Length != Meta.periods.Length || Meta.days <= 0)
        {
            Debug.LogWarning($"GraphLoader: {metaFileName} has no complete time axis; timeline disabled.");
            return;
        }
        foreach (GraphNode node in nodeInstances.Values)
        {
            if (node.data == null || node.data.monthly == null || node.data.monthly.Length != Meta.periods.Length)
            {
                Debug.LogWarning($"GraphLoader: airport {node.id} has no monthly counts for the {Meta.periods.Length} months " +
                                 $"of {metaFileName} (different builds?); timeline disabled.");
                return;
            }
        }
        HasTimeAxis = true;
    }

    /// <summary>
    /// Reads a file under StreamingAssets via UnityWebRequest. On success invokes
    /// onText with the file contents; on failure logs an error (a note if optional)
    /// and leaves it uncalled.
    /// </summary>
    private IEnumerator ReadStreamingAsset(string fileName, System.Action<string> onText, bool optional = false)
    {
        string path = Path.Combine(Application.streamingAssetsPath, fileName);
        // On desktop/Editor streamingAssetsPath is a bare filesystem path; UnityWebRequest
        // needs a URI. On Android it is already a jar:file:// URI and must be left alone.
        string uri = path.Contains("://") ? path : "file://" + path;

        using (UnityWebRequest request = UnityWebRequest.Get(uri))
        {
            yield return request.SendWebRequest();

            if (request.result != UnityWebRequest.Result.Success)
            {
                if (optional) Debug.Log($"GraphLoader: optional '{fileName}' not found ({request.error}).");
                else Debug.LogError($"GraphLoader: failed to read '{uri}': {request.error}");
                yield break;
            }

            onText(request.downloadHandler.text);
        }
    }

    private void BuildNodes(List<NodeData> nodes)
    {
        nodesRoot = new GameObject("Nodes").transform;
        nodesRoot.SetParent(transform, false);

        maxNodeValue = 1;
        sortedNodeValues = new int[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            sortedNodeValues[i] = nodes[i].value;
            if (nodes[i].value > maxNodeValue)
            {
                maxNodeValue = nodes[i].value;
            }
        }
        System.Array.Sort(sortedNodeValues);

        foreach (NodeData node in nodes)
        {
            if (string.IsNullOrEmpty(node.id))
            {
                Debug.LogWarning("GraphLoader: node with empty id skipped.");
                continue;
            }
            if (nodeInstances.ContainsKey(node.id))
            {
                Debug.LogWarning($"GraphLoader: duplicate node id '{node.id}' skipped.");
                continue;
            }

            GameObject go;
            if (nodePrefab != null)
            {
                go = Instantiate(nodePrefab, nodesRoot);
            }
            else
            {
                go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                go.transform.SetParent(nodesRoot, false);
            }

            go.name = string.IsNullOrEmpty(node.label) ? node.id : node.label;
            go.transform.localPosition = new Vector3(node.x, node.y * altitudeScale, node.z) * positionScale;
            float size = nodeBaseSize + nodeSizePerSqrtValue * Mathf.Sqrt(node.value);
            go.transform.localScale = Vector3.one * size;

            Color nodeColor = NodeColor(node.value, node.community);
            Renderer renderer = go.GetComponent<Renderer>();
            if (renderer != null)
            {
                if (nodeMaterial != null) renderer.sharedMaterial = nodeMaterial;
                SetNodeColor(renderer, nodeColor);
            }

            GraphNode gn = go.AddComponent<GraphNode>();
            gn.baseColor = nodeColor;
            gn.data = node;
            gn.id = node.id;
            gn.label = node.label;
            gn.value = node.value;
            gn.lat = node.lat;
            gn.lon = node.lon;
            gn.community = node.community;

            nodeInstances.Add(node.id, gn);
            edgesByNode[node.id] = new List<GraphEdge>();
        }
    }

    private void BuildEdges(List<EdgeData> edges)
    {
        maxEdgeWeight = 1;
        sortedEdgeWeights = new int[edges.Count];
        for (int i = 0; i < edges.Count; i++)
        {
            sortedEdgeWeights[i] = edges[i].weight;
            if (edges[i].weight > maxEdgeWeight)
            {
                maxEdgeWeight = edges[i].weight;
            }
        }
        System.Array.Sort(sortedEdgeWeights);

        builtSegments = edgeSegments;
        ResolveFloor();
        // Guard against duplicate pairs in either direction: one edge per airport pair.
        var seenPairs = new HashSet<(string, string)>();

        foreach (EdgeData edge in edges)
        {
            GraphNode a;
            GraphNode b;
            if (!nodeInstances.TryGetValue(edge.source, out a) ||
                !nodeInstances.TryGetValue(edge.target, out b))
            {
                Debug.LogWarning($"GraphLoader: edge {edge.source} -> {edge.target} references unknown node; skipped.");
                continue;
            }
            var pair = string.CompareOrdinal(edge.source, edge.target) < 0
                ? (edge.source, edge.target)
                : (edge.target, edge.source);
            if (!seenPairs.Add(pair))
            {
                continue;
            }

            Color color = EdgeColor(edge.weight, a.community, b.community);

            var ge = new GraphEdge
            {
                sourceId = edge.source,
                targetId = edge.target,
                weight = edge.weight,
                baseColor = color,
                data = edge,
                points = new Vector3[builtSegments + 1],
                index = edgeInstances.Count,
                displayColor = color,
                displayWidth = edgeWidth,
            };
            FillArc(a.transform.position, b.transform.position, ge.points);
            for (int i = 0; i < ge.points.Length; i++)
            {
                // Safety net: never draw an edge below the floor.
                if (ge.points[i].y < MinEdgeY) ge.points[i].y = MinEdgeY;
            }

            edgeInstances.Add(ge);
            edgesByNode[edge.source].Add(ge);
            edgesByNode[edge.target].Add(ge);
        }

        BuildEdgeMesh();
    }

    /// <summary>
    /// One ribbon per edge in a single mesh. Vertex positions and arc directions are
    /// fixed; colours and widths (UV.y) are rewritten by UploadEdgeDisplay when the
    /// display state changes. The mesh object has an identity transform because the
    /// arc points are already in world space (like the former world-space LineRenderers).
    /// </summary>
    private void BuildEdgeMesh()
    {
        int pointsPerEdge = builtSegments + 1;
        int verticesPerEdge = pointsPerEdge * 2;
        int vertexCount = edgeInstances.Count * verticesPerEdge;

        edgeVertices = new Vector3[vertexCount];
        edgeDirections = new Vector3[vertexCount];
        var indices = new int[edgeInstances.Count * builtSegments * 6];
        edgeUVs = new Vector2[vertexCount];
        edgeColors = new Color32[vertexCount];
        edgeFlow = new Vector3[vertexCount];

        // Traffic of a route -> 0..1 on a log scale between the quietest and the busiest loaded route.
        float minLog = float.MaxValue, maxLog = 0f;
        foreach (GraphEdge e in edgeInstances)
        {
            float l = Mathf.Log(Mathf.Max(1, e.weight));
            minLog = Mathf.Min(minLog, l);
            maxLog = Mathf.Max(maxLog, l);
        }

        int ii = 0;
        foreach (GraphEdge e in edgeInstances)
        {
            int first = e.index * verticesPerEdge;
            WriteEdgeGeometry(e);
            // 0.15 .. 1: even the quietest route gets a visible flow.
            float traffic = maxLog > minLog ? Mathf.Lerp(0.15f, 1f, (Mathf.Log(Mathf.Max(1, e.weight)) - minLog) / (maxLog - minLog)) : 1f;
            // Direction when the data has it (EUROCONTROL: flights each way); else both ways, a little weaker.
            float forward = traffic * 0.8f, backward = traffic * 0.8f;
            if (e.data != null && e.data.forward + e.data.backward > 0)
            {
                float most = Mathf.Max(e.data.forward, e.data.backward);
                forward = traffic * e.data.forward / most;
                backward = traffic * e.data.backward / most;
            }
            for (int v = first; v < first + verticesPerEdge; v++)
            {
                edgeUVs[v] = new Vector2((v - first) % 2 == 0 ? -1f : 1f, 0f);
                edgeFlow[v].y = forward;
                edgeFlow[v].z = backward;
            }
            for (int seg = 0; seg < builtSegments; seg++)
            {
                // Point seg -> vertices v, v+1; point seg+1 -> v+2, v+3.
                int v = first + seg * 2;
                indices[ii++] = v;
                indices[ii++] = v + 2;
                indices[ii++] = v + 1;
                indices[ii++] = v + 1;
                indices[ii++] = v + 2;
                indices[ii++] = v + 3;
            }
        }

        edgeMesh = new Mesh { name = "Graph Edges" };
        edgeMesh.indexFormat = vertexCount > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        edgeMesh.MarkDynamic();
        edgeMesh.vertices = edgeVertices;
        edgeMesh.normals = edgeDirections;
        edgeMesh.SetUVs(0, edgeUVs);
        edgeMesh.SetUVs(1, edgeFlow);
        edgeMesh.colors32 = edgeColors;
        edgeMesh.SetIndices(indices, MeshTopology.Triangles, 0);
        UpdateEdgeBounds();

        edgesObject = new GameObject("Edges (GraphLoader)");
        edgesObject.AddComponent<MeshFilter>().sharedMesh = edgeMesh;
        MeshRenderer meshRenderer = edgesObject.AddComponent<MeshRenderer>();
        meshRenderer.sharedMaterial = CreateEdgeMaterial();
        meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
        meshRenderer.receiveShadows = false;
        meshRenderer.lightProbeUsage = LightProbeUsage.Off;
        meshRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

        edgesDirty = true;
    }

    /// <summary>Writes an edge's centre-line points and directions into the mesh arrays (2 vertices per point).</summary>
    private void WriteEdgeGeometry(GraphEdge e)
    {
        int pointsPerEdge = builtSegments + 1;
        int vi = e.index * pointsPerEdge * 2;
        float along = 0f;
        for (int p = 0; p < pointsPerEdge; p++)
        {
            Vector3 direction = e.points[Mathf.Min(p + 1, pointsPerEdge - 1)] - e.points[Mathf.Max(p - 1, 0)];
            if (p > 0) along += Vector3.Distance(e.points[p], e.points[p - 1]);
            edgeVertices[vi] = edgeVertices[vi + 1] = e.points[p];
            edgeDirections[vi] = edgeDirections[vi + 1] = direction;
            edgeFlow[vi].x = edgeFlow[vi + 1].x = along;
            vi += 2;
        }
    }

    private void UpdateEdgeBounds()
    {
        edgeMesh.RecalculateBounds();
        // Ribbons are widened in the shader, beyond the centre-line bounds.
        Bounds bounds = edgeMesh.bounds;
        bounds.Expand(1f);
        edgeMesh.bounds = bounds;
    }

    /// <summary>
    /// Recomputes the arcs of `edges` from their airports' current positions and updates
    /// the mesh: call it after moving airports at runtime (e.g. CityClusters gathering a
    /// city's airports in one spot). GraphEdge.points follow, so picking stays right.
    /// </summary>
    public void RebuildEdges(IEnumerable<GraphEdge> edges)
    {
        if (edgeMesh == null) return;
        bool any = false;
        foreach (GraphEdge e in edges)
        {
            FillArc(nodeInstances[e.sourceId].transform.position, nodeInstances[e.targetId].transform.position, e.points);
            for (int i = 0; i < e.points.Length; i++)
            {
                if (e.points[i].y < MinEdgeY) e.points[i].y = MinEdgeY;
            }
            WriteEdgeGeometry(e);
            any = true;
        }
        if (!any) return;
        edgeMesh.vertices = edgeVertices;
        edgeMesh.normals = edgeDirections;
        edgeMesh.SetUVs(1, edgeFlow);
        UpdateEdgeBounds();
    }

    /// <summary>
    /// Route flow settings for the edge shader. The dots only show on a route drawn wider than at rest
    /// (the selection's highlight): the shader reads the ribbon width, so no extra mesh upload is needed.
    /// </summary>
    /// <summary>Light dots only on routes at least this strong (0..1; 0 = all). Set at runtime (NightLook).</summary>
    public float FlowFrom { get; set; }

    // Another colour scale for the routes (0 = quietest .. 1 = busiest), or null = edgeLowColor .. edgeHighColor.
    private System.Func<float, Color> edgePalette;

    /// <summary>
    /// Recolours the routes with another scale, or with null the Inspector's again; the community view keeps its
    /// colours. The caller refreshes the selection (GraphSelector.RefreshSelection).
    /// </summary>
    public void SetEdgePalette(System.Func<float, Color> palette)
    {
        edgePalette = palette;
        foreach (GraphEdge edge in edgeInstances)
        {
            edge.baseColor = EdgeColor(edge.weight, nodeInstances[edge.sourceId].community, nodeInstances[edge.targetId].community);
            SetEdgeDisplay(edge, edge.baseColor, edgeWidth);
        }
    }

    private void ApplyRouteFlow()
    {
        if (runtimeEdgeMaterial == null) return;
        bool on = routeFlow != RouteFlowMode.Off && !Comfort.ReduceMotion;
        float widthScale = Layout != null ? Layout.EdgeWidthScale : 1f;
        float minWidth = routeFlow == RouteFlowMode.HighlightedRoutes ? edgeWidth * widthScale * 1.3f : 0f;
        runtimeEdgeMaterial.SetFloat("_FlowAmount", on ? 1f : 0f);
        runtimeEdgeMaterial.SetFloat("_FlowMinWidth", minWidth);
        runtimeEdgeMaterial.SetFloat("_FlowFrom", FlowFrom);
        runtimeEdgeMaterial.SetVector("_FlowSpacing", new Vector4(flowSpacing.x, flowSpacing.y, 0f, 0f));
        runtimeEdgeMaterial.SetVector("_FlowSpeed", new Vector4(flowSpeed.x, flowSpeed.y, 0f, 0f));
        runtimeEdgeMaterial.SetColor("_FlowColor", flowColor);
        runtimeEdgeMaterial.SetFloat("_FlowSharpness", flowSharpness);
    }

    /// <summary>
    /// Keeps edges hidden whatever the filter or the selection (e.g. routes inside a
    /// collapsed city, whose airports sit in one spot), or shows them again.
    /// </summary>
    public void SetEdgesSuppressed(IEnumerable<GraphEdge> edges, bool suppressed)
    {
        foreach (GraphEdge e in edges)
        {
            if (suppressed) suppressedEdges.Add(e);
            else suppressedEdges.Remove(e);
        }
        ApplyEdgeFilter();
    }

    /// <summary>
    /// On: every airport and route disappears until StreamReveal brings it back. Off: all as before.
    /// A mask on top of filter, month, selection and suppression: it changes none of them.
    /// </summary>
    public void SetStreamMask(bool on)
    {
        streamEdges = on ? new HashSet<GraphEdge>() : null;
        streamNodes = on ? new HashSet<GraphNode>() : null;
        streamPeek.Clear();
        foreach (GraphNode node in nodeInstances.Values) SetNodeDrawn(node, !on);
        edgesDirty = true;
    }

    /// <summary>Shows one route and its two airports while the mask is on; false if the graph has no such route.</summary>
    public bool StreamReveal(string from, string to)
    {
        if (streamEdges == null || from == null || to == null) return false;
        foreach (GraphEdge e in EdgesOf(from))
        {
            if (!(e.sourceId == from && e.targetId == to) && !(e.sourceId == to && e.targetId == from)) continue;
            if (streamEdges.Add(e)) edgesDirty = true;
            foreach (string id in new[] { from, to })
            {
                GraphNode node = nodeInstances[id];
                if (streamNodes.Add(node)) SetNodeDrawn(node, true);
            }
            return true;
        }
        return false;
    }

    /// <summary>True while the stream mask keeps this route out of sight (it is not pickable then).</summary>
    public bool StreamHidden(GraphEdge edge) => streamEdges != null && !streamEdges.Contains(edge);

    // Airports shown only for the moment, although the mask would hide them (SetStreamPeek).
    private readonly List<GraphNode> streamPeek = new List<GraphNode>();

    /// <summary>
    /// While the mask is on: also draws these two airports (either may be null) until the next call; (null, null)
    /// ends it. For a selected aircraft whose airports the stream graph has not revealed. The counts stay as they are.
    /// </summary>
    public void SetStreamPeek(GraphNode a, GraphNode b)
    {
        foreach (GraphNode node in streamPeek)
        {
            if (node != null && streamNodes != null && !streamNodes.Contains(node)) SetNodeDrawn(node, false);
        }
        streamPeek.Clear();
        if (streamNodes == null) return;
        foreach (GraphNode node in new[] { a, b })
        {
            if (node == null || streamNodes.Contains(node)) continue;
            // Renderer only: not clickable, a click would end the peek and hide the airport it just selected.
            if (node.TryGetComponent(out Renderer renderer)) renderer.enabled = true;
            streamPeek.Add(node);
        }
    }

    public int StreamNodeCount => streamNodes != null ? streamNodes.Count : 0;
    public int StreamEdgeCount => streamEdges != null ? streamEdges.Count : 0;

    // Renderer and collider only: CityClusters switches the GameObject itself.
    private static void SetNodeDrawn(GraphNode node, bool drawn)
    {
        if (node.TryGetComponent(out Renderer renderer)) renderer.enabled = drawn;
        if (node.TryGetComponent(out Collider collider)) collider.enabled = drawn;
    }

    /// <summary>Traffic that sets an airport's size in the current view (month, segment), on the all-months scale.</summary>
    public float ShownValue(GraphNode node)
    {
        return DisplayValue(node) * periodScale * segmentScale;
    }

    /// <summary>Sphere diameter for a shown value (nodeBaseSize + nodeSizePerSqrtValue * sqrt(value)).</summary>
    public float NodeSize(float shownValue)
    {
        float size = nodeBaseSize + nodeSizePerSqrtValue * Mathf.Sqrt(Mathf.Max(0f, shownValue));
        return Layout != null ? size * Layout.NodeScale : size;
    }

    /// <summary>An airport's position in the data's own layout (x, y, z of the nodes file), local.</summary>
    public Vector3 DataPosition(GraphNode node)
    {
        if (node.data == null) return node.transform.localPosition;
        return new Vector3(node.data.x, node.data.y * altitudeScale, node.data.z) * positionScale;
    }

    /// <summary>Where an airport rests in the current layout (local): the layout's home, else DataPosition.</summary>
    public Vector3 HomePosition(GraphNode node)
    {
        return Layout != null ? Layout.Home(node) : DataPosition(node);
    }

    /// <summary>
    /// Switches where airports rest and how routes are drawn (null = the data's own layout).
    /// Sizes and route widths follow at once; moving the airports to HomePosition and
    /// RebuildEdges are up to the caller, which usually animates them (GeoMapView).
    /// </summary>
    public void SetLayout(IGraphLayout layout)
    {
        Layout = layout;
        if (!IsLoaded) return;
        ApplyNodeStyle();
        edgesDirty = true;
        LayoutChanged?.Invoke();
    }

    /// <summary>The current route fade (SetEdgeFade).</summary>
    public float EdgeFade => edgeFade;

    /// <summary>Fades every route (1 = as styled, 0 = invisible), e.g. while airports move.</summary>
    public void SetEdgeFade(float fade)
    {
        edgeFade = Mathf.Clamp01(fade);
        ApplyEdgeTint();
    }

    /// <summary>
    /// Dims every route for as long as something else needs the attention (1 = normal),
    /// e.g. the flight simulation's aircraft; kept through SetEdgeFade.
    /// </summary>
    public void SetEdgeDimming(float dimming)
    {
        edgeDimming = Mathf.Clamp01(dimming);
        ApplyEdgeTint();
    }

    private void ApplyEdgeTint()
    {
        if (runtimeEdgeMaterial == null || edgesObject == null) return;
        runtimeEdgeMaterial.SetColor("_Tint", edgeTint * (edgeFade * edgeDimming));
        edgesObject.SetActive(edgeFade * edgeDimming > 0f);
    }

    /// <summary>Runtime copy of the ribbon material with edgeIntensity applied to _Tint.</summary>
    private Material CreateEdgeMaterial()
    {
        Material source = edgeMaterial;
        if (source != null && source.shader.name != EdgeShaderName)
        {
            Debug.LogWarning($"GraphLoader: edgeMaterial '{source.name}' does not use {EdgeShaderName}; " +
                             "ignoring it. Create a material with that shader and assign it.");
            source = null;
        }

        if (source != null)
        {
            runtimeEdgeMaterial = new Material(source);
        }
        else
        {
            Shader shader = Shader.Find(EdgeShaderName);
            if (shader == null)
            {
                Debug.LogError($"GraphLoader: shader {EdgeShaderName} not found. Assign a material using it to edgeMaterial.");
                return null;
            }
            runtimeEdgeMaterial = new Material(shader);
        }

        runtimeEdgeMaterial.name = "Graph Edges (runtime)";
        // Before the other transparent things (panels, labels): the route mesh's centre is near
        // the viewer, so distance sorting would draw it last, over the dashboard and info card.
        runtimeEdgeMaterial.renderQueue = (int)RenderQueue.Transparent - 10;
        Color tint = runtimeEdgeMaterial.GetColor("_Tint");
        edgeTint = new Color(tint.r * edgeIntensity, tint.g * edgeIntensity, tint.b * edgeIntensity, tint.a);
        runtimeEdgeMaterial.SetColor("_Tint", edgeTint);
        return runtimeEdgeMaterial;
    }

    /// <summary>Writes every edge's colour / width (0 when hidden) into the mesh.</summary>
    private void UploadEdgeDisplay()
    {
        int verticesPerEdge = (builtSegments + 1) * 2;
        var hidden = new Color32(0, 0, 0, 0);
        float widthScale = Layout != null ? Layout.EdgeWidthScale : 1f;
        foreach (GraphEdge e in edgeInstances)
        {
            // Stream mask: a streamed route shows even when it is not in the resting set.
            bool drawn = streamEdges == null ? e.visible
                : streamEdges.Contains(e) && !suppressedEdges.Contains(e) && PassesFilter(e);
            Color32 color = drawn ? (Color32)e.displayColor : hidden;
            float width = drawn ? e.displayWidth * widthScale : 0f;
            int start = e.index * verticesPerEdge;
            for (int v = start; v < start + verticesPerEdge; v++)
            {
                edgeColors[v] = color;
                edgeUVs[v].y = width;
            }
        }
        edgeMesh.colors32 = edgeColors;
        edgeMesh.SetUVs(0, edgeUVs);
        edgesDirty = false;
    }

    /// <summary>Sets how an edge is drawn (colour may be dimmed / highlighted); uploaded at the end of the frame.</summary>
    public void SetEdgeDisplay(GraphEdge edge, Color color, float width)
    {
        edge.displayColor = color;
        edge.displayWidth = width;
        edgesDirty = true;
    }

    /// <summary>
    /// Finds the floor once: the assigned one, else the teleport area with the largest
    /// horizontal footprint (the walkable floor), else none (y = 0).
    /// </summary>
    private void ResolveFloor()
    {
        if (!floorResolved)
        {
            floorResolved = true;
            if (floor == null)
            {
                float bestArea = 0f;
                foreach (BaseTeleportationInteractable area in FindObjectsByType<BaseTeleportationInteractable>(FindObjectsSortMode.None))
                {
                    Collider c = area.GetComponentInChildren<Collider>();
                    if (c == null || !c.enabled) continue;
                    float footprint = c.bounds.size.x * c.bounds.size.z;
                    if (footprint > bestArea)
                    {
                        bestArea = footprint;
                        floor = c.transform;
                    }
                }
            }
            if (floor != null) floorCollider = floor.GetComponentInChildren<Collider>();
            Debug.Log($"GraphLoader: edges stay {minEdgeHeight:F2} m above " +
                      (floor != null ? $"the floor '{floor.name}'" : "y = 0 (no floor found)"));
        }
        FloorY = ReadFloorY();
    }

    private float ReadFloorY()
    {
        if (floorCollider != null && floorCollider.enabled && floorCollider.gameObject.activeInHierarchy) return floorCollider.bounds.max.y;
        return floor != null ? floor.position.y : 0f;
    }

    /// <summary>Quadratic Bézier from a to b whose midpoint is lifted along +Y (or the layout's shape).</summary>
    private void FillArc(Vector3 a, Vector3 b, Vector3[] points)
    {
        if (Layout != null)
        {
            Layout.FillEdge(a, b, points);
            return;
        }
        if (edgeShape == EdgeShape.AroundCenter)
        {
            FillArcAroundCenter(a, b, points);
            return;
        }

        float chord = Vector3.Distance(a, b);
        Vector3 control = (a + b) * 0.5f + Vector3.up * (chord * edgeArcHeight * 2f);
        int n = points.Length - 1;
        for (int i = 0; i <= n; i++)
        {
            float t = (float)i / n;
            float u = 1f - t;
            points[i] = u * u * a + 2f * u * t * control + t * t * b;
        }
    }

    /// <summary>
    /// Arc around this object's position (the viewer's head in the immersive view);
    /// the radius is interpolated between the endpoints, so no edge passes through the head.
    /// GreatCircle: the direction follows the shortest great circle, giving natural
    /// arcs over or under the viewer; an arc that would come closer to the floor than
    /// minEdgeHeight is lifted as a whole (see FillGreatCircle) so its lowest point
    /// just touches that height, a smooth tangent dip instead of sliding along the floor.
    /// Horizontal: azimuth and elevation are interpolated separately, so the arc
    /// never dips below its lower endpoint and goes round the viewer instead.
    /// </summary>
    private void FillArcAroundCenter(Vector3 a, Vector3 b, Vector3[] points)
    {
        Vector3 center = transform.position;
        Vector3 da = a - center;
        Vector3 db = b - center;
        float ra = da.magnitude;
        float rb = db.magnitude;
        int n = points.Length - 1;
        if (ra < 1e-4f || rb < 1e-4f)
        {
            // Endpoint at the centre: no direction to interpolate, fall back to a straight line.
            for (int i = 0; i <= n; i++) points[i] = Vector3.Lerp(a, b, (float)i / n);
            return;
        }

        if (aroundCenterPath == AroundCenterPath.GreatCircle)
        {
            Vector3 ua = da / ra;
            Vector3 ub = db / rb;
            float minY = MinEdgeY;
            if (FillGreatCircle(center, ua, ub, ra, rb, 0f, points) < minY)
            {
                // Smallest lift (binary search) that keeps the whole arc at or above minEdgeHeight:
                // the lowest point then just touches it.
                float low = 0f;
                float high = Mathf.PI * 0.5f;
                for (int iteration = 0; iteration < 20; iteration++)
                {
                    float mid = (low + high) * 0.5f;
                    if (FillGreatCircle(center, ua, ub, ra, rb, mid, points) >= minY) high = mid;
                    else low = mid;
                }
                FillGreatCircle(center, ua, ub, ra, rb, high, points);
            }
            return;
        }

        float elevationA = Mathf.Asin(Mathf.Clamp(da.y / ra, -1f, 1f));
        float elevationB = Mathf.Asin(Mathf.Clamp(db.y / rb, -1f, 1f));
        float azimuthA = Mathf.Atan2(da.x, da.z);
        float azimuthB = Mathf.Atan2(db.x, db.z);
        float deltaAzimuth = Mathf.DeltaAngle(azimuthA * Mathf.Rad2Deg, azimuthB * Mathf.Rad2Deg) * Mathf.Deg2Rad;

        for (int i = 0; i <= n; i++)
        {
            float t = (float)i / n;
            float radius = Mathf.Lerp(ra, rb, t);
            float elevation = Mathf.Lerp(elevationA, elevationB, t);
            float azimuth = azimuthA + deltaAzimuth * t;
            float horizontal = radius * Mathf.Cos(elevation);
            points[i] = center + new Vector3(horizontal * Mathf.Sin(azimuth), radius * Mathf.Sin(elevation), horizontal * Mathf.Cos(azimuth));
        }
    }

    /// <summary>
    /// Great-circle arc from direction ua to ub (radius lerped from ra to rb) whose
    /// elevation is raised by lift * sin(pi * t): zero at both endpoints, largest in
    /// the middle, so the lifted arc stays smooth. Returns the lowest world y.
    /// </summary>
    private static float FillGreatCircle(Vector3 center, Vector3 ua, Vector3 ub, float ra, float rb, float lift, Vector3[] points)
    {
        int n = points.Length - 1;
        float lowest = float.PositiveInfinity;
        for (int i = 0; i <= n; i++)
        {
            float t = (float)i / n;
            float radius = Mathf.Lerp(ra, rb, t);
            Vector3 direction = Vector3.Slerp(ua, ub, t);
            float elevation = Mathf.Asin(Mathf.Clamp(direction.y, -1f, 1f)) + lift * Mathf.Sin(Mathf.PI * t);
            float azimuth = Mathf.Atan2(direction.x, direction.z);
            float horizontal = radius * Mathf.Cos(elevation);
            points[i] = center + new Vector3(horizontal * Mathf.Sin(azimuth), radius * Mathf.Sin(elevation), horizontal * Mathf.Cos(azimuth));
            lowest = Mathf.Min(lowest, points[i].y);
        }
        return lowest;
    }

    /// <summary>
    /// Sets a node's display colour, applying nodeIntensity (HDR glow). Use this
    /// instead of writing material.color so highlight / dim keep the glow.
    /// </summary>
    public void SetNodeColor(Renderer renderer, Color color)
    {
        Color hdr = color * nodeIntensity;
        hdr.a = color.a;
        if (!nodeMaterialCache.TryGetValue(hdr, out Material material))
        {
            // Template: nodeMaterial, else the primitive's default material (captured before we replace it).
            if (nodeMaterialTemplate == null) nodeMaterialTemplate = nodeMaterial != null ? nodeMaterial : renderer.sharedMaterial;
            material = new Material(nodeMaterialTemplate) { name = "Graph Node " + ColorUtility.ToHtmlStringRGBA(color) };
            material.color = hdr;
            nodeMaterialCache.Add(hdr, material);
        }
        renderer.sharedMaterial = material;
    }

    /// <summary>Shows only edges whose weight is >= threshold.</summary>
    public void SetEdgeWeightThreshold(float threshold)
    {
        edgeWeightThreshold = threshold;
        ApplyEdgeFilter();
    }

    /// <summary>Back to the resting edge set (used when the selection is cleared).</summary>
    public void ResetEdgeVisibility()
    {
        foreach (GraphEdge edge in edgeInstances)
        {
            edge.visible = restVisibleEdges.Contains(edge);
        }
        edgesDirty = true;
    }

    /// <summary>Resting edge set plus `extra` (e.g. a selected node's edges, even if filtered out).</summary>
    public void RevealEdges(IEnumerable<GraphEdge> extra)
    {
        ResetEdgeVisibility();
        foreach (GraphEdge edge in extra)
        {
            // A filtered-out edge stays hidden even for the selection.
            if (PassesFilter(edge)) edge.visible = true;
        }
    }

    /// <summary>
    /// Filter the graph: only flights of one market segment (null = all), only routes
    /// touching one country (null = all), only routes with at least minWeight flights
    /// (counted in the segment when one is set). With a segment, node sizes follow the
    /// airports' flights in that segment. Airports outside the filter are dimmed.
    /// </summary>
    public void SetFilter(string segment, string country, int minWeight)
    {
        FilterSegment = string.IsNullOrEmpty(segment) ? null : segment;
        FilterCountry = string.IsNullOrEmpty(country) ? null : country;
        FilterMinWeight = Mathf.Max(0, minWeight);
        ApplyNodeStyle();
        ApplyEdgeFilter();
        FilterChanged?.Invoke();
    }

    /// <summary>
    /// Shows one month (index into Meta.periods) or, with -1, all months together.
    /// Airport sizes, focus and the visible routes follow that month's traffic, combined
    /// with SetFilter; colours keep the all-months ranking, so an airport keeps its colour
    /// while time runs. GraphSelector re-applies the current selection afterwards.
    /// </summary>
    public void SetPeriod(int period)
    {
        period = HasTimeAxis ? Mathf.Clamp(period, -1, Meta.periods.Length - 1) : -1;
        if (period == Period) return;
        Period = period;
        ApplyNodeStyle();
        ApplyEdgeFilter();
        PeriodChanged?.Invoke();
    }

    /// <summary>Month label ("2020-04") of a period index, or null.</summary>
    public string PeriodName(int period)
    {
        return HasTimeAxis && period >= 0 && period < Meta.periods.Length ? Meta.periods[period] : null;
    }

    /// <summary>
    /// Flights on the edge in the current view: one month or all months, one market
    /// segment or all. Segments have no monthly split, so a segment within one month
    /// is estimated from the edge's segment shares over all months.
    /// </summary>
    public int FilteredWeight(GraphEdge edge)
    {
        EdgeData d = edge.data;
        if (HasPeriod)
        {
            int month = MonthCount(d != null ? d.monthly : null);
            return FilterSegment == null ? month : Mathf.RoundToInt(month * SegmentShare(d != null ? d.segments : null));
        }
        return FilterSegment == null ? edge.weight : SegmentCount(d != null ? d.segments : null);
    }

    /// <summary>Airport traffic in the current view (month / segment), like FilteredWeight.</summary>
    public int DisplayValue(GraphNode node)
    {
        NodeData d = node.data;
        if (HasPeriod)
        {
            int month = MonthCount(d != null ? d.monthly : null);
            return FilterSegment == null ? month : Mathf.RoundToInt(month * SegmentShare(d != null ? d.segments : null));
        }
        return FilterSegment == null ? node.value : SegmentCount(d != null ? d.segments : null);
    }

    private int MonthCount(int[] monthly)
    {
        return monthly != null && Period < monthly.Length ? monthly[Period] : 0;
    }

    private int SegmentCount(Dictionary<string, int> segments)
    {
        return segments != null && FilterSegment != null && segments.TryGetValue(FilterSegment, out int v) ? v : 0;
    }

    private float SegmentShare(Dictionary<string, int> segments)
    {
        if (segments == null) return 0f;
        long known = 0;
        foreach (int v in segments.Values) known += v;
        return known > 0 ? (float)SegmentCount(segments) / known : 0f;
    }

    public bool PassesFilter(GraphEdge edge)
    {
        if (suppressedEdges.Count > 0 && suppressedEdges.Contains(edge)) return false;
        if (!HasFilter && !HasPeriod) return true;
        int weight = FilteredWeight(edge);
        if (weight <= 0 || !AtLeast(weight, FilterMinWeight)) return false;
        if (FilterCountry != null && CountryOf(nodeInstances[edge.sourceId]) != FilterCountry &&
            CountryOf(nodeInstances[edge.targetId]) != FilterCountry) return false;
        return true;
    }

    /// <summary>
    /// weight (flights in the current view) reaches minWeight (flights over all months),
    /// compared per day, so one threshold means the same for a single month and for all.
    /// </summary>
    private bool AtLeast(int weight, int minWeight)
    {
        if (minWeight <= 0) return true;
        if (!HasPeriod) return weight >= minWeight;
        return (double)weight / Mathf.Max(1, Meta.periodDays[Period]) >= (double)minWeight / Meta.days;
    }

    /// <summary>False for airports the filter / month leaves out (no traffic in the segment or month, other country).</summary>
    public bool NodeInFocus(GraphNode node)
    {
        if ((FilterSegment != null || HasPeriod) && DisplayValue(node) <= 0) return false;
        if (FilterCountry != null && CountryOf(node) != FilterCountry) return false;
        return true;
    }

    private static string CountryOf(GraphNode node)
    {
        return node.data != null ? node.data.country : null;
    }

    /// <summary>Node colours (view mode + filter / month dimming) and sizes (segment, month).</summary>
    private void ApplyNodeStyle()
    {
        // One month is scaled to the whole time axis (flights per day x all days), so an
        // airport at its average level is as big as in the all-months view and the COVID
        // months visibly shrink.
        periodScale = HasPeriod ? (float)Meta.days / Mathf.Max(1, Meta.periodDays[Period]) : 1f;
        // With a segment, its biggest airport (all months) is as big as the biggest overall.
        segmentScale = 1f;
        if (FilterSegment != null)
        {
            int maxSegment = 1;
            foreach (GraphNode node in nodeInstances.Values)
            {
                maxSegment = Mathf.Max(maxSegment, SegmentCount(node.data != null ? node.data.segments : null));
            }
            segmentScale = (float)maxNodeValue / maxSegment;
        }
        foreach (GraphNode node in nodeInstances.Values)
        {
            node.transform.localScale = Vector3.one * NodeSize(ShownValue(node));

            Color color = NodeColor(node.value, node.community);
            if (!NodeInFocus(node))
            {
                color *= filteredNodeBrightness;
                color.a = 1f;
            }
            node.baseColor = color;
            Renderer renderer = node.GetComponent<Renderer>();
            if (renderer != null) SetNodeColor(renderer, node.baseColor);
        }
    }

    private void ApplyEdgeFilter()
    {
        var ranked = new List<GraphEdge>(edgeInstances);
        ranked.Sort(CompareImportance);
        int limit = maxVisibleEdges < 0 ? ranked.Count : maxVisibleEdges;

        restVisibleEdges.Clear();
        if (RegionalView)
        {
            // Up to `limit` edges inside communities plus a few faint ones between them.
            int interLimit = maxVisibleEdges < 0 ? ranked.Count : regionalInterEdges;
            int intra = 0;
            int inter = 0;
            foreach (GraphEdge edge in ranked)
            {
                if (edge.weight < edgeWeightThreshold || !PassesFilter(edge)) continue;
                bool inside = nodeInstances[edge.sourceId].community == nodeInstances[edge.targetId].community;
                if (inside && intra < limit)
                {
                    restVisibleEdges.Add(edge);
                    intra++;
                }
                else if (!inside && inter < interLimit)
                {
                    restVisibleEdges.Add(edge);
                    inter++;
                }
            }
        }
        else
        {
            foreach (GraphEdge edge in ranked)
            {
                if (restVisibleEdges.Count >= limit) break;
                if (edge.weight >= edgeWeightThreshold && PassesFilter(edge)) restVisibleEdges.Add(edge);
            }
        }
        ResetEdgeVisibility();
    }

    /// <summary>
    /// Switches between the top-routes view (value / weight colours, most important
    /// edges) and the regional view (community colours, edges inside communities,
    /// a few faint ones between them). Recolours and refilters in place; the caller
    /// should clear the selection first so no highlight is left on old colours.
    /// </summary>
    public void SetRegionalView(bool regional)
    {
        RegionalView = regional;
        colorByCommunity = regional;
        ApplyNodeStyle();
        foreach (GraphEdge edge in edgeInstances)
        {
            edge.baseColor = EdgeColor(edge.weight, nodeInstances[edge.sourceId].community, nodeInstances[edge.targetId].community);
            SetEdgeDisplay(edge, edge.baseColor, edgeWidth);
        }
        ApplyEdgeFilter();
    }

    /// <summary>Distinct community ids, largest community first.</summary>
    public IReadOnlyList<int> Communities
    {
        get
        {
            BuildCommunityIndex();
            var ids = new List<int>(communityMembers.Keys);
            ids.Sort((x, y) => communityMembers[y].Count != communityMembers[x].Count
                ? communityMembers[y].Count.CompareTo(communityMembers[x].Count)
                : x.CompareTo(y));
            return ids;
        }
    }

    /// <summary>Airports of a community, biggest (by value) first.</summary>
    public IReadOnlyList<GraphNode> CommunityMembers(int community)
    {
        BuildCommunityIndex();
        return communityMembers.TryGetValue(community, out List<GraphNode> list) ? list : (IReadOnlyList<GraphNode>)System.Array.Empty<GraphNode>();
    }

    /// <summary>Automatic community name from its biggest airports, e.g. "IST · SAW · VIE".</summary>
    public string CommunityName(int community, int airports = 3)
    {
        IReadOnlyList<GraphNode> members = CommunityMembers(community);
        var codes = new List<string>();
        for (int i = 0; i < members.Count && i < airports; i++) codes.Add(members[i].ShortCode);
        return string.Join(" · ", codes);
    }

    public Color CommunityColor(int community)
    {
        return communityColors.Length > 0 ? communityColors[Mathf.Abs(community) % communityColors.Length] : Color.white;
    }

    private void BuildCommunityIndex()
    {
        if (communityMembers.Count > 0 || nodeInstances.Count == 0) return;
        foreach (GraphNode node in nodeInstances.Values)
        {
            if (!communityMembers.TryGetValue(node.community, out List<GraphNode> list))
            {
                list = new List<GraphNode>();
                communityMembers.Add(node.community, list);
            }
            list.Add(node);
        }
        foreach (List<GraphNode> list in communityMembers.Values)
        {
            list.Sort((x, y) => x.value != y.value ? y.value.CompareTo(x.value) : string.CompareOrdinal(x.id, y.id));
        }
    }

    /// <summary>Community colour, or the value gradient (rounded so nodes can share materials).</summary>
    private Color NodeColor(int value, int community)
    {
        if (colorByCommunity && communityColors.Length > 0) return CommunityColor(community);
        float gradient = Mathf.Round(GradientPosition(value, maxNodeValue, sortedNodeValues) * (GradientSteps - 1)) / (GradientSteps - 1);
        return Color.Lerp(nodeLowColor, nodeHighColor, gradient);
    }

    /// <summary>Community colour inside a community / faint between them, or the weight gradient.</summary>
    private Color EdgeColor(int weight, int communityA, int communityB)
    {
        if (colorByCommunity && communityColors.Length > 0)
        {
            if (communityA != communityB) return interCommunityEdgeColor;
            Color color = CommunityColor(communityA);
            color.a = communityEdgeAlpha;
            return color;
        }
        float position = GradientPosition(weight, maxEdgeWeight, sortedEdgeWeights);
        return edgePalette != null ? edgePalette(position) : Color.Lerp(edgeLowColor, edgeHighColor, position);
    }

    /// <summary>
    /// Position 0..1 of a value on the colour gradient. Rank: share of items smaller
    /// than it (equal values get the same colour), so colours spread evenly however
    /// skewed the traffic is. Sqrt / Linear: value relative to the maximum.
    /// </summary>
    private float GradientPosition(int value, int max, int[] sorted)
    {
        switch (colorScale)
        {
            case ColorScale.Linear:
                return max > 0 ? Mathf.Clamp01((float)value / max) : 0f;
            case ColorScale.Sqrt:
                return max > 0 ? Mathf.Sqrt(Mathf.Clamp01((float)value / max)) : 0f;
            default:
                if (sorted.Length < 2) return 0f;
                int index = System.Array.BinarySearch(sorted, value);
                if (index < 0) index = ~index;
                while (index > 0 && sorted[index - 1] == value) index--;
                return (float)index / (sorted.Length - 1);
        }
    }

    /// <summary>Heavier first; ties: the edge whose weaker endpoint is bigger (hub-to-hub first); then file order for stability.</summary>
    private int CompareImportance(GraphEdge x, GraphEdge y)
    {
        int c = FilteredWeight(y).CompareTo(FilteredWeight(x));
        if (c != 0) return c;
        c = WeakerEndpointValue(y).CompareTo(WeakerEndpointValue(x));
        if (c != 0) return c;
        return x.index.CompareTo(y.index);
    }

    private int WeakerEndpointValue(GraphEdge e)
    {
        return Mathf.Min(nodeInstances[e.sourceId].value, nodeInstances[e.targetId].value);
    }
}
