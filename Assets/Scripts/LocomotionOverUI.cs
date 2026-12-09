using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Samples.StarterAssets;

/// <summary>
/// Walking and turning keep working while a controller points at or presses UI. The XRI starter rig switches the thumbstick
/// over to UI scrolling when the ray is on UI that can scroll (anything with a scroll handler, e.g. an EventTrigger), so you
/// could not move while aiming at a button of the start menu, the dashboard or any other panel. Scrolling by thumbstick is
/// switched off for the whole run; nothing in the scene is changed. Adds itself when the scene has loaded.
/// </summary>
public static class LocomotionOverUI
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Apply()
    {
        // Include inactive: the rig switches the controllers off while the hands are used.
        var managers = Object.FindObjectsByType<ControllerInputActionManager>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (ControllerInputActionManager manager in managers)
        {
            manager.uiScrollingEnabled = false;
        }
        if (managers.Length > 0) Debug.Log($"LocomotionOverUI: moving stays on over UI ({managers.Length} controllers).");
    }
}
