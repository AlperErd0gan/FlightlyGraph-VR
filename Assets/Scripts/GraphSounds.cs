using UnityEngine;

/// <summary>
/// Sound feedback for graph selection: plays a short clip at the selected node
/// (3D / spatial, so in the headset the sound comes from where the node is).
/// Listens to GraphSelector events, so it works for XR pinch / trigger, desktop
/// clicks and ConnectionFinder routes alike. Leave a clip empty to stay silent
/// for that event.
/// </summary>
public class GraphSounds : MonoBehaviour
{
    public GraphSelector selector;
    public GraphLoader graph;

    [Header("Clips (optional each)")]
    public AudioClip nodeSelectClip;
    public AudioClip edgeSelectClip;
    public AudioClip pathClip;
    public AudioClip clearClip;

    [Header("Volume (per clip, multiplied by the master volume)")]
    [Range(0f, 1f)] public float nodeVolume = 1f;
    [Range(0f, 1f)] public float edgeVolume = 1f;
    [Range(0f, 1f)] public float pathVolume = 1f;
    [Range(0f, 1f)] public float clearVolume = 1f;

    [Header("Playback")]
    [Tooltip("Master volume for all graph sounds.")]
    [Range(0f, 1f)] public float volume = 0.7f;
    [Tooltip("1 = fully 3D (sound comes from the node), 0 = flat 2D.")]
    [Range(0f, 1f)] public float spatialBlend = 1f;
    [Tooltip("Bigger hubs play a lower pitch, small airports a higher one.")]
    public bool pitchByNodeSize = true;
    [Tooltip("x = pitch of the biggest hub, y = pitch of the smallest node.")]
    public Vector2 pitchRange = new Vector2(0.85f, 1.2f);
    [Tooltip("Small random pitch variation so repeated clicks do not sound robotic.")]
    [Range(0f, 0.1f)] public float pitchJitter = 0.03f;

    private AudioSource source;
    private Vector3 lastPosition;
    private int maxNodeValue;

    private void Awake()
    {
        if (selector == null) selector = FindFirstObjectByType<GraphSelector>();
        if (graph == null) graph = FindFirstObjectByType<GraphLoader>();

        // One reusable source, moved to wherever the sound should come from.
        var go = new GameObject("GraphSoundSource");
        go.transform.SetParent(transform, false);
        source = go.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = spatialBlend;
        source.rolloffMode = AudioRolloffMode.Linear;
        source.minDistance = 0.5f;
        source.maxDistance = 15f;
        source.dopplerLevel = 0f;
    }

    private void OnEnable()
    {
        if (selector == null) return;
        selector.NodeSelected += OnNode;
        selector.EdgeSelected += OnEdge;
        selector.PathSelected += OnPath;
        selector.SelectionCleared += OnClear;
    }

    private void OnDisable()
    {
        if (selector == null) return;
        selector.NodeSelected -= OnNode;
        selector.EdgeSelected -= OnEdge;
        selector.PathSelected -= OnPath;
        selector.SelectionCleared -= OnClear;
    }

    private void OnNode(GraphNode node)
    {
        Play(nodeSelectClip, node.transform.position, PitchFor(node), nodeVolume);
    }

    private void OnEdge(GraphEdge edge)
    {
        Play(edgeSelectClip, edge.Midpoint, 1f, edgeVolume);
    }

    private void OnPath(System.Collections.Generic.IReadOnlyList<GraphNode> nodes,
                        System.Collections.Generic.IReadOnlyList<GraphEdge> edges)
    {
        // Sound comes from the destination node.
        Play(pathClip, nodes[nodes.Count - 1].transform.position, 1f, pathVolume);
    }

    private void OnClear()
    {
        Play(clearClip, lastPosition, 1f, clearVolume);
    }

    private float PitchFor(GraphNode node)
    {
        if (!pitchByNodeSize || graph == null) return 1f;
        if (maxNodeValue <= 0)
        {
            foreach (GraphNode n in graph.Nodes.Values)
            {
                if (n.value > maxNodeValue) maxNodeValue = n.value;
            }
            if (maxNodeValue <= 0) return 1f;
        }
        // sqrt, like the sphere size: hubs clearly lower, small nodes spread out.
        float t = Mathf.Sqrt((float)node.value / maxNodeValue);
        return Mathf.Lerp(pitchRange.y, pitchRange.x, t);
    }

    private void Play(AudioClip clip, Vector3 position, float pitch, float clipVolume)
    {
        lastPosition = position;
        if (clip == null || source == null) return;
        source.transform.position = position;
        source.spatialBlend = spatialBlend;
        source.pitch = pitch + Random.Range(-pitchJitter, pitchJitter);
        source.PlayOneShot(clip, volume * clipVolume);
    }
}
