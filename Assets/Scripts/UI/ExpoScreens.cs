using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Video;

/// <summary>
/// The hall's TVs: one looping video from StreamingAssets, decoded once into a render texture that every screen shows.
/// Screens: the renderers in `screens`, else every object whose name starts with screenPrefix.
/// Paused while the start screen plays its own video (one decoder at a time) and with Reduce motion.
/// Nothing changes when the file is missing or fails: the screens keep their own material.
/// </summary>
public class ExpoScreens : MonoBehaviour
{
    [Tooltip("Video to play (e.g. a 1080p copy made for the TVs). Empty = the file below.")]
    public VideoClip clip;
    [Tooltip("Video file in StreamingAssets, used when no clip is set.")]
    public string video = "intro_background.mp4";
    [Tooltip("Screens to play on. Empty = every object whose name starts with Screen Prefix.")]
    public List<Renderer> screens = new List<Renderer>();
    public string screenPrefix = "ExpoTV_";
    [Tooltip("Material the picture is shown with (an Unlit one). Empty = URP Unlit.")]
    public Material screenMaterial;
    [Tooltip("Brightness of the picture (1 = as recorded).")]
    [Range(0f, 2f)] public float brightness = 1f;
    [Tooltip("Size (px) of the shared picture.")]
    public Vector2Int resolution = new Vector2Int(1280, 720);
    [Tooltip("Pause the TVs while the start screen's own video plays.")]
    public bool pauseDuringIntro = true;

    private VideoPlayer player;
    private RenderTexture texture;
    private Material material;
    private StartAmbience intro;
    private bool ready;
    private readonly Dictionary<Renderer, Material> originals = new Dictionary<Renderer, Material>();

    private void Start()
    {
        if (screens.Count == 0)
        {
            foreach (Renderer r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                if (r.name.StartsWith(screenPrefix)) screens.Add(r);
        }
        screens.RemoveAll(r => r == null);
        if (screens.Count == 0 || (clip == null && string.IsNullOrEmpty(video)))
        {
            Debug.Log("ExpoScreens: no screens or no video set; the TVs stay as they are.");
            enabled = false;
            return;
        }
        string path = clip == null ? Path.Combine(Application.streamingAssetsPath, video) : null;
#if !UNITY_ANDROID || UNITY_EDITOR
        if (clip == null && !File.Exists(path))
        {
            Debug.LogWarning($"ExpoScreens: {video} not found in StreamingAssets; the TVs stay dark.");
            enabled = false;
            return;
        }
#endif
        Shader shader = screenMaterial != null ? screenMaterial.shader : Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
        {
            Debug.LogWarning("ExpoScreens: no Unlit shader found; the TVs stay dark.");
            enabled = false;
            return;
        }

        texture = new RenderTexture(resolution.x, resolution.y, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
        {
            name = "ExpoScreens Video"
        };
        material = screenMaterial != null ? new Material(screenMaterial) : new Material(shader);
        material.name = "ExpoScreens Video (runtime)";
        material.mainTexture = texture;
        if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", texture);
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", new Color(brightness, brightness, brightness, 1f));

        var go = new GameObject("ExpoScreens Video");
        go.transform.SetParent(transform, false);
        player = go.AddComponent<VideoPlayer>();
        player.playOnAwake = false;
        if (clip != null)
        {
            player.source = VideoSource.VideoClip;
            player.clip = clip;
        }
        else
        {
            player.source = VideoSource.Url;
            player.url = path;
        }
        player.isLooping = true;
        player.skipOnDrop = true;
        player.audioOutputMode = VideoAudioOutputMode.None;
        player.renderMode = VideoRenderMode.RenderTexture;
        player.targetTexture = texture;
        player.prepareCompleted += OnPrepared;
        player.errorReceived += OnError;
        player.Prepare();
    }

    private void OnPrepared(VideoPlayer source)
    {
        foreach (Renderer r in screens)
        {
            if (r == null) continue;
            originals[r] = r.sharedMaterial;
            r.sharedMaterial = material;
        }
        ready = true;
        Debug.Log($"ExpoScreens: {(clip != null ? clip.name : video)} on {screens.Count} screens ({source.width} x {source.height}).");
    }

    private void OnError(VideoPlayer source, string message)
    {
        Debug.LogWarning($"ExpoScreens: video failed ({message}); the TVs stay as they are.");
        ready = false;
        Restore();
        enabled = false;
    }

    private void Update()
    {
        if (!ready || player == null) return;
        if (intro == null) intro = FindAnyObjectByType<StartAmbience>();
        bool hold = Comfort.ReduceMotion || (pauseDuringIntro && intro != null && intro.Wanted);
        if (hold)
        {
            // Keep one still frame on the screens.
            if (player.isPlaying && player.frame >= 1) player.Pause();
            else if (!player.isPlaying && player.frame < 1) player.Play();
        }
        else if (!player.isPlaying) player.Play();
    }

    private void Restore()
    {
        foreach (KeyValuePair<Renderer, Material> pair in originals)
            if (pair.Key != null) pair.Key.sharedMaterial = pair.Value;
        originals.Clear();
    }

    private void OnDestroy()
    {
        Restore();
        if (player != null)
        {
            player.prepareCompleted -= OnPrepared;
            player.errorReceived -= OnError;
            player.Stop();
        }
        if (material != null) Destroy(material);
        if (texture != null)
        {
            texture.Release();
            Destroy(texture);
        }
    }
}
