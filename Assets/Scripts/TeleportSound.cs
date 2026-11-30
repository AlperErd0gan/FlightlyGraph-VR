using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Teleportation;

/// <summary>
/// Plays a sound every time the player teleports (XRI TeleportationProvider).
/// The sound is 2D (heard the same in both ears), because after a teleport
/// you are standing at the new spot and the sound is "yours", not the world's.
/// Put it on any object in the scene (e.g. GraphEmptyObject) and assign the clip.
/// </summary>
public class TeleportSound : MonoBehaviour
{
    [Tooltip("Optional. If unset, every TeleportationProvider in the scene is used.")]
    public TeleportationProvider teleportationProvider;
    public AudioClip teleportClip;
    [Range(0f, 1f)] public float volume = 0.5f;
    [Tooltip("Small random pitch variation so repeated teleports do not sound identical.")]
    [Range(0f, 0.1f)] public float pitchJitter = 0.04f;

    private TeleportationProvider[] providers = new TeleportationProvider[0];
    private AudioSource source;

    private void Awake()
    {
        source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = 0f;

        providers = teleportationProvider != null
            ? new[] { teleportationProvider }
            // Include inactive: the rig may enable its locomotion objects later.
            : FindObjectsByType<TeleportationProvider>(FindObjectsInactive.Include, FindObjectsSortMode.None);

        if (providers.Length == 0)
        {
            Debug.LogWarning("TeleportSound: no TeleportationProvider found in the scene.");
        }
    }

    private void OnEnable()
    {
        foreach (TeleportationProvider p in providers)
        {
            if (p != null) p.locomotionEnded += OnTeleported;
        }
    }

    private void OnDisable()
    {
        foreach (TeleportationProvider p in providers)
        {
            if (p != null) p.locomotionEnded -= OnTeleported;
        }
    }

    private void OnTeleported(LocomotionProvider provider)
    {
        if (teleportClip == null) return;
        source.pitch = 1f + Random.Range(-pitchJitter, pitchJitter);
        source.PlayOneShot(teleportClip, volume);
    }
}
