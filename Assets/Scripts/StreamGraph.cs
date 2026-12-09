using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Builds the graph in front of you from the live stream (TASKS B46): it starts empty, and
/// every flight LiveFlights reports brings in its two airports and its route. Only what the
/// loaded graph already has can appear. J on the keyboard, or dashboard -> Controls.
/// Added by DataDashboard together with LiveFlights; switching off, or the stream stopping,
/// brings the whole graph back.
/// </summary>
public class StreamGraph : MonoBehaviour
{
    [Tooltip("Found in the scene if unset.")]
    public GraphLoader graph;
    [Tooltip("Found in the scene if unset.")]
    public LiveFlights live;
    [Tooltip("Keyboard key that switches the stream graph on and off.")]
    public string toggleKey = "j";
    [Tooltip("Most flights drawn into the graph per second, so that it grows visibly instead of at once.")]
    public float revealsPerSecond = 25f;

    private readonly Queue<(string from, string to)> pending = new Queue<(string, string)>();
    private InputAction toggleAction;
    private float budget;
    private int unknown;
    private bool warned;

    public bool Running { get; private set; }
    /// <summary>Flights of this run whose route the graph does not have.</summary>
    public int Unknown => unknown;

    private void Awake()
    {
        toggleAction = new InputAction("Toggle Stream Graph", InputActionType.Button, "<Keyboard>/" + toggleKey);
    }

    private void Start()
    {
        if (graph == null) graph = FindFirstObjectByType<GraphLoader>();
        if (live == null) live = FindFirstObjectByType<LiveFlights>();
    }

    private void OnEnable() => toggleAction.Enable();

    private void OnDisable()
    {
        toggleAction.Disable();
        Stop();
    }

    private void OnDestroy() => toggleAction.Dispose();

    public void Toggle()
    {
        if (!Running) Begin();
        else
        {
            Stop();
            live.Hide();
        }
    }

    private void Begin()
    {
        if (graph == null || live == null || !graph.IsLoaded) return;
        // A fresh start of the stream, so that the flights already under way are reported again.
        live.Hide();
        live.Show();
        if (!live.Shown) return;
        Running = true;
        pending.Clear();
        budget = 0f;
        unknown = 0;
        warned = false;
        live.FlightSeen += OnFlight;
        graph.SetStreamMask(true);
        Debug.Log("StreamGraph: started with an empty graph.");
    }

    /// <summary>The replay jumped to another moment: the graph empties and builds up again from there.</summary>
    public void Rebuild()
    {
        if (!Running || graph == null) return;
        pending.Clear();
        budget = 0f;
        unknown = 0;
        warned = false;
        graph.SetStreamMask(true);
    }

    private void Stop()
    {
        if (!Running) return;
        Running = false;
        if (live != null) live.FlightSeen -= OnFlight;
        if (graph != null) graph.SetStreamMask(false);
        pending.Clear();
        Debug.Log($"StreamGraph: stopped; {unknown} flights had a route the graph does not have.");
    }

    private void OnFlight(string from, string to)
    {
        if (from != null && to != null) pending.Enqueue((from, to));
        else if (!warned)
        {
            warned = true;
            Debug.LogWarning("StreamGraph: the feed sends no origin / destination. Update the feed Lambda " +
                             "(new feed zip, FeedCode) or use scripts/stream_replay.py --serve.");
        }
    }

    private void Update()
    {
        if (toggleAction.WasPressedThisFrame() && !GuidedTour.InputLocked) Toggle();
        if (!Running) return;
        if (!live.Shown)
        {
            Stop(); // L, the Live flights panel or the tour ended the stream
            return;
        }
        budget = Mathf.Min(budget + revealsPerSecond * Time.unscaledDeltaTime, Mathf.Max(1f, revealsPerSecond));
        while (budget >= 1f && pending.Count > 0)
        {
            (string from, string to) = pending.Dequeue();
            if (graph.StreamReveal(from, to)) budget -= 1f;
            else if (++unknown == 50 && graph.StreamEdgeCount == 0)
            {
                Debug.LogWarning("StreamGraph: none of the first 50 flights is on this graph. Load the *_ectrl files " +
                                 "for the recorded or cloud feed.");
                VoiceAssistant voice = FindFirstObjectByType<VoiceAssistant>();
                if (voice != null) voice.ShowCaption("Stream graph: these flights are not on this graph.", 4f);
            }
        }
    }
}
