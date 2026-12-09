using Unity.XR.CoreUtils;
using UnityEngine;

/// <summary>
/// A small turn towards what was just picked (voice command, dashboard), instead of facing it fully:
/// nothing when it is already in view, else at most MaxDegrees, left or right only, in one snap.
/// Not during the guided tour (it turns by itself) or while an airport is being held.
/// </summary>
public static class ViewTurn
{
    public const float InViewDegrees = 30f; // this close to straight ahead: leave the view alone
    public const float MaxDegrees = 25f;

    /// <summary>Returns the degrees turned (0 = none).</summary>
    public static float Toward(Vector3 point)
    {
        if (GuidedTour.InputLocked) return 0f;
        XRGraphInput input = Object.FindFirstObjectByType<XRGraphInput>();
        if (input != null && input.Holding) return 0f;
        XROrigin origin = Object.FindFirstObjectByType<XROrigin>();
        Camera cam = Camera.main;
        if (origin == null || cam == null) return 0f;
        Vector3 forward = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up);
        Vector3 toPoint = Vector3.ProjectOnPlane(point - cam.transform.position, Vector3.up);
        if (forward.sqrMagnitude < 1e-6f || toPoint.sqrMagnitude < 1e-6f) return 0f;
        float angle = Vector3.SignedAngle(forward, toPoint, Vector3.up);
        if (Mathf.Abs(angle) <= InViewDegrees) return 0f;
        float turn = Mathf.Clamp(angle, -MaxDegrees, MaxDegrees);
        origin.RotateAroundCameraUsingOriginUp(turn);
        return turn;
    }
}
