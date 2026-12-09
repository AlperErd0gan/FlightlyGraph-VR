using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

/// <summary>
/// XR input for the graph, the same with hands (pinch) and controllers (grip):
/// - node: once the graph is loaded, every node gets an XRSimpleInteractable.
///   Nothing selected yet: select on it selects the node. Another node already
///   selected: a short select selects this one instead; holding it for
///   connectHoldSeconds shows the connection between the two (ConnectionFinder),
///   so routes work without an A / X button. The held node grows while holding.
/// - empty space: edges have no colliders, so a short select (tap) that hovers
///   nothing is first offered to GraphSelector.RayClicked (aircraft of the live
///   flights), then tested against the edge arcs (GraphSelector.PickEdgeAlongRay);
///   a miss clears the selection. Holding on empty space is left to HandTeleport.
/// - feedback: pressing an airport clicks at once (the rig's SimpleHapticFeedback vibrates
///   on select; ControllerHaptics fills in when the rig has none); a picked aircraft or route
///   clicks and pulses, and a found connection gives a firmer pulse.
/// </summary>
public class XRGraphInput : MonoBehaviour
{
    public GraphLoader graph;
    public GraphSelector selector;
    [Tooltip("Optional. Enables hold-to-connect; found in the scene if unset.")]
    public ConnectionFinder connectionFinder;
    [Tooltip("Collider radius relative to the visual sphere; >1 makes small nodes easier to hit, but too large overlaps dense regions (Europe).")]
    public float colliderScale = 1.5f;
    [Tooltip("Turn off GraphSelector's mouse picking. Keep on for XR: the XR Interaction Simulator also uses the mouse.")]
    public bool disableMouseSelection = true;

    [Header("Gestures")]
    [Tooltip("Hold select on a second node this long to show the connection to the selected node.")]
    public float connectHoldSeconds = 0.6f;
    [Tooltip("How much the held node grows while holding (0.3 = +30%), as progress feedback.")]
    public float holdGrow = 0.3f;
    [Tooltip("A select on empty space shorter than this is a tap (edge pick / clear). Keep below HandTeleport.holdSeconds.")]
    public float tapMaxSeconds = 0.35f;

    [Header("Edges")]
    [Tooltip("Max angle (degrees, seen from the hand) between the ray and an edge for it to count as hit.")]
    public float edgePickAngle = 1.5f;
    [Tooltip("With hand tracking the ray shakes more than with a controller: edgePickAngle is this many times larger for hands.")]
    public float handEdgePickScale = 1.6f;
    [Tooltip("A tap on empty space (no node, no edge) clears the selection.")]
    public bool clearOnEmptySelect = true;

    /// <summary>Select held on a node while another node is selected.</summary>
    private class PendingHold
    {
        public GraphNode node;
        public float startTime;
        public Vector3 baseScale;
        public bool connected;
    }

    private NearFarInteractor[] interactors = new NearFarInteractor[0];
    private readonly Dictionary<IXRSelectInteractor, PendingHold> holds = new Dictionary<IXRSelectInteractor, PendingHold>();

    /// <summary>An airport is being held right now.</summary>
    public bool Holding => holds.Count > 0;
    // Press time of selects that started on empty space, per interactor.
    private readonly Dictionary<NearFarInteractor, float> emptyPresses = new Dictionary<NearFarInteractor, float>();
    private bool wired;

    private void Awake()
    {
        if (graph == null) graph = FindFirstObjectByType<GraphLoader>();
        if (selector == null) selector = FindFirstObjectByType<GraphSelector>();
        if (connectionFinder == null) connectionFinder = FindFirstObjectByType<ConnectionFinder>();
    }

    private void Start()
    {
        if (selector != null && disableMouseSelection) selector.mouseInput = false;
        // Include inactive: the hands rig switches between hand and controller interactors at runtime.
        interactors = FindObjectsByType<NearFarInteractor>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        if (interactors.Length == 0)
        {
            Debug.LogWarning("XRGraphInput: no NearFarInteractor in scene; edge selection disabled.");
        }
    }

    private void Update()
    {
        if (graph == null || selector == null || !graph.IsLoaded) return;

        if (!wired)
        {
            WireNodes();
        }

        if (GuidedTour.InputLocked)
        {
            CancelHolds();
            emptyPresses.Clear();
            return;
        }
        UpdateHolds();
        UpdateEmptySpaceTaps();
    }

    private void UpdateHolds()
    {
        foreach (KeyValuePair<IXRSelectInteractor, PendingHold> pair in holds)
        {
            PendingHold hold = pair.Value;
            if (hold.connected) continue;
            float progress = Mathf.Clamp01((Time.time - hold.startTime) / connectHoldSeconds);
            hold.node.transform.localScale = hold.baseScale * (1f + holdGrow * progress);
            if (progress >= 1f)
            {
                hold.connected = true;
                hold.node.transform.localScale = hold.baseScale;
                GraphNode from = selector.SelectedNode;
                if (from != null && from != hold.node && connectionFinder.ShowConnection(from, hold.node))
                {
                    ControllerHaptics.Pulse(pair.Key as Component, ControllerHaptics.FoundAmplitude, ControllerHaptics.FoundSeconds);
                    // Hands have no haptics: the found connection is also heard.
                    UISounds.Play(UISounds.Open, hold.node.transform.position);
                }
            }
        }
    }

    private void UpdateEmptySpaceTaps()
    {
        foreach (NearFarInteractor interactor in interactors)
        {
            if (interactor == null || !interactor.isActiveAndEnabled) continue;

            // Hovering a node (or anything else interactable): XRI handles that select itself.
            // Pointing at UI (e.g. the dashboard) is not empty space: the press belongs to the UI.
            if (interactor.selectInput.ReadWasPerformedThisFrame() && !interactor.hasHover && !interactor.hasSelection &&
                !interactor.TryGetCurrentUIRaycastResult(out _))
            {
                emptyPresses[interactor] = Time.time;
            }

            if (!interactor.selectInput.ReadWasCompletedThisFrame()) continue;
            if (!emptyPresses.TryGetValue(interactor, out float pressTime)) continue;
            emptyPresses.Remove(interactor);
            if (Time.time - pressTime > tapMaxSeconds) continue; // a hold: teleport aiming, not a tap

            Transform origin = interactor.curveOrigin;
            if (origin == null) continue;
            var ray = new Ray(origin.position, origin.forward);
            if (selector.OfferRayClick(ray)) // e.g. an aircraft of the live flights (it plays its own click)
            {
                ControllerHaptics.Pulse(interactor, ControllerHaptics.TapAmplitude, ControllerHaptics.TapSeconds);
                continue;
            }
            GraphEdge edge = selector.PickEdgeAlongRay(ray, IsHand(interactor) ? edgePickAngle * handEdgePickScale : edgePickAngle);
            if (edge != null)
            {
                selector.SelectEdge(edge);
                UISounds.Play(UISounds.Click, edge.Midpoint);
                ControllerHaptics.Pulse(interactor, ControllerHaptics.TapAmplitude, ControllerHaptics.TapSeconds);
            }
            else if (clearOnEmptySelect)
            {
                selector.ClearSelection();
            }
        }
    }

    // The interactor of a tracked hand (the rig's hand interactors sit under a "Hand" object, the controllers' under "Controller").
    private static bool IsHand(Component interactor)
    {
        for (Transform t = interactor != null ? interactor.transform : null; t != null; t = t.parent)
        {
            if (t.name.Contains("Controller")) return false;
            if (t.name.Contains("Hand")) return true;
        }
        return false;
    }

    private void WireNodes()
    {
        foreach (GraphNode node in graph.Nodes.Values)
        {
            SphereCollider col = node.GetComponent<SphereCollider>();
            if (col != null) col.radius = 0.5f * colliderScale;

            // XRBaseInteractable collects colliders in Awake, so the collider must exist first.
            XRSimpleInteractable interactable = node.gameObject.AddComponent<XRSimpleInteractable>();
            GraphNode captured = node;
            interactable.selectEntered.AddListener(args => OnNodeSelectEntered(captured, args.interactorObject));
            interactable.selectExited.AddListener(args => OnNodeSelectExited(args.interactorObject));
        }
        wired = true;
        Debug.Log($"XRGraphInput: {graph.Nodes.Count} nodes made XR-selectable, {interactors.Length} Near-Far interactors found.");
    }

    private void OnNodeSelectEntered(GraphNode node, IXRSelectInteractor interactor)
    {
        if (GuidedTour.InputLocked) return; // the guided tour drives the selection
        // The press is acknowledged at once, also when it may turn into a hold-to-connect.
        UISounds.Play(UISounds.Click, node.transform.position);
        ControllerHaptics.SelectPulse(interactor as Component);
        GraphNode selected = selector.SelectedNode;
        if (connectionFinder == null || selected == null || selected == node)
        {
            selector.SelectNode(node);
            return;
        }
        // Another node is selected: wait to see whether this is a tap (select) or a hold (connect).
        holds[interactor] = new PendingHold
        {
            node = node,
            startTime = Time.time,
            baseScale = node.transform.localScale,
        };
    }

    /// <summary>Drops pending hold-to-connect gestures and restores the held nodes' size.</summary>
    private void CancelHolds()
    {
        foreach (PendingHold hold in holds.Values) hold.node.transform.localScale = hold.baseScale;
        holds.Clear();
    }

    private void OnNodeSelectExited(IXRSelectInteractor interactor)
    {
        if (!holds.TryGetValue(interactor, out PendingHold hold)) return;
        holds.Remove(interactor);
        hold.node.transform.localScale = hold.baseScale;
        if (!hold.connected)
        {
            selector.SelectNode(hold.node);
        }
    }
}
