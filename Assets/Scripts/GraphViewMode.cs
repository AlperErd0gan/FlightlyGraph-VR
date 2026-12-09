using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Hands;

/// <summary>
/// Switches the graph between two views:
/// - TopRoutes: nodes coloured by traffic, the most important edges, labels on the
///   biggest airports (the scene's usual look);
/// - Regional: nodes and edges coloured by community (layout_3d.py `community`),
///   edges inside communities plus a few faint ones between them, labels on the
///   biggest airports of each community, the info panel names the cluster.
/// Toggle: left thumbstick click (L3; toggleBinding), left palm facing up + pinch with
/// bare hands, V in the Editor. One button toggles both ways; B / Y stay free (they
/// usually mean back / cancel).
/// A short notice in front of the viewer shows the new mode.
/// </summary>
public class GraphViewMode : MonoBehaviour
{
    public enum ViewMode { TopRoutes, Regional }

    public GraphLoader graph;
    public GraphSelector selector;
    [Tooltip("Optional; relabelled per mode. Found in the scene if unset.")]
    public HubLabels hubLabels;
    public ViewMode startMode = ViewMode.TopRoutes;
    [Tooltip("Controller button that switches the view (Input System path). Default: left thumbstick click (L3); " +
             "e.g. <XRController>{RightHand}/{Primary2DAxisClick} for R3. Empty = no controller button.")]
    public string toggleBinding = "<XRController>{LeftHand}/{Primary2DAxisClick}";

    [Header("Hand gesture (left palm up + pinch)")]
    public bool handGesture = true;
    [Tooltip("How closely the palm must face up: dot(palm direction, up).")]
    [Range(0f, 1f)] public float palmUpThreshold = 0.7f;
    [Tooltip("Thumb tip to index tip distance (m) that counts as a pinch.")]
    public float pinchDistance = 0.02f;
    [Tooltip("Once pinching, the fingers may open this far (m) before the pinch ends: a pinch at the edge of pinchDistance does not flicker.")]
    public float pinchReleaseDistance = 0.035f;
    [Tooltip("Once the gesture has started, the palm may turn this far from up before it ends (dot(palm direction, up)); below palmUpThreshold.")]
    [Range(0f, 1f)] public float palmUpKeepThreshold = 0.5f;
    [Tooltip("The pinch with the palm up must be held this long (s) to count: a pinch on the way to something else does not switch the view.")]
    public float gestureConfirmSeconds = 0.12f;
    [Tooltip("After the gesture switched the view, it cannot switch again for this long (s).")]
    public float gestureCooldownSeconds = 0.8f;

    [Header("Notice")]
    public float noticeSeconds = 1.5f;
    public float noticeDistance = 0.9f;
    public float noticeFontSize = 0.25f;

    public ViewMode Mode { get; private set; }

    private InputAction toggleAction;
    private XRHandSubsystem hands;
    private bool wasPinching;
    private bool gestureFired;       // this pinch has already switched the view
    private float pinchStartedAt;
    private float nextGestureAllowed;
    private bool applied;
    private TextMeshPro notice;
    private float noticeUntil;

    private void Awake()
    {
        if (graph == null) graph = FindFirstObjectByType<GraphLoader>();
        if (selector == null) selector = FindFirstObjectByType<GraphSelector>();
        if (hubLabels == null) hubLabels = FindFirstObjectByType<HubLabels>();

        toggleAction = new InputAction("Toggle View Mode", InputActionType.Button);
        if (!string.IsNullOrEmpty(toggleBinding)) toggleAction.AddBinding(toggleBinding);
        toggleAction.AddBinding("<Keyboard>/v");

        notice = new GameObject("ViewMode Notice").AddComponent<TextMeshPro>();
        notice.fontSize = noticeFontSize;
        notice.alignment = TextAlignmentOptions.Center;
        notice.textWrappingMode = TextWrappingModes.NoWrap;
        notice.gameObject.SetActive(false);
    }

    private void OnEnable() => toggleAction.Enable();

    private void OnDisable() => toggleAction.Disable();

    private void OnDestroy()
    {
        toggleAction.Dispose();
        if (notice != null) Destroy(notice.gameObject);
    }

    private void Update()
    {
        if (graph == null || !graph.IsLoaded) return;
        if (!applied)
        {
            // First frame after loading: apply the start mode without a notice.
            Apply(startMode, false);
            applied = true;
        }

        bool palmPinch = LeftPalmUpPinchStarted(); // always read, so the gesture state stays current
        if (!GuidedTour.InputLocked && (toggleAction.WasPressedThisFrame() || palmPinch))
        {
            Apply(Mode == ViewMode.TopRoutes ? ViewMode.Regional : ViewMode.TopRoutes, true);
        }

        if (notice.gameObject.activeSelf && Time.time > noticeUntil)
        {
            notice.gameObject.SetActive(false);
        }
    }

    public void Apply(ViewMode mode, bool showNotice)
    {
        Mode = mode;
        bool regional = mode == ViewMode.Regional;
        // Highlights are drawn on top of the old colours: drop them before recolouring.
        if (selector != null) selector.ClearSelection();
        graph.SetRegionalView(regional);
        if (hubLabels != null) hubLabels.SetRegional(regional);
        if (showNotice) ShowNotice(regional ? $"Regional clusters ({graph.Communities.Count})" : "Top routes");
    }

    /// <summary>True on the frame the left hand starts pinching while its palm faces up.</summary>
    private bool LeftPalmUpPinchStarted()
    {
        if (!handGesture) return false;
        if (hands == null || !hands.running)
        {
            hands = null;
            var list = new List<XRHandSubsystem>();
            SubsystemManager.GetSubsystems(list);
            foreach (XRHandSubsystem s in list)
            {
                if (s.running) hands = s;
            }
            if (hands == null) return false;
        }

        XRHand hand = hands.leftHand;
        bool pinching = false;
        if (hand.isTracked &&
            hand.GetJoint(XRHandJointID.Palm).TryGetPose(out Pose palm) &&
            hand.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out Pose thumb) &&
            hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out Pose index))
        {
            // XR Hands' palm direction is the palm joint's -Y (as in its gesture utilities).
            float up = Vector3.Dot(palm.rotation * Vector3.down, Vector3.up);
            float gap = Vector3.Distance(thumb.position, index.position);
            // Easy to keep, harder to start: a pinch right at the limit does not flicker on and off.
            pinching = wasPinching
                ? up >= palmUpKeepThreshold && gap <= pinchReleaseDistance
                : up >= palmUpThreshold && gap <= pinchDistance;
        }
        if (!pinching)
        {
            wasPinching = false;
            gestureFired = false;
            return false;
        }
        if (!wasPinching)
        {
            wasPinching = true;
            pinchStartedAt = Time.unscaledTime;
        }
        // Held long enough, once per pinch, and not right after the last switch.
        if (gestureFired || Time.unscaledTime - pinchStartedAt < gestureConfirmSeconds) return false;
        if (Time.unscaledTime < nextGestureAllowed) return false;
        gestureFired = true;
        nextGestureAllowed = Time.unscaledTime + gestureCooldownSeconds;
        Camera cam = Camera.main;
        if (cam != null) UISounds.Play(UISounds.Open, cam.transform.position + cam.transform.forward * 0.4f); // the gesture was recognised
        return true;
    }

    private void ShowNotice(string text)
    {
        Camera cam = Camera.main;
        if (cam == null) return;
        Transform head = cam.transform;
        notice.text = "Mode: " + text;
        notice.transform.position = head.position + head.forward * noticeDistance;
        // TMP text reads correctly when its +Z points away from the viewer.
        notice.transform.rotation = Quaternion.LookRotation(notice.transform.position - head.position, Vector3.up);
        notice.gameObject.SetActive(true);
        noticeUntil = Time.time + noticeSeconds;
    }
}
