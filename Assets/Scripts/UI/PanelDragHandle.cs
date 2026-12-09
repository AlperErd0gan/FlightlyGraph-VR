using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// Lets a world-space panel be dragged to another place: point at it where nothing else is, hold the trigger or pinch (or the
/// left mouse button in the Editor / Desktop condition) and move. With a radius the panel slides over a sphere around the
/// eyes: always the same distance from you, whatever way you drag; it turns to face you (upright). Without a radius it slides
/// along its own plane. A place can be refused (isBlocked): the panel then stays where it was. Added by DataDashboard.
/// </summary>
public class PanelDragHandle : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    /// <summary>The panel that moves.</summary>
    public Transform target;
    [Tooltip("Fixed distance from the eyes while dragged (m): the panel slides over a sphere around you. 0 = free (along its plane).")]
    public float radius = 0f;
    [Tooltip("Highest and lowest the panel may be dragged, as the vertical share of the direction (1 = straight up or down).")]
    [Range(0.2f, 1f)] public float maxVertical = 0.85f;
    [Tooltip("Closest and farthest the panel may be dragged from the eyes (m); only without a radius.")]
    public Vector2 distanceRange = new Vector2(0.45f, 3f);
    [Tooltip("A drag counts only after the panel was moved this far (m): a click on an empty spot that wobbles a little does not move or pin it.")]
    public float startDistance = 0.03f;
    [Tooltip("How quickly the panel catches up with the ray while dragged (per second). Lower = steadier but slower; hand rays shake more than controller rays.")]
    public float followRate = 18f;

    /// <summary>Returns true for a place the panel must not go to (e.g. inside the box around the map).</summary>
    public Func<Vector3, bool> isBlocked;

    /// <summary>Raised when a real drag starts: the panel stops following the head.</summary>
    public event Action DragStarted;
    /// <summary>Raised when the panel is let go.</summary>
    public event Action DragEnded;

    private Vector3 grabOffset;     // plane mode
    private Quaternion grabTurn;    // sphere mode: from the direction of the grabbed spot to the panel's direction
    private bool dragging;
    private bool moved;
    private Vector3 startPosition;
    private Vector3 wantedPosition;
    private Quaternion wantedRotation;

    public void OnBeginDrag(PointerEventData eventData)
    {
        if (target == null || !TryRay(eventData, out Ray ray)) return;
        Camera cam = Camera.main;
        if (radius > 0f && cam != null)
        {
            if (!TrySphere(ray, cam.transform.position, radius, out Vector3 spot)) return;
            grabTurn = Quaternion.FromToRotation((spot - cam.transform.position).normalized,
                                                 (target.position - cam.transform.position).normalized);
        }
        else
        {
            if (!TryPlane(ray, out Vector3 hit)) return;
            grabOffset = target.position - hit;
        }
        dragging = true;
        startPosition = target.position;
        wantedPosition = target.position;
        wantedRotation = target.rotation;
        moved = false;
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (!dragging || target == null || !TryRay(eventData, out Ray ray)) return;
        Camera cam = Camera.main;
        Vector3 position;
        if (radius > 0f && cam != null)
        {
            Vector3 head = cam.transform.position;
            if (!TrySphere(ray, head, radius, out Vector3 spot)) return;
            Vector3 direction = grabTurn * (spot - head).normalized;
            if (Mathf.Abs(direction.y) > maxVertical)
            {
                direction.y = Mathf.Sign(direction.y) * maxVertical;
                direction = direction.normalized;
            }
            position = head + direction * radius;
        }
        else
        {
            if (!TryPlane(ray, out Vector3 hit)) return;
            position = hit + grabOffset;
            if (cam != null)
            {
                Vector3 head = cam.transform.position;
                Vector3 away = position - head;
                if (away.sqrMagnitude > 1e-6f)
                {
                    position = head + Vector3.ClampMagnitude(away, distanceRange.y);
                    if ((position - head).magnitude < distanceRange.x) position = head + away.normalized * distanceRange.x;
                }
            }
        }
        if (isBlocked != null && isBlocked(position)) return; // not there: it stays at the last allowed place
        if (!moved)
        {
            if ((position - startPosition).sqrMagnitude < startDistance * startDistance) return;
            moved = true;
            DragStarted?.Invoke(); // only now: the panel stops following the head
        }
        wantedPosition = position;
        if (cam != null)
        {
            Vector3 flat = Vector3.ProjectOnPlane(position - cam.transform.position, Vector3.up);
            if (flat.sqrMagnitude > 1e-6f) wantedRotation = Quaternion.LookRotation(flat, Vector3.up); // upright, facing the user
        }
    }

    // The panel eases towards where the ray wants it, so that a shaking hand does not shake the panel.
    private void Update()
    {
        if (!dragging || !moved || target == null) return;
        float t = 1f - Mathf.Exp(-followRate * Time.unscaledDeltaTime);
        target.position = Vector3.Lerp(target.position, wantedPosition, t);
        target.rotation = Quaternion.Slerp(target.rotation, wantedRotation, t);
    }

    public void OnEndDrag(PointerEventData eventData)
    {
        if (!dragging) return;
        dragging = false;
        if (!moved) return; // a click, not a drag
        if (target != null)
        {
            target.position = wantedPosition; // where it was let go, not a step short of it
            target.rotation = wantedRotation;
        }
        DragEnded?.Invoke();
    }

    // The pointer's ray: the XR ray, or the mouse position seen from the camera.
    private static bool TryRay(PointerEventData eventData, out Ray ray)
    {
        ray = default;
        if (eventData is TrackedDeviceEventData tracked && tracked.rayPoints != null && tracked.rayPoints.Count >= 2)
        {
            Vector3 direction = tracked.rayPoints[1] - tracked.rayPoints[0];
            if (direction.sqrMagnitude < 1e-8f) return false;
            ray = new Ray(tracked.rayPoints[0], direction.normalized);
            return true;
        }
        Camera cam = eventData.pressEventCamera != null ? eventData.pressEventCamera : Camera.main;
        if (cam == null) return false;
        ray = cam.ScreenPointToRay(eventData.position);
        return true;
    }

    // Where the ray meets the panel's plane.
    private bool TryPlane(Ray ray, out Vector3 hit)
    {
        hit = default;
        var plane = new Plane(target.forward, target.position);
        if (!plane.Raycast(ray, out float enter) || enter <= 0f) return false;
        hit = ray.GetPoint(enter);
        return true;
    }

    // Where the ray leaves the sphere around `centre` (the spot it points at on that sphere); the closest point when it misses.
    private static bool TrySphere(Ray ray, Vector3 centre, float radius, out Vector3 spot)
    {
        Vector3 oc = ray.origin - centre;
        float b = Vector3.Dot(oc, ray.direction);
        float c = Vector3.Dot(oc, oc) - radius * radius;
        float discriminant = b * b - c;
        float t = discriminant >= 0f ? -b + Mathf.Sqrt(discriminant) : -b;
        spot = ray.origin + ray.direction * Mathf.Max(0f, t);
        return (spot - centre).sqrMagnitude > 1e-6f;
    }
}
