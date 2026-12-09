using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

/// <summary>
/// Simulated live stream (TASKS B41): polls the latest positions from
/// scripts/stream_replay.py --serve (later the same answer from an API over the cloud
/// store) and draws one aircraft per flight on the map or the dome. Unlike
/// FlightSimulator nothing is known in advance: each aircraft moves from its previous
/// report to its latest one, so the picture is one report behind.
/// L on the keyboard switches it. Map view and dome only (reports are lat / lon).
/// Trigger, pinch or click on an aircraft selects it (GraphSelector.RayClicked): it turns yellow and larger, its two
/// airports light up and a card shows what the feed sends about it. Its flown path (take-off to now) is asked for
/// once, with ?track=<flight_id> on the same address, drawn solid and extended from the following reports; it is
/// kept in memory only. A faint straight line goes on to the destination.
/// Not at the same time as the Live flights panel.
/// While it is on, a small card low on the right says how the feed is doing (and what the stream graph has built);
/// pointing at an aircraft marks the one a trigger / click would select.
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
    [Tooltip("Found in the scene if unset.")]
    public GraphSelector selector;
    [Tooltip("Found in the scene if unset.")]
    public GraphInfoPanel infoPanel;
    [Tooltip("An aircraft counts as hit within this angle of the ray (degrees, seen from the hand / eye).")]
    public float pickAngle = 2.5f;
    [Tooltip("Colour of the selected aircraft.")]
    public Color selectedColor = new Color(1f, 0.9f, 0.2f);
    [Tooltip("Size of the selected aircraft relative to the others.")]
    public float selectedScale = 1.8f;
    [Tooltip("Width of the selected aircraft's track and of the straight lines to its airports (m).")]
    public float pathWidth = 0.004f;
    [Tooltip("Colour of the aircraft pointed at (the one a trigger / click would select).")]
    public Color hoverColor = Color.white;
    [Tooltip("Size of the aircraft pointed at relative to the others.")]
    public float hoverScale = 1.4f;
    [Tooltip("Place of the status card in front of the eyes (m): x right, y up, z forward.")]
    public Vector3 statusOffset = new Vector3(0.28f, -0.32f, 0.75f);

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
        // Only with a day that has no positions (time null): "building" (the feed prepares it, about 30 s), "failed", "unavailable".
        public string state;
    }

    // The answer to ?track=: the arrays run from take-off to now. An older feed ignores the query (no flight_id).
    [Serializable]
    private class Track
    {
        public string time;
        public string flight_id;
        public List<float> lat;
        public List<float> lon;
        public List<float> fl;
    }

    /// <summary>The selected aircraft's flown path: asked for, drawn, or not to be had.</summary>
    public enum PathState { Loading, Known, Unavailable }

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
    // The aircraft drawn in the last frame, for picking: id and world position.
    private string[] drawnIds = new string[0];
    private Vector3[] drawnPositions = new Vector3[0];
    private int drawnCount;
    private readonly Matrix4x4[] selectedMatrix = new Matrix4x4[1];
    private Material selectedMaterial;
    private string selectedId;
    private Vector3 selectedPosition;
    private bool selecting;
    private bool quitting;
    private readonly Matrix4x4[] hoverMatrix = new Matrix4x4[1];
    private Material hoverMaterial;
    private string hoverId;
    private readonly List<NearFarInteractor> interactors = new List<NearFarInteractor>();
    private float nextInteractorLookup;
    private bool feedError;
    private Canvas statusCanvas;
    private TextMeshProUGUI statusText;
    private float nextStatus;
    private StreamGraph streamGraph;
    private DataDashboard dashboard;
    private TimelinePanel timeline;
    private const int PathSteps = 24; // the line to the destination, so that it follows the dome
    private const float PathStep = 1f; // longer parts of the flown path (degrees) are split, for the same reason
    private const float AheadReach = 2f; // a path point this near and in front of the aircraft is not flown yet (degrees)
    private LineRenderer flownLine;   // solid: the flown path
    private LineRenderer aheadLine;   // faint: aircraft to destination
    private Material pathMaterial;
    private Vector3[] pathPoints = new Vector3[256];
    private int pathCount;
    private Vector2 pathEnd;      // last point added to the flown line: planar position
    private float pathEndLevel;   // and flight level
    private Track track;          // the selected aircraft's answer, once it is here
    // Its reports passed since it was selected that the answer does not have: feed time and (lat, lon, flight level).
    private readonly List<(string time, Vector3 point)> passed = new List<(string, Vector3)>();
    private int trackRequest;     // grows with every selection change: an older answer is ignored
    private bool oldFeedWarned;
    // Replay (day picker, Unity-owned clock): see the Replay region.
    private readonly ReplayClock clock = new ReplayClock();
    private List<string> days;        // built days from ?days; null: the feed has none (older feed), no picker
    private int daysRequest;          // grows with every Show: an older answer is ignored
    private int generation;           // grows with every jump: an answer to an older request is ignored
    private bool pollNow;             // a jump asked for the next request at once
    private bool emptyDay;            // the feed answered {"time":null,"positions":[]}: a day that is not built
    private bool preparing;           // "state":"building": the feed builds the day, asked for again every 3 s
    private float preparingSince;
    private string dayBeforePick;     // where to go back to when the chosen day cannot be played
    private const float PrepareAsk = 3f;      // seconds between two requests while a day is built
    private const float PrepareGiveUp = 180f; // seconds after which the wait ends with a message
    private string appliedDay;        // day and second of the request behind the last answer, for ?track=
    private int? appliedSecond;
    private readonly AircraftTrails trails = new AircraftTrails(); // Night look

    /// <summary>The state of the selected aircraft's flown path.</summary>
    public PathState Path { get; private set; }

    /// <summary>Raised once for every flight that appears in the feed: origin and destination (ICAO).</summary>
    public event Action<string, string> FlightSeen;

    public bool Shown { get; private set; }
    public int Count => aircraft.Count;

    private void Awake()
    {
        if (graph == null) graph = FindFirstObjectByType<GraphLoader>();
        if (selector == null) selector = FindFirstObjectByType<GraphSelector>();
        if (infoPanel == null) infoPanel = FindFirstObjectByType<GraphInfoPanel>();
        toggleAction = new InputAction("Toggle Live Stream", InputActionType.Button, "<Keyboard>/" + toggleKey);    }

    private void OnEnable()
    {
        toggleAction.Enable();
        if (selector == null) return;
        selector.RayClicked += TryPick;
        selector.NodeSelected += OnGraphNodeSelected;
        selector.EdgeSelected += OnGraphEdgeSelected;
        selector.PathSelected += OnGraphPathSelected;
        selector.SelectionCleared += DropAircraft;
    }

    private void OnDisable()
    {
        toggleAction.Disable();
        Hide();
        if (selector == null) return;
        selector.RayClicked -= TryPick;
        selector.NodeSelected -= OnGraphNodeSelected;
        selector.EdgeSelected -= OnGraphEdgeSelected;
        selector.PathSelected -= OnGraphPathSelected;
        selector.SelectionCleared -= DropAircraft;
    }

    // The graph is being torn down then: nothing to restore.
    private void OnApplicationQuit() => quitting = true;

    private void OnDestroy()
    {
        toggleAction.Dispose();
        trails.Destroy();
        if (selectedMaterial != null) Destroy(selectedMaterial);
        if (hoverMaterial != null) Destroy(hoverMaterial);
        if (statusCanvas != null) Destroy(statusCanvas.gameObject);
        if (flownLine != null) Destroy(flownLine.gameObject);
        if (aheadLine != null) Destroy(aheadLine.gameObject);
        if (pathMaterial != null) Destroy(pathMaterial);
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
        feedError = false;
        oldFeedWarned = false;
        lastTime = null;
        nextStatus = 0f;
        clock.Reset(); // a fresh start plays the feed's own clock again
        days = null;
        emptyDay = false;
        preparing = false;
        dayBeforePick = null;
        pollNow = false;
        appliedDay = null;
        appliedSecond = null;
        graph.SetEdgeDimming(routeDimming);
        ReadSource();
        polling = StartCoroutine(Poll());
        StartCoroutine(LoadDays(++daysRequest));
        Caption(geoMap.IsMap ? "Live stream on" : "Live stream on: open the map view to see it");
    }

    public void Hide()
    {
        if (!Shown) return;
        Shown = false;
        if (polling != null) StopCoroutine(polling);
        polling = null;
        ClearAircraft();
        aircraft.Clear();
        drawnCount = 0;
        hoverId = null;
        if (statusCanvas != null) statusCanvas.gameObject.SetActive(false);
        generation++;
        // The Live flights panel dims the routes itself.
        if (graph != null && (panel == null || !panel.IsOpen)) graph.SetEdgeDimming(1f);
    }

    // The cloud address and token from the file, else the local feed.
    private void ReadSource()
    {
        url = feedUrl;
        token = null;
        wait = pollSeconds;
        string path = System.IO.Path.Combine(Application.persistentDataPath, cloudFeedFile);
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
        Debug.Log($"LiveFlights: feed {Source} (cloud file: {path})");
    }

    // Logs name the kind of feed only, never its address.
    private string Source => token != null ? "cloud" : "local";

    // Error texts can quote the address, the host name or the token: taken out before they are logged.
    private string Redact(string text)
    {
        text = Regex.Replace(text, @"https?://\S+", "<address>", RegexOptions.IgnoreCase);
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri uri) && uri.Host.Length > 0)
        {
            text = Regex.Replace(text, Regex.Escape(uri.Host) + @"(:\d+)?", "<host>", RegexOptions.IgnoreCase);
        }
        if (!string.IsNullOrEmpty(url)) text = text.Replace(url, "<address>");
        if (!string.IsNullOrEmpty(token)) text = text.Replace(token, "<token>");
        return text;
    }

    private IEnumerator Poll()
    {
        bool warned = false;
        while (Shown)
        {
            // Paused on the Unity clock: nothing new to ask for (a jump asks once, with pollNow).
            if (clock.UnityClock && clock.Paused && lastTime != null && !pollNow)
            {
                yield return null;
                continue;
            }
            pollNow = false;
            int mine = generation;
            string day = clock.Day;
            int? second = clock.UnityClock ? clock.Second : (int?)null;
            Task<Feed> request = Fetch(url, token, day, second);
            while (!request.IsCompleted) yield return null;
            Exception ignored = request.Exception; // read also when the answer is dropped
            if (mine != generation || !Shown) continue; // a jump (or Hide) happened meanwhile: this answer is of the old moment
            feedError = request.IsFaulted || request.IsCanceled;
            if (feedError)
            {
                if (!warned)
                {
                    warned = true;
                    Exception error = request.Exception?.GetBaseException();
                    Debug.LogWarning($"LiveFlights: no {Source} feed ({Reason(error)}). " +
                                     (token != null ? "Check aws/deploy.sh up and the token." : "Start scripts/stream_replay.py --serve."));
                    Caption(token != null ? "Live stream: no cloud feed. Check the connection and the feed."
                                          : "Live stream: no feed. Start the replay script.");
                }
            }
            else
            {
                warned = false;
                appliedDay = day;
                appliedSecond = second;
                Apply(request.Result);
            }
            float until = Time.unscaledTime + (preparing ? PrepareAsk : wait); // a day being built is asked for less often
            while (Shown && !pollNow && Time.unscaledTime < until) yield return null; // a jump cuts the wait short
        }
    }

    // Request and parsing off the main thread, so the headset keeps its frame rate.
    // day / second: the replay day and second of the day (null: the feed's own).
    private static Task<Feed> Fetch(string url, string token, string day, int? second)
    {
        string address = ReplayClock.Address(url, day, second);
        return Task.Run(async () => Parse<Feed>(await Get(address, token).ConfigureAwait(false)));
    }

    // The same address and token, with ?track=<flight_id> added, and the day and second of the positions it belongs to.
    private static Task<Track> FetchTrack(string url, string token, string id, string day, int? second)
    {
        string address = ReplayClock.Address(url, day, second, id);
        return Task.Run(async () => Parse<Track>(await Get(address, token).ConfigureAwait(false)));
    }

    private class DaysReply
    {
        public List<string> days;
    }

    // Asked once per start: the built days. An older feed answers with positions (no "days"), a failure with an error:
    // either way the picker stays hidden and the stream plays as before.
    private IEnumerator LoadDays(int request)
    {
        string address = ReplayClock.Address(url, days: true);
        string key = token;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            Task<DaysReply> task = Task.Run(async () => Parse<DaysReply>(await Get(address, key).ConfigureAwait(false)));
            while (!task.IsCompleted) yield return null;
            Exception error = task.Exception?.GetBaseException(); // read also when ignored
            if (request != daysRequest || !Shown) yield break;
            if (!task.IsFaulted && !task.IsCanceled)
            {
                List<string> list = ReplayClock.CleanDays(task.Result?.days);
                if (list.Count > 0)
                {
                    days = list;
                    Debug.Log($"LiveFlights: the {Source} feed has {list.Count} replay days.");
                }
                else Debug.Log($"LiveFlights: the {Source} feed has no day list (an older version): the replay picker is hidden.");
                yield break;
            }
            if (attempt == 0) Debug.LogWarning($"LiveFlights: no day list from the {Source} feed ({Reason(error)}).");
            yield return new WaitForSecondsRealtime(3f);
        }
    }

    private static async Task<string> Get(string address, string token)
    {
        using (var request = new HttpRequestMessage(HttpMethod.Get, address))
        {
            if (token != null) request.Headers.Add("x-feed-token", token);
            using (HttpResponseMessage response = await Http.SendAsync(request).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }
    }

    private static T Parse<T>(string json)
    {
        return JsonConvert.DeserializeObject<T>(json, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
    }

    // Why a request failed, fit for the log.
    private string Reason(Exception error)
    {
        return error == null ? "timed out"
            : error is JsonException ? "the answer is not the expected JSON" // its message can quote the data
            : Redact(error.Message);
    }

    // Asked once per selection. The answer is dropped if the selection changed meanwhile.
    private IEnumerator LoadTrack(string id, int request)
    {
        Task<Track> task = FetchTrack(url, token, id, appliedDay, appliedSecond);
        while (!task.IsCompleted) yield return null;
        Exception error = task.Exception?.GetBaseException(); // read also when ignored
        if (request != trackRequest || !Shown) yield break;

        Path = PathState.Unavailable;
        if (task.IsFaulted || task.IsCanceled)
        {
            string reason = Reason(error).Replace(Uri.EscapeDataString(id), "<flight>").Replace(id, "<flight>");
            Debug.LogWarning($"LiveFlights: no flown path from the {Source} feed ({reason}).");
            yield break;
        }
        Track answer = task.Result;
        if (answer == null || answer.flight_id == null)
        {
            if (!oldFeedWarned) Debug.LogWarning($"LiveFlights: the {Source} feed sends no flown path (an older version). Update it.");
            oldFeedWarned = true;
            yield break;
        }
        // Empty arrays: not in the air. Unequal ones are no path either.
        if (answer.flight_id != id || answer.lat == null || answer.lon == null || answer.fl == null || answer.lat.Count == 0 ||
            answer.lon.Count != answer.lat.Count || answer.fl.Count != answer.lat.Count) yield break;
        track = answer;
        passed.RemoveAll(report => !IsEarlier(track.time, report.time)); // already in the answer
        Path = PathState.Known;
    }

    // Feed times are ISO strings; compared as text if one cannot be read as a date.
    private static bool IsEarlier(string time, string than)
    {
        if (time == null || than == null) return false;
        const DateTimeStyles utc = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
        return DateTime.TryParse(time, CultureInfo.InvariantCulture, utc, out DateTime a) &&
               DateTime.TryParse(than, CultureInfo.InvariantCulture, utc, out DateTime b)
            ? a < b
            : string.CompareOrdinal(time, than) < 0;
    }

    private void Apply(Feed feed)
    {
        if (feed == null || feed.positions == null) return;
        if (feed.time == null)
        {
            // No positions: {"time":null,"positions":[]}, with a "state" when the feed knows why. A caption, not an error.
            if (feed.positions.Count != 0) return;
            string day = clock.Day ?? "this day";
            if (feed.state == "building")
            {
                // The feed builds the day (about 30 s): the old picture stays cleared, the request is repeated every 3 s.
                if (!preparing)
                {
                    preparing = true;
                    preparingSince = Time.unscaledTime;
                    ClearAircraft();
                    aircraft.Clear();
                    lastTime = null;
                    Caption("Preparing " + day + ", about 30 s");
                }
                else if (Time.unscaledTime - preparingSince > PrepareGiveUp)
                {
                    GiveUpDay("Preparing " + day + " is taking too long. Try again later.");
                }
                return;
            }
            if (feed.state == "failed") { GiveUpDay("Could not prepare " + day + ". Try another day."); return; }
            if (feed.state == "unavailable") { GiveUpDay("There is no data for " + day + "."); return; }
            if (!emptyDay)
            {
                emptyDay = true;
                preparing = false;
                ClearAircraft();
                aircraft.Clear();
                lastTime = null;
                Caption("Replay: no data for this day");
            }
            return;
        }
        emptyDay = false;
        preparing = false;
        if (feed.time == lastTime) return;
        // The replay started its day again (or jumped back): the selected aircraft's path no longer fits.
        if (IsEarlier(feed.time, lastTime)) ClearAircraft();
        string previousTime = lastTime;
        float now = Time.unscaledTime;
        if (lastTime != null) interval = Mathf.Clamp(now - lastReportAt, 0.1f, staleSeconds);
        lastTime = feed.time;
        lastReportAt = now;

        var seen = new HashSet<string>();
        foreach (Report report in feed.positions)
        {
            if (string.IsNullOrEmpty(report.flight_id)) continue;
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
                // The aircraft is drawn after its previous report by now: part of the flown path.
                if (report.flight_id == selectedId && Path != PathState.Unavailable && (track == null || IsEarlier(track.time, previousTime)))
                {
                    passed.Add((previousTime, new Vector3(a.previous.lat, a.previous.lon, a.previous.fl)));
                }
            }
            Place(a);
        }

        // The feed lists every flight under way: the others have landed.
        var gone = new List<string>();
        foreach (string id in aircraft.Keys) if (!seen.Contains(id)) gone.Add(id);
        foreach (string id in gone) aircraft.Remove(id);
        if (selectedId != null && !aircraft.ContainsKey(selectedId)) ClearAircraft();

        if (!connected)
        {
            connected = true;
            Debug.Log($"LiveFlights: receiving {aircraft.Count} flights from the {Source} feed");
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

    private void OnMapModeChanged(bool onMap)
    {
        if (!onMap) ClearAircraft();
        Reproject();
    }

    private void Reproject()
    {
        foreach (Aircraft a in aircraft.Values) Place(a);
    }

    private void Update()
    {
        if (toggleAction.WasPressedThisFrame() && !GuidedTour.InputLocked) Toggle();
        drawnCount = 0; // only what is drawn in this frame can be picked
        HidePath(); // Draw shows it again
        if (!Shown) return;
        // Here too: GraphSelector listens to Esc only with its mouse picking on (off with the XR rig).
        if (selectedId != null && !GuidedTour.InputLocked && Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
        {
            ClearAircraft();
        }
        if (GuidedTour.InputLocked || (panel != null && panel.IsOpen))
        {
            Hide();
            return;
        }
        if (clock.Advance(Time.unscaledDeltaTime)) Jumped(); // 24:00: the same day again from 00:00
        UpdateStatus();
        bool pausedClock = clock.UnityClock && clock.Paused; // no reports come then: the aircraft stay where they are
        if (lastTime != null && !pausedClock && Time.unscaledTime - lastReportAt > staleSeconds)
        {
            ClearAircraft();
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
        if (drawnIds.Length < aircraft.Count)
        {
            drawnIds = new string[aircraft.Count + 512];
            drawnPositions = new Vector3[drawnIds.Length];
        }
        bool selectedDrawn = false;
        bool hoverDrawn = false;
        Transform root = graph.transform;
        Vector3 up = root.TransformDirection(geoMap.Projection.normal);
        Vector3 scale = Vector3.one * (aircraftSize * geoMap.ViewScale);
        float u = Mathf.Clamp01((Time.unscaledTime - lastReportAt) / interval);
        int count = 0;
        bool tails = NightLook.On;
        trails.Clear();
        foreach (KeyValuePair<string, Aircraft> pair in aircraft)
        {
            Aircraft a = pair.Value;
            if (!a.shown) continue;
            Vector3 position = root.TransformPoint(Vector3.Lerp(a.from, a.to, u));
            Quaternion rotation = Quaternion.LookRotation(root.TransformDirection(a.forward), up);
            drawnIds[drawnCount] = pair.Key;
            drawnPositions[drawnCount++] = position;
            if (tails)
            {
                Vector3 forward = rotation * Vector3.forward;
                // Low flights warm, high flights cool.
                Color tail = Color.Lerp(new Color(1f, 0.55f, 0.2f), new Color(0.35f, 0.95f, 1f), a.latest.fl / 350f);
                trails.Add(position - forward * (scale.x * 0.35f), forward, scale.x * 2.5f, scale.x * 0.22f, tail);
            }
            if (pair.Key == selectedId)
            {
                selectedDrawn = true;
                selectedPosition = position;
                selectedMatrix[0] = Matrix4x4.TRS(position, rotation, scale * selectedScale);
            }
            else if (pair.Key == hoverId)
            {
                hoverDrawn = true;
                hoverMatrix[0] = Matrix4x4.TRS(position, rotation, scale * hoverScale);
            }
            else matrices[count++] = Matrix4x4.TRS(position, rotation, scale);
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
        if (hoverDrawn)
        {
            parameters.material = hoverMaterial;
            Graphics.RenderMeshInstanced(parameters, mesh, 0, hoverMatrix, 1);
        }
        if (tails) trails.Draw(gameObject.layer);
        hoverId = Hovered(); // marked from the next frame on
        if (selectedDrawn)
        {
            parameters.material = selectedMaterial;
            Graphics.RenderMeshInstanced(parameters, mesh, 0, selectedMatrix, 1);
            DrawPath(aircraft[selectedId], u);
        }
        else if (selectedId != null) ClearAircraft(); // beyond the map's rim
    }

    // ------------------------------------------------------------------ selected aircraft

    // The flown path, ending at the drawn aircraft, and a faint straight line on to the destination. Worked out from
    // latitude / longitude every frame, so it follows the map when it moves or bends into the dome. An airport the
    // graph does not know gets no line; the lines stop at the map's rim.
    private void DrawPath(Aircraft a, float u)
    {
        if (flownLine == null && !CreatePath()) return;
        GeoMapProjection projection = geoMap.Projection;
        Vector2 plane = Vector2.Lerp(projection.Project(a.previous.lat, a.previous.lon), projection.Project(a.latest.lat, a.latest.lon), u);
        float level = Mathf.Lerp(a.previous.fl, a.latest.fl, u);

        if (Path == PathState.Known)
        {
            pathCount = 0;
            // The aircraft is drawn one report behind, so the answer's last points can lie in front of it: left out
            // until it has passed them.
            float heading = a.latest.hdg * Mathf.Deg2Rad;
            float cosLat = Mathf.Max(0.1f, Mathf.Cos(a.latest.lat * Mathf.Deg2Rad));
            Vector2 forward = projection.Project(a.latest.lat + Mathf.Cos(heading) * 0.2f, a.latest.lon + Mathf.Sin(heading) * 0.2f / cosLat) -
                              projection.Project(a.latest.lat, a.latest.lon);
            int end = track.lat.Count;
            // Once a newer report is passed, the whole answer lies behind (also in a turn or a holding pattern).
            while (passed.Count == 0 && end > 0)
            {
                Vector2 offset = projection.Project(track.lat[end - 1], track.lon[end - 1]) - plane;
                if (offset.magnitude > AheadReach || Vector2.Dot(offset, forward) < 0f) break;
                end--;
            }
            for (int i = 0; i < end; i++) Extend(projection.Project(track.lat[i], track.lon[i]), track.fl[i]);
            foreach ((string _, Vector3 point) in passed) Extend(projection.Project(point.x, point.y), point.z); // newer than the answer
            if (pathCount > 0)
            {
                Extend(plane, level);
                pathPoints[pathCount - 1] = selectedPosition; // exactly at the drawn aircraft
            }
            ShowLine(flownLine, pathCount);
        }

        graph.Nodes.TryGetValue(a.latest.destination ?? "", out GraphNode to);
        if (to == null) return;
        pathCount = 0;
        Vector2 target = projection.Project(to.lat, to.lon);
        for (int i = 0; i <= PathSteps; i++)
        {
            float s = (float)i / PathSteps;
            AddPoint(Vector2.Lerp(plane, target, s), Mathf.Lerp(level, 0f, s));
        }
        ShowLine(aheadLine, pathCount);
    }

    // Adds a part of the flown path, split where it is long.
    private void Extend(Vector2 planar, float flightLevel)
    {
        int parts = pathCount == 0 ? 1 : Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(pathEnd, planar) / PathStep));
        for (int i = 1; i <= parts; i++)
        {
            float s = (float)i / parts;
            AddPoint(parts == 1 ? planar : Vector2.Lerp(pathEnd, planar, s), parts == 1 ? flightLevel : Mathf.Lerp(pathEndLevel, flightLevel, s));
        }
        pathEnd = planar;
        pathEndLevel = flightLevel;
    }

    // Points beyond the rim are skipped.
    private void AddPoint(Vector2 planar, float flightLevel)
    {
        if (planar.magnitude > geoMap.MapRadiusDegrees) return;
        if (pathCount == pathPoints.Length) Array.Resize(ref pathPoints, pathCount * 2);
        pathPoints[pathCount++] = graph.transform.TransformPoint(OnMap(planar, flightLevel));
    }

    private void ShowLine(LineRenderer line, int count)
    {
        line.positionCount = count;
        line.SetPositions(pathPoints); // takes the first positionCount points
        line.widthMultiplier = pathWidth * geoMap.ViewScale;
        line.enabled = count > 1;
    }

    private void HidePath()
    {
        if (flownLine != null) flownLine.enabled = false;
        if (aheadLine != null) aheadLine.enabled = false;
    }

    // Forgets the flown path and any answer still on its way.
    private void ResetTrack()
    {
        trackRequest++;
        track = null;
        passed.Clear();
        Path = PathState.Loading;
    }

    private bool CreatePath()
    {
        Shader shader = Shader.Find("Sprites/Default"); // as FlightSimulator's path lines
        if (shader == null) return false;
        pathMaterial = new Material(shader) { name = "Live Flights path (runtime)" };
        flownLine = CreateLine("Selected Live Flight Track", 0.85f);
        aheadLine = CreateLine("Selected Live Flight Ahead", 0.35f);
        return true;
    }

    private LineRenderer CreateLine(string name, float alpha)
    {
        LineRenderer line = new GameObject(name).AddComponent<LineRenderer>();
        line.useWorldSpace = true;
        line.shadowCastingMode = ShadowCastingMode.Off;
        line.receiveShadows = false;
        line.numCapVertices = 2;
        line.sharedMaterial = pathMaterial;
        line.startColor = line.endColor = new Color(selectedColor.r, selectedColor.g, selectedColor.b, alpha);
        line.enabled = false;
        return line;
    }

    // GraphSelector.RayClicked: the drawn aircraft closest to the ray, within pickAngle or its own visible size
    // (as FlightSimulator.TryPick).
    private bool TryPick(Ray ray)
    {
        string hit = Closest(ray, out Vector3 position);
        if (hit == null) return false;
        selectedPosition = position;
        Select(hit);
        return true;
    }

    private string Closest(Ray ray, out Vector3 position)
    {
        position = default;
        if (!Shown || drawnCount == 0 || GuidedTour.InputLocked) return null;
        string hit = null;
        float best = 1f; // angle / reach of the best hit so far; < 1 is a hit
        float half = aircraftSize * geoMap.ViewScale * 0.5f;
        for (int i = 0; i < drawnCount; i++)
        {
            Vector3 to = drawnPositions[i] - ray.origin;
            if (to.sqrMagnitude < 0.01f) continue;
            float reach = Mathf.Max(pickAngle, Mathf.Atan2(half, to.magnitude) * Mathf.Rad2Deg);
            float score = Vector3.Angle(ray.direction, to) / reach;
            if (score < best)
            {
                best = score;
                hit = drawnIds[i];
                position = drawnPositions[i];
            }
        }
        return hit;
    }

    // The aircraft a click / trigger would take now, from the same rays: the mouse where it selects
    // (GraphSelector.mouseInput), else the hands / controllers. Airports and panels in front win, as for a click.
    private string Hovered()
    {
        if (selector == null) return null;
        if (selector.mouseInput)
        {
            Mouse mouse = Mouse.current;
            Camera cam = Camera.main;
            if (mouse == null || cam == null) return null;
            Vector2 screen = mouse.position.ReadValue();
            if (UIKit.PointerOverUI(screen)) return null;
            Ray ray = cam.ScreenPointToRay(screen);
            if (Physics.Raycast(ray, out RaycastHit hit, selector.maxRayDistance) && hit.collider.GetComponent<GraphNode>() != null) return null;
            return Closest(ray, out _);
        }
        if (Time.unscaledTime >= nextInteractorLookup)
        {
            nextInteractorLookup = Time.unscaledTime + 1f;
            interactors.Clear();
            interactors.AddRange(FindObjectsByType<NearFarInteractor>(FindObjectsSortMode.None));
        }
        foreach (NearFarInteractor interactor in interactors)
        {
            if (interactor == null || !interactor.isActiveAndEnabled || interactor.curveOrigin == null) continue;
            if (interactor.hasHover || interactor.hasSelection || interactor.TryGetCurrentUIRaycastResult(out _)) continue;
            string id = Closest(new Ray(interactor.curveOrigin.position, interactor.curveOrigin.forward), out _);
            if (id != null) return id;
        }
        return null;
    }

    private void Select(string id)
    {
        if (id == selectedId || !aircraft.TryGetValue(id, out Aircraft a)) return; // once per selection
        // Clear the graph's own selection first (its card, highlight); not an end of ours.
        selecting = true;
        selector.ClearSelection();
        selecting = false;
        HidePath();
        ResetTrack();
        selectedId = id;
        StartCoroutine(LoadTrack(id, trackRequest));
        graph.Nodes.TryGetValue(a.latest.origin ?? "", out GraphNode from);
        graph.Nodes.TryGetValue(a.latest.destination ?? "", out GraphNode to);
        graph.SetStreamPeek(from, to);
        // Not SelectNode: nothing counts as selected for others (the voice assistants see "nothing").
        if (from != null || to != null) selector.HighlightAirports(from != null ? from : to, to != null ? to : from);
        if (infoPanel != null) infoPanel.ShowLiveFlight(this, id);
        Camera cam = Camera.main;
        if (cam != null) UISounds.Play(UISounds.Click, cam.transform.position + cam.transform.forward * 0.5f);
        Debug.Log("LiveFlights: aircraft selected."); // nothing about the flight: licensed data
    }

    // Ends our selection: card, highlight and the airports shown for it.
    private void ClearAircraft()
    {
        if (selectedId == null) return;
        if (selector != null && !quitting) selector.ClearSelection(); // also hides the card; calls DropAircraft
        DropAircraft();
    }

    // The selection ended elsewhere (GraphSelector): forget it, without touching GraphSelector.
    private void DropAircraft()
    {
        if (selecting || selectedId == null) return;
        selectedId = null;
        HidePath();
        ResetTrack();
        if (graph != null && !quitting) graph.SetStreamPeek(null, null);
    }

    // Another selection (airport, route, connection) ends the aircraft's.
    private void OnGraphNodeSelected(GraphNode node) => DropAircraft();
    private void OnGraphEdgeSelected(GraphEdge edge) => DropAircraft();
    private void OnGraphPathSelected(IReadOnlyList<GraphNode> nodes, IReadOnlyList<GraphEdge> edges) => DropAircraft();

    /// <summary>The latest report of an aircraft in the feed; false if it is no longer reported.</summary>
    public bool TryGetReport(string id, out string origin, out string destination, out float flightLevel, out float heading)
    {
        bool found = aircraft.TryGetValue(id, out Aircraft a);
        origin = found ? a.latest.origin : null;
        destination = found ? a.latest.destination : null;
        flightLevel = found ? a.latest.fl : 0f;
        heading = found ? a.latest.hdg : 0f;
        return found;
    }

    /// <summary>Where the selected aircraft was last drawn (world space); false for any other.</summary>
    public bool TryGetPosition(string id, out Vector3 position)
    {
        position = selectedPosition;
        return id != null && id == selectedId;
    }

    // ------------------------------------------------------------------ status card

    // How the feed is doing, low on the right of the view. Display only; away while the dashboard or the timeline is open.
    private void UpdateStatus()
    {
        Camera cam = Camera.main;
        if (cam == null) return;
        if (statusCanvas == null) BuildStatus();
        if (dashboard == null || timeline == null || streamGraph == null)
        {
            if (Time.unscaledTime >= nextStatus)
            {
                dashboard = FindFirstObjectByType<DataDashboard>();
                timeline = FindFirstObjectByType<TimelinePanel>();
                streamGraph = FindFirstObjectByType<StreamGraph>();
            }
        }
        bool show = (dashboard == null || !dashboard.IsOpen) && (timeline == null || !timeline.IsOpen);
        Transform card = statusCanvas.transform;
        bool appeared = show && !statusCanvas.gameObject.activeSelf;
        statusCanvas.gameObject.SetActive(show);
        if (!show) return;

        Transform head = cam.transform;
        Vector3 target = head.position + Quaternion.LookRotation(UIKit.FlatForward(head), Vector3.up) * statusOffset;
        bool jump = appeared || Vector3.Distance(card.position, target) > 0.5f;
        card.position = jump ? target : Vector3.Lerp(card.position, target, 1f - Mathf.Exp(-4f * Time.deltaTime));
        card.rotation = Quaternion.LookRotation(card.position - head.position, Vector3.up);

        if (Time.unscaledTime < nextStatus && !appeared) return;
        nextStatus = Time.unscaledTime + 0.5f;
        string state = feedError ? "<color=#FF8A80>no feed</color>"
            : preparing ? "preparing the day (about 30 s)"
            : emptyDay ? "no data for this day"
            : lastTime == null ? "waiting for data"
            : "connected  ·  " + aircraft.Count + " aircraft";
        string text = "<b>Live stream</b> (" + Source + "): " + state;
        if (lastTime != null) text += "\nReplay " + DataTime(lastTime) + ClockNote();
        else if ((emptyDay || preparing) && clock.Day != null) text += "\nReplay " + clock.Day;
        if (streamGraph != null && streamGraph.Running)
        {
            text += "\nStream graph: " + graph.StreamNodeCount + " airports  ·  " + graph.StreamEdgeCount + " routes";
            if (streamGraph.Unknown > 0) text += "\n" + streamGraph.Unknown + " flights have no route on this graph";
        }
        statusText.text = text;
        // The card is as tall as its lines (as the captions).
        float height = statusText.GetPreferredValues(text, StatusWidth - 32f, 0f).y;
        UIKit.Place(statusText.rectTransform, 16f, 12f, StatusWidth - 32f, height);
        ((RectTransform)card).sizeDelta = new Vector2(StatusWidth, height + 24f);
    }

    // The feed's own time stamp as date and HH:MM UTC; else as sent.
    private static string DataTime(string time) => ReplayClock.Label(time);

    // Which clock runs, once the feed can replay days (an older feed has nothing to choose from).
    private string ClockNote()
    {
        if (!ReplaySupported) return "";
        return !clock.UnityClock ? "  ·  server clock" : clock.Paused ? "  ·  paused" : "  ·  " + clock.Speed + "x";
    }

    // ------------------------------------------------------------------ replay (day picker, Unity-owned clock)

    /// <summary>The days the feed can play, sorted; null when it cannot say (an older feed): no picker then.</summary>
    public IReadOnlyList<string> Days => days;
    public bool ReplaySupported => days != null && days.Count > 0;
    /// <summary>The feed has no data for the chosen day.</summary>
    public bool EmptyDay => emptyDay;
    /// <summary>True: Unity's clock sends the second; false (the default): the feed's own clock runs.</summary>
    public bool UnityClock => clock.UnityClock;
    public bool Paused => clock.UnityClock && clock.Paused;
    public int SpeedIndex => clock.SpeedIndex;
    /// <summary>The day on the screen: the one asked for, else the feed's own (from its last answer); null before data.</summary>
    public string CurrentDay => clock.Day ?? ReplayClock.DayOf(lastTime);
    /// <summary>The second of the day: the clock's, or the last answer's with the feed's clock.</summary>
    public float ReplaySeconds => clock.UnityClock ? (float)clock.Seconds : ReplayClock.SecondOf(lastTime) ?? 0f;
    /// <summary>"2021-02-12  14:03 UTC" for what is shown.</summary>
    public string ReplayLabel =>
        clock.UnityClock ? ReplayClock.Label(CurrentDay, clock.Second)
        : lastTime != null ? ReplayClock.Label(lastTime)
        : emptyDay && clock.Day != null ? clock.Day + "  no data"
        : "waiting for data";

    /// <summary>The feed has this day built: it plays at once. Any other day of a month with data is built on request.</summary>
    public bool IsBuilt(string day) => days != null && days.BinarySearch(day, StringComparer.Ordinal) >= 0;

    /// <summary>True while the feed builds the chosen day (about 30 s).</summary>
    public bool Preparing => preparing;

    /// <summary>Plays another day (the second of the day stays with the Unity clock; with the feed's clock it decides).</summary>
    public void SetDay(string day)
    {
        if (!Shown || !ReplayClock.IsRealDay(day) || day == clock.Day) return;
        dayBeforePick = CurrentDay; // where to go back to if the day cannot be played
        clock.Day = day;
        Jumped();
    }

    // The chosen day cannot be played (the build failed, the month has no data, or it took too long): a message, and back to
    // the day before.
    private void GiveUpDay(string message)
    {
        Caption(message);
        preparing = false;
        if (dayBeforePick != null && dayBeforePick != clock.Day)
        {
            clock.Day = dayBeforePick;
            dayBeforePick = null;
            Jumped();
        }
        else
        {
            emptyDay = true; // nothing to go back to: the page says there is no data
        }
    }

    /// <summary>
    /// The previous (-1) or next (+1) calendar day, passing over months the feed has no data for. A day that is not built
    /// yet is prepared on request.
    /// </summary>
    public void StepDay(int direction)
    {
        string current = CurrentDay;
        if (!Shown || !ReplaySupported || current == null) return;
        string candidate = current;
        for (int i = 0; i < 800; i++)
        {
            candidate = ReplayClock.AddDays(candidate, direction > 0 ? 1 : -1);
            if (candidate == null) break;
            if (HasData(candidate))
            {
                SetDay(candidate);
                return;
            }
        }
        Caption(direction > 0 ? "Replay: no later day" : "Replay: no earlier day");
    }

    /// <summary>The month of this day has a built day: the feed can build any day of it.</summary>
    public bool HasData(string day)
    {
        if (days == null || !ReplayClock.IsDay(day)) return false;
        string month = day.Substring(0, 7);
        foreach (string built in days) if (built.StartsWith(month, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>
    /// Unity's clock (true) or the feed's own (false). Switching on continues from the moment on the screen, so nothing
    /// jumps; switching off goes to wherever the feed's clock is.
    /// </summary>
    public void SetUnityClock(bool on)
    {
        if (!Shown || clock.UnityClock == on) return;
        if (on)
        {
            if (clock.Day == null) clock.Day = ReplayClock.DayOf(lastTime);
            clock.Seconds = ReplayClock.SecondOf(lastTime) ?? 0;
            clock.Paused = false;
            clock.UnityClock = true;
            lastReportAt = Time.unscaledTime;
        }
        else
        {
            clock.UnityClock = false;
            clock.Paused = false;
            Jumped();
        }
    }

    public void SetPaused(bool paused)
    {
        if (!Shown) return;
        if (!clock.UnityClock)
        {
            if (!paused) return;
            SetUnityClock(true);
        }
        clock.Paused = paused;
        if (!paused)
        {
            lastReportAt = Time.unscaledTime;
            pollNow = true;
        }
    }

    /// <summary>Replay seconds per real second: index into ReplayClock.Speeds.</summary>
    public void SetSpeed(int index)
    {
        if (!Shown) return;
        SetUnityClock(true);
        clock.SpeedIndex = Mathf.Clamp(index, 0, ReplayClock.Speeds.Length - 1);
    }

    /// <summary>Moves the replay by delta seconds (not before 00:00; past 24:00 the day starts again).</summary>
    public void Jump(float deltaSeconds)
    {
        if (!Shown) return;
        SetUnityClock(true);
        clock.Move(deltaSeconds);
        Jumped();
    }

    /// <summary>Goes to a second of the day (0 to 86399).</summary>
    public void Seek(float seconds)
    {
        if (!Shown) return;
        SetUnityClock(true);
        clock.Seconds = Mathf.Clamp(seconds, 0f, ReplayClock.DaySeconds - 1f);
        Jumped();
    }

    public void RestartDay() => Seek(0f);

    // The moment changed by more than the clock running: nothing of the old one stays. The aircraft go (the new ones appear
    // where they are, no gliding from unrelated positions), so do the selection and its path, and the stream graph builds
    // up again. Answers to requests sent before this are ignored (generation); the next request goes out at once.
    private void Jumped()
    {
        generation++;
        pollNow = true;
        ClearAircraft();
        aircraft.Clear();
        drawnCount = 0;
        hoverId = null;
        lastTime = null;
        connected = false;
        emptyDay = false;
        preparing = false;
        lastReportAt = Time.unscaledTime;
        StreamGraph stream = streamGraph != null ? streamGraph : FindFirstObjectByType<StreamGraph>();
        if (stream != null) stream.Rebuild();
    }

    private const float StatusWidth = 430f;

    private void BuildStatus()
    {
        statusCanvas = UIKit.WorldCanvas("Live Stream Status", new Vector2(StatusWidth, 124f));
        foreach (BaseRaycaster raycaster in statusCanvas.GetComponents<BaseRaycaster>()) raycaster.enabled = false;
        Image back = UIKit.Box(statusCanvas.transform, "Card", UIKit.PanelColor, 18f);
        UIKit.Stretch(back.rectTransform);
        statusText = UIKit.Text(statusCanvas.transform, "", 17f, UIKit.TextColor, 16f, 12f, StatusWidth - 32f, 100f);
        statusCanvas.gameObject.SetActive(false);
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
        selectedMaterial = new Material(material) { name = "Live Flights selected (runtime)", color = selectedColor };
        hoverMaterial = new Material(material) { name = "Live Flights hover (runtime)", color = hoverColor };
        mesh = FlightSimulator.BuildAircraftMesh();
        return true;
    }

    private void Caption(string text)
    {
        if (voice == null) voice = FindFirstObjectByType<VoiceAssistant>();
        if (voice != null) voice.ShowCaption(text, 4f);
    }
}
