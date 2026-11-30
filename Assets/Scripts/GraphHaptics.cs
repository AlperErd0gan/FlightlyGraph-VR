using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Haptics;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

/// <summary>
/// Controller vibration for the graph:
/// - node select: one short pulse, stronger for big hubs (like the sound's pitch);
/// - edge select: one light tick;
/// - route (ConnectionFinder): one pulse per leg, so a 2-stop route is felt as 3 taps.
/// Pulses go to the controller that did the action (HapticImpulsePlayer on the
/// controller object of the XR Origin Hands rig). Tracked hands have no motors,
/// so nothing happens while using hand tracking.
/// Put one on any object (e.g. GraphEmptyObject). XRGraphInput and
/// ConnectionFinder call the static methods; with no GraphHaptics in the scene
/// they do nothing.
/// </summary>
public class GraphHaptics : MonoBehaviour
{
    public GraphSelector selector;
    public GraphLoader graph;

    [Header("Node")]
    [Range(0f, 1f)] public float nodeAmplitudeSmall = 0.2f;
    [Range(0f, 1f)] public float nodeAmplitudeHub = 0.6f;
    public float nodeDuration = 0.06f;

    [Header("Edge")]
    [Range(0f, 1f)] public float edgeAmplitude = 0.25f;
    public float edgeDuration = 0.04f;

    [Header("Route (one pulse per leg)")]
    [Range(0f, 1f)] public float pathAmplitude = 0.45f;
    public float pathPulseDuration = 0.05f;
    [Tooltip("Pause between two pulses (s).")]
    public float pathPulseGap = 0.09f;
    public int maxPathPulses = 4;

    private static GraphHaptics instance;
    private NearFarInteractor[] interactors = new NearFarInteractor[0];
    private InteractorHandedness? pendingPathHand;
    private int maxNodeValue;

    private void Awake()
    {
        instance = this;
        if (selector == null) selector = FindFirstObjectByType<GraphSelector>();
        if (graph == null) graph = FindFirstObjectByType<GraphLoader>();
    }

    private void Start()
    {
        // Include inactive: the hands rig switches between hand and controller interactors at runtime.
        interactors = FindObjectsByType<NearFarInteractor>(FindObjectsInactive.Include, FindObjectsSortMode.None);
    }

    private void OnEnable()
    {
        if (selector != null) selector.PathSelected += OnPathSelected;
    }

    private void OnDisable()
    {
        if (selector != null) selector.PathSelected -= OnPathSelected;
    }

    private void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    // ---- Called from XRGraphInput / ConnectionFinder ----

    /// <summary>A node was selected by this interactor (XRI selectEntered).</summary>
    public static void Node(IXRInteractor interactor, GraphNode node)
    {
        if (instance == null) return;
        float t = instance.HubFactor(node);
        Pulse(interactor as Component, Mathf.Lerp(instance.nodeAmplitudeSmall, instance.nodeAmplitudeHub, t), instance.nodeDuration);
    }

    /// <summary>An edge was selected with this interactor's ray.</summary>
    public static void Edge(Component interactor)
    {
        if (instance == null) return;
        Pulse(interactor, instance.edgeAmplitude, instance.edgeDuration);
    }

    /// <summary>Call right before ConnectionFinder.Connect: the route (if found) is felt on this hand.</summary>
    public static void ExpectPath(InteractorHandedness hand)
    {
        if (instance == null) return;
        instance.pendingPathHand = hand;
    }

    // ---- Internals ----

    private void OnPathSelected(IReadOnlyList<GraphNode> nodes, IReadOnlyList<GraphEdge> edges)
    {
        if (!pendingPathHand.HasValue) return; // desktop Shift+click: no controller
        InteractorHandedness hand = pendingPathHand.Value;
        pendingPathHand = null;

        Component target = ActiveInteractor(hand);
        if (target == null) return;
        int pulses = Mathf.Clamp(edges.Count, 1, Mathf.Max(1, maxPathPulses));
        StartCoroutine(PulseTrain(target, pulses));
    }

    private void LateUpdate()
    {
        // No route was found this frame: forget the request so it does not fire later.
        pendingPathHand = null;
    }

    private IEnumerator PulseTrain(Component target, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Pulse(target, pathAmplitude, pathPulseDuration);
            yield return new WaitForSeconds(pathPulseDuration + pathPulseGap);
        }
    }

    private Component ActiveInteractor(InteractorHandedness hand)
    {
        foreach (NearFarInteractor interactor in interactors)
        {
            if (interactor != null && interactor.isActiveAndEnabled && interactor.handedness == hand) return interactor;
        }
        return null;
    }

    /// <summary>0 for the smallest node, 1 for the biggest hub (sqrt, like the sphere size).</summary>
    private float HubFactor(GraphNode node)
    {
        if (graph == null || node == null) return 0f;
        if (maxNodeValue <= 0)
        {
            foreach (GraphNode n in graph.Nodes.Values)
            {
                if (n.value > maxNodeValue) maxNodeValue = n.value;
            }
            if (maxNodeValue <= 0) return 0f;
        }
        return Mathf.Sqrt((float)node.value / maxNodeValue);
    }

    private static void Pulse(Component from, float amplitude, float duration)
    {
        if (from == null) return;
        // On the XR Origin Hands rig the player sits on the controller object above the interactor.
        // Tracked hands have none, so this silently does nothing there.
        HapticImpulsePlayer player = from.GetComponentInParent<HapticImpulsePlayer>();
        if (player != null) player.SendHapticImpulse(Mathf.Clamp01(amplitude), duration);
    }
}
