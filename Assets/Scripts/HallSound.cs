using UnityEngine;

/// <summary>
/// The sound of the hall: a quiet murmur of a terminal and now and then an announcement chime, both made in code (no audio
/// files). It is not a flat loop: the murmur swells and fades, the chime comes at uneven times, and both step back while
/// Rebecca or the narrator speaks. Volume: dashboard -> Controls (0 = off); 10 % at every start, so nobody inherits another person's setting.
/// Adds itself when the scene has the ExpoHall.
/// </summary>
public class HallSound : MonoBehaviour
{
    private const float DefaultVolume = 0.1f;
    private const int Rate = 22050;

    private static float volume = DefaultVolume;

    /// <summary>0 (off) .. 1, in steps of 0.1. Starts at 10 % every time.</summary>
    public static float Volume
    {
        get => volume;
        set => volume = Mathf.Round(Mathf.Clamp01(value) * 10f) / 10f;
    }

    /// <summary>The volume at every start.</summary>
    public static float StartVolume => DefaultVolume;

    [Tooltip("Loudness of the murmur at full volume.")]
    public float murmurGain = 0.5f;
    [Tooltip("Loudness of the chime at full volume.")]
    public float chimeGain = 0.35f;
    [Tooltip("Shortest and longest pause (s) between two chimes.")]
    public Vector2 chimeEvery = new Vector2(35f, 80f);
    [Tooltip("The hall steps back to this share while somebody speaks.")]
    [Range(0f, 1f)] public float duckedShare = 0.2f;

    private AudioSource murmur, chime;
    private float swell = 0.8f, swellTarget = 0.8f, duck = 0f, nextSwell, nextChime, nextSearch;
    private NodeNarrator narrator;
    private GeminiLiveAssistant gemini;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AddToScene()
    {
        volume = DefaultVolume; // also without a domain reload
        if (GameObject.Find("ExpoHall") == null || FindFirstObjectByType<HallSound>() != null) return;
        new GameObject("HallSound").AddComponent<HallSound>();
    }

    private void Awake()
    {
        murmur = Source(MakeMurmur(), true);
        chime = Source(MakeChime(), false);
        murmur.volume = 0f;
        murmur.Play();
        nextChime = Time.unscaledTime + Random.Range(chimeEvery.x, chimeEvery.y);
    }

    private AudioSource Source(AudioClip clip, bool loop)
    {
        AudioSource source = gameObject.AddComponent<AudioSource>();
        source.clip = clip;
        source.loop = loop;
        source.playOnAwake = false;
        source.spatialBlend = 0f;
        return source;
    }

    private void OnDestroy()
    {
        if (murmur != null && murmur.clip != null) Destroy(murmur.clip);
        if (chime != null && chime.clip != null) Destroy(chime.clip);
    }

    private void Update()
    {
        float now = Time.unscaledTime;
        if (now >= nextSwell)
        {
            nextSwell = now + Random.Range(5f, 12f);
            swellTarget = Random.Range(0.55f, 1f);
        }
        swell = Mathf.MoveTowards(swell, swellTarget, Time.unscaledDeltaTime * 0.08f);
        // Silent until Start exploring: the intro has its own sound (StartAmbience).
        float level = StartPanel.BeforeStart ? 0f : SomebodySpeaks() ? duckedShare : 1f;
        duck = Mathf.MoveTowards(duck, level, Time.unscaledDeltaTime * 2f);
        murmur.volume = Volume * murmurGain * swell * duck;

        if (now >= nextChime)
        {
            nextChime = now + Random.Range(chimeEvery.x, chimeEvery.y);
            if (Volume > 0f && duck > 0.9f) chime.PlayOneShot(chime.clip, Volume * chimeGain);
        }
    }

    private bool SomebodySpeaks()
    {
        if (Time.unscaledTime >= nextSearch)
        {
            nextSearch = Time.unscaledTime + 2f;
            if (narrator == null) narrator = FindFirstObjectByType<NodeNarrator>();
            if (gemini == null) gemini = FindFirstObjectByType<GeminiLiveAssistant>();
        }
        return (narrator != null && narrator.IsSpeaking == true) || (gemini != null && gemini.IsSpeaking);
    }

    // A crowd far away: a low rumble and a few bands of noise that rise and fall like talking. Loops without a seam.
    private static AudioClip MakeMurmur()
    {
        const int seconds = 20;
        int length = Rate * seconds, fade = Rate;
        var data = new float[length + fade];
        var random = new System.Random(7);
        float Noise() => (float)random.NextDouble() * 2f - 1f;

        float rumble = 0f;
        for (int i = 0; i < data.Length; i++)
        {
            rumble = rumble * 0.985f + Noise() * 0.015f;
            data[i] = rumble * 1.6f;
        }
        for (int voice = 0; voice < 6; voice++)
        {
            float centre = 220f + voice * 130f;
            float f = 2f * Mathf.Sin(Mathf.PI * centre / Rate), low = 0f, band = 0f;
            float level = 0f, target = 0f;
            int until = 0;
            for (int i = 0; i < data.Length; i++)
            {
                if (i >= until)
                {
                    until = i + random.Next(Rate / 8, Rate / 2); // about a syllable
                    target = random.NextDouble() < 0.35 ? 0f : (float)random.NextDouble();
                }
                level += (target - level) * 0.0008f;
                low += f * band;
                float high = Noise() - low - 0.25f * band; // state variable band pass
                band += f * high;
                data[i] += band * level * 0.025f;
            }
        }
        var loop = new float[length];
        System.Array.Copy(data, loop, length);
        for (int i = 0; i < fade; i++)
        {
            float t = (float)i / fade;
            loop[i] = data[i] * t + data[length + i] * (1f - t); // the tail runs into the start
        }
        return Clip("Hall Murmur", loop, 0.5f);
    }

    // Three soft notes, as before an announcement.
    private static AudioClip MakeChime()
    {
        float[] notes = { 783.99f, 659.25f, 523.25f };
        var data = new float[(int)(Rate * 2.6f)];
        for (int n = 0; n < notes.Length; n++)
        {
            int start = (int)(Rate * 0.45f * n);
            for (int i = start; i < data.Length; i++)
            {
                float t = (float)(i - start) / Rate;
                float envelope = Mathf.Min(1f, t / 0.02f) * Mathf.Exp(-t * 2.6f);
                data[i] += envelope * (Mathf.Sin(2f * Mathf.PI * notes[n] * t) + 0.25f * Mathf.Sin(4f * Mathf.PI * notes[n] * t));
            }
        }
        return Clip("Hall Chime", data, 0.7f);
    }

    private static AudioClip Clip(string name, float[] data, float peak)
    {
        float max = 0.0001f;
        foreach (float v in data) max = Mathf.Max(max, Mathf.Abs(v));
        for (int i = 0; i < data.Length; i++) data[i] *= peak / max;
        AudioClip clip = AudioClip.Create(name, data.Length, 1, Rate, false);
        clip.SetData(data, 0);
        return clip;
    }
}
