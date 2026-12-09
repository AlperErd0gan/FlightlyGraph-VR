using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

/// <summary>
/// Simulated live stream (TASKS B41): polls the latest positions from
/// scripts/stream_replay.py --serve (later the same answer from an API over the cloud
/// store) and draws one aircraft per flight on the map or the dome. Unlike
/// FlightSimulator nothing is known in advance: each aircraft moves from its previous
/// report to its latest one, so the picture is one report behind.
/// L on the keyboard switches it. Map view and dome only (reports are lat / lon).
/// Not at the same time as the Live flights panel.
/// Cloud feed (aws/deploy.sh): if live_feed.txt is in Application.persistentDataPath (line 1 the
/// address, line 2 the token), it is used instead of feedUrl. The token never goes in the scene or git.
/// Uses HttpClient, so Unity's "Allow downloads over HTTP" setting does not matter.
/// </summary>
public class LiveFlights : MonoBehaviour
{
    [Tooltip("Found in the scene if unset.")]
    public GraphLoader graph;
    [Tooltip("Found in the scene if unset.")]
    public GeoMapView geoMap;
    [Tooltip("Address of the latest positions (stream_replay.py --serve 8765).")]
    public string feedUrl = "http://127.0.0.1:8765/positions";
    [Tooltip("File in persistentDataPath with the cloud address and token (two lines). Missing: feedUrl.")]
    public string cloudFeedFile = "live_feed.txt";
    [Tooltip("Keyboard key that switches the live stream on and off.")]
    public string toggleKey = "l";
    [Tooltip("Seconds between two requests.")]
    public float pollSeconds = 0.5f;
    [Tooltip("Aircraft are removed when no new report arrived for this long (s).")]
    public float staleSeconds = 5f;
    [Tooltip("Aircraft length on the map (m).")]
    public float aircraftSize = 0.038f;
    [Tooltip("Height of FL400 above the map (m).")]
    public float cruiseHeight = 0.04f;
    [Tooltip("Another colour than the recorded day, so the two are not mistaken for each other.")]
    public Color color = new Color(0.4f, 0.95f, 0.95f);
    [Tooltip("Material with GPU instancing. If unset, URP Unlit is looked up by name.")]
    public Material aircraftMaterial;
    [Tooltip("Route brightness while the stream is shown.")]
    [Range(0f, 1f)] public float routeDimming = 0.15f;

    [Serializable]
    private class Report
    {
        public string flight_id;
        public float lat;
        public float lon;
        public float fl;
        public float hdg;
        public string origin;      // null with a cloud feed deployed before the stream graph
        public string destination;
    }

    [Serializable]
    private class Feed
    {
        public string time;
        public List<Report> positions;
    }

    private class Aircraft
    {
        public Report previous;
        public Report latest;
        public Vector3 from;     // graph local space
        public Vector3 to;
        public Vector3 forward;
        public bool shown;
    }

    private const int MaxInstancesPerCall = 1023;

    private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };

    private readonly Dictionary<string, Aircraft> aircraft = new Dictionary<string, Aircraft>();
    private Matrix4x4[] matrices = new Matrix4x4[0];
    private InputAction toggleAction;
    private Coroutine polling;
    private FlightPanel panel;
    private VoiceAssistant voice;
    private Mesh mesh;
    private Material material;
    private string lastTime;
    private float lastReportAt;
    private float interval = 0.5f;
    private bool connected;
    private string url;
    private string token;
    private float wait;

    /// <summary>Raised once for every flight that appears in the feed: origin and destination (ICAO).</summary>
    public event Action<string, string> FlightSeen;

    public bool Shown { get; private set; }
    public int Count => aircraft.Count;

    private void Awake()
    {
        if (graph == null) graph = FindFirstObjectByType<GraphLoader>();
        toggleAction = new InputAction("Toggle Live Stream", InputActionType.Button, "<Keyboard>/" + toggleKey);
    }

    private void OnEnable()
    {
        toggleAction.Enable();
    }

    private void OnDisable()
    {
        toggleAction.Disable();
        Hide();
    }

    private void OnDestroy()
    {
        toggleAction.Dispose();
        if (material != null) Destroy(material);
        if (mesh != null) Destroy(mesh);
        if (geoMap != null)
        {
            geoMap.ModeChanged -= OnMapModeChanged;
            geoMap.Moved -= Reproject;
        }
    }

    private void Start()
    {
        if (geoMap == null) geoMap = FindFirstObjectByType<GeoMapView>();
        if (geoMap != null)
        {
            geoMap.ModeChanged += OnMapModeChanged;
            geoMap.Moved += Reproject;
        }
    }

    public void Toggle()
    {
        if (Shown) Hide();
        else Show();
    }

    public void Show()
    {
        if (Shown || geoMap == null || graph == null || !graph.IsLoaded || GuidedTour.InputLocked) return;
        if (!CreateRenderResources()) return;
        if (panel == null) panel = FindFirstObjectByType<FlightPanel>();
        if (panel != null && panel.IsOpen) panel.Close();
        Shown = true;
        connected = false;
        lastTime = null;
        graph.SetEdgeDimming(routeDimming);
        ReadSource();
        polling = StartCoroutine(Poll());
        Caption(geoMap.IsMap ? "Live stream on" : "Live stream on: open the map view to see it");
    }

    public void Hide()
    {
        if (!Shown) return;
        Shown = false;
        if (polling != null) StopCoroutine(polling);
        polling = null;
        aircraft.Clear();
        // The Live flights panel dims the routes itself.
        if (graph != null && (panel == null || !panel.IsOpen)) graph.SetEdgeDimming(1f);
    }

    // The cloud address and token from the file, else the local feed.
    private void ReadSource()
    {
        url = feedUrl;
        token = null;
        wait = pollSeconds;
        string path = Path.Combine(Application.persistentDataPath, cloudFeedFile);
        try
        {
            if (File.Exists(path))
            {
                string[] lines = File.ReadAllLines(path);
                if (lines.Length >= 2 && lines[0].Trim().StartsWith("https://"))
                {
                    url = lines[0].Trim();
                    token = lines[1].Trim();
                    wait = Mathf.Max(pollSeconds, 1f); // every request costs a little
                }
                else Debug.LogWarning($"LiveFlights: {path} needs an https address and a token on two lines.");
            }
        }
        catch (IOException ex)
        {
            Debug.LogWarning($"LiveFlights: cannot read {path} ({ex.Message}).");
        }
        Debug.Log($"LiveFlights: feed {(token != null ? "cloud" : "local")} {url} (cloud file: {path})");
    }

    private IEnumerator Poll()
    {
        bool warned = false;
        while (Shown)
        {
            Task<Feed> request = Fetch(url, token);
            while (!request.IsCompleted) yield return null;
            if (request.IsFaulted || request.IsCanceled)
            {
                if (!warned)
                {
                    warned = true;
                    string reason = request.Exception?.GetBaseException().Message ?? "timed out";
                    Debug.LogWarning($"LiveFlights: no feed at {url} ({reason}). " +
                                     (token != null ? "Check aws/deploy.sh up and the token." : "Start scripts/stream_replay.py --serve."));
                    Caption("Live stream: no feed. Start the replay script.");
                }
            }
            else
            {
                warned = false;
                Apply(request.Result);
            }
            yield return new WaitForSecondsRealtime(wait);
        }
    }

    // Request and parsing off the main thread, so the headset keeps its frame rate.
    private static Task<Feed> Fetch(string url, string token)
    {
        return Task.Run(async () =>
        {
            string json;
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (token != null) request.Headers.Add("x-feed-token", token);
                using (HttpResponseMessage response = await Http.SendAsync(request).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
            var settings = new JsonSerializerSettings { DateParseHandling = DateParseHandling.None };
            return JsonConvert.DeserializeObject<Feed>(json, settings);
        });
    }

    private void Apply(Feed feed)
    {
        if (feed == null || feed.positions == null || feed.time == null || feed.time == lastTime) return;
        float now = Time.unscaledTime;
        if (lastTime != null) interval = Mathf.Clamp(now - lastReportAt, 0.1f, staleSeconds);
        lastTime = feed.time;
        lastReportAt = now;

        var seen = new HashSet<string>();
        foreach (Report report in feed.positions)
        {
            if (report.flight_id == null) continue;
            seen.Add(report.flight_id);
            if (!aircraft.TryGetValue(report.flight_id, out Aircraft a))
            {
                a = new Aircraft { previous = report, latest = report };
                aircraft.Add(report.flight_id, a);
                FlightSeen?.Invoke(report.origin, report.destination);
            }
            else
            {
                a.previous = a.latest;
                a.latest = report;
            }
            Place(a);
        }

        // The feed lists every flight under way: the others have landed.
        var gone = new List<string>();
        foreach (string id in aircraft.Keys) if (!seen.Contains(id)) gone.Add(id);
        foreach (string id in gone) aircraft.Remove(id);

        if (!connected)
        {
            connected = true;
            Debug.Log($"LiveFlights: receiving {aircraft.Count} flights from {url}");
        }
    }

    // Positions on the map, in the graph's local space (as FlightSimulator.BuildTrajectory).
    private void Place(Aircraft a)
    {
        if (!geoMap.Ready || !geoMap.IsMap) { a.shown = false; return; }
        GeoMapProjection projection = geoMap.Projection;
        Vector2 latest = projection.Project(a.latest.lat, a.latest.lon);
        a.shown = latest.magnitude <= geoMap.MapRadiusDegrees;
        if (!a.shown) return;
        a.to = OnMap(latest, a.latest.fl);
        a.from = OnMap(projection.Project(a.previous.lat, a.previous.lon), a.previous.fl);

        float heading = a.latest.hdg * Mathf.Deg2Rad;
        float cosLat = Mathf.Max(0.1f, Mathf.Cos(a.latest.lat * Mathf.Deg2Rad));
        Vector2 ahead = projection.Project(a.latest.lat + Mathf.Cos(heading) * 0.2f,
                                           a.latest.lon + Mathf.Sin(heading) * 0.2f / cosLat);
        Vector3 forward = OnMap(ahead, a.latest.fl) - a.to;
        if (forward.sqrMagnitude > 1e-12f) a.forward = forward.normalized;
        else if (a.forward == Vector3.zero) a.forward = Vector3.up;
    }

    private Vector3 OnMap(Vector2 planar, float flightLevel)
    {
        return geoMap.Projection.Surface(planar, geoMap.nodeLift + Mathf.Max(0f, flightLevel) / 400f * cruiseHeight);
    }

    private void OnMapModeChanged(bool onMap) => Reproject();

    private void Reproject()
    {
        foreach (Aircraft a in aircraft.Values) Place(a);
    }

    private void Update()
    {
        if (toggleAction.WasPressedThisFrame() && !GuidedTour.InputLocked) Toggle();
        if (!Shown) return;
        if (GuidedTour.InputLocked || (panel != null && panel.IsOpen))
        {
            Hide();
            return;
        }
        if (lastTime != null && Time.unscaledTime - lastReportAt > staleSeconds)
        {
            aircraft.Clear(); // the stream stopped
            lastTime = null;
            connected = false;
        }
        if (!geoMap.Ready || !geoMap.IsMap || geoMap.Switching || aircraft.Count == 0) return;
        Draw();
    }

    private void Draw()
    {
        if (matrices.Length < aircraft.Count) matrices = new Matrix4x4[aircraft.Count + 512];
        Transform root = graph.transform;
        Vector3 up = root.TransformDirection(geoMap.Projection.normal);
        Vector3 scale = Vector3.one * (aircraftSize * geoMap.ViewScale);
        float u = Mathf.Clamp01((Time.unscaledTime - lastReportAt) / interval);
        int count = 0;
        foreach (Aircraft a in aircraft.Values)
        {
            if (!a.shown) continue;
            Vector3 position = root.TransformPoint(Vector3.Lerp(a.from, a.to, u));
            matrices[count++] = Matrix4x4.TRS(position, Quaternion.LookRotation(root.TransformDirection(a.forward), up), scale);
        }
        var parameters = new RenderParams(material)
        {
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
            layer = gameObject.layer,
            worldBounds = new Bounds(Vector3.zero, Vector3.one * 100000f),
        };
        for (int start = 0; start < count; start += MaxInstancesPerCall)
        {
            Graphics.RenderMeshInstanced(parameters, mesh, 0, matrices, Mathf.Min(MaxInstancesPerCall, count - start), start);
        }
    }

    private bool CreateRenderResources()
    {
        if (material != null) return true;
        if (aircraftMaterial != null) material = new Material(aircraftMaterial);
        else
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null)
            {
                Debug.LogError("LiveFlights: no Unlit shader found. Assign aircraftMaterial.");
                return false;
            }
            material = new Material(shader);
        }
        material.name = "Live Flights (runtime)";
        material.enableInstancing = true;
        material.color = color;
        mesh = FlightSimulator.BuildAircraftMesh();
        return true;
    }

    private void Caption(string text)
    {
        if (voice == null) voice = FindFirstObjectByType<VoiceAssistant>();
        if (voice != null) voice.ShowCaption(text, 4f);
    }
}
