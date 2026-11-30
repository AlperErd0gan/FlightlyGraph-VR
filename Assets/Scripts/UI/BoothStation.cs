using TMPro;
using UnityEngine;

/// <summary>
/// A hands-on expo booth: when the viewer walks up to its counter (head within `radius` of `standPoint` for
/// `dwellSeconds`), it calls the panel's own method (no voice command, no network), shows the booth's title on
/// the caption and plays the open sound. It fires once per visit: step away to use it again.
/// The counter's name lights up while the viewer stands there. Quiet while the start screen is up.
/// </summary>
public class BoothStation : MonoBehaviour
{
    public enum Target { Overview, Airports, Routes, Map, LiveFlights, Connections, Controls, Tour }

    [Tooltip("What opens when the viewer walks up.")]
    public Target target;
    [Tooltip("Shown on the caption when the booth opens.")]
    public string title;
    [Tooltip("Where the viewer stands to use the booth (local to the booth), in front of the counter.")]
    public Vector3 standPoint;
    [Tooltip("The booth opens when the head is this close (m, horizontally) to the stand point.")]
    public float radius = 1.6f;
    [Tooltip("Seconds the viewer stands there before it opens (walking past does nothing).")]
    public float dwellSeconds = 0.6f;
    [Tooltip("The counter's name; it lights up while the viewer is at the booth.")]
    public TMP_Text label;
    public Color labelNear = new Color(0.1f, 0.75f, 1f);

    /// <summary>All booths on or off (e.g. off during study tasks).</summary>
    public static bool Enabled = true;

    private static StartAmbience intro;
    private Transform head;
    private Color labelColor;
    private float timer;
    private bool fired;
    private float glow;

    private void Awake()
    {
        if (label != null) labelColor = label.color;
    }

    private void Update()
    {
        if (head == null)
        {
            Camera cam = Camera.main;
            if (cam == null) return;
            head = cam.transform;
        }
        if (intro == null) intro = FindAnyObjectByType<StartAmbience>();

        Vector3 p = transform.TransformPoint(standPoint), h = head.position;
        float up = h.y - p.y;
        bool near = Enabled && (intro == null || !intro.Wanted)
                    && new Vector2(h.x - p.x, h.z - p.z).magnitude < radius && up > -0.5f && up < 2.6f;
        if (near)
        {
            timer += Time.unscaledDeltaTime;
            if (!fired && timer >= dwellSeconds)
            {
                fired = true;
                Open();
            }
        }
        else
        {
            timer = 0f;
            fired = false;
        }

        glow = Mathf.MoveTowards(glow, near ? 1f : 0f, Time.unscaledDeltaTime * 3f);
        if (label != null) label.color = Color.Lerp(labelColor, labelNear, glow);
    }

    private void Open()
    {
        // Looked up here, not in Awake: some of these are added at runtime.
        GuidedTour tour = FindAnyObjectByType<GuidedTour>();
        if (tour != null && tour.IsRunning) return; // the tour keeps the panels to itself
        DataDashboard dashboard = FindAnyObjectByType<DataDashboard>();

        bool ok = false;
        switch (target)
        {
            case Target.Overview: ok = OpenTab(dashboard, DataDashboard.Tab.Overview); break;
            case Target.Airports: ok = OpenTab(dashboard, DataDashboard.Tab.Airports); break;
            case Target.Routes: ok = OpenTab(dashboard, DataDashboard.Tab.Routes); break;
            case Target.Connections: ok = OpenTab(dashboard, DataDashboard.Tab.Find); break;
            case Target.Controls: ok = OpenTab(dashboard, DataDashboard.Tab.Controls); break;
            case Target.Map:
                GeoMapView map = FindAnyObjectByType<GeoMapView>();
                if (map == null || !map.Ready) break;
                if (dashboard != null && dashboard.IsOpen) dashboard.Close();
                map.SetMap(true);
                ok = true;
                break;
            case Target.LiveFlights:
                FlightPanel flights = FindAnyObjectByType<FlightPanel>();
                if (flights == null || !flights.Available) break;
                if (dashboard != null && dashboard.IsOpen) dashboard.Close();
                flights.Open();
                ok = true;
                break;
            case Target.Tour:
                if (tour == null) break;
                if (dashboard != null && dashboard.IsOpen) dashboard.Close();
                tour.StartTour();
                ok = true;
                break;
        }

        VoiceAssistant caption = FindAnyObjectByType<VoiceAssistant>(); // only its on-screen caption
        if (caption != null) caption.ShowCaption(ok ? title : $"{title}: not available yet.", 3f);
        UISounds.Play(UISounds.Open, transform.TransformPoint(standPoint) + Vector3.up * 1.2f);
        Debug.Log($"BoothStation: {name} {target} -> {(ok ? "ok" : "not available")}");
    }

    private static bool OpenTab(DataDashboard dashboard, DataDashboard.Tab tab)
    {
        if (dashboard == null) return false;
        dashboard.OpenTab(tab);
        return true;
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(0.1f, 0.75f, 1f, 0.6f);
        Gizmos.DrawWireSphere(transform.TransformPoint(standPoint), radius);
    }
}
