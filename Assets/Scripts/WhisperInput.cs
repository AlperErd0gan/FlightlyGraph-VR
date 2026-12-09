using System;
using System.Text.RegularExpressions;
using UnityEngine;
using Whisper;
using Whisper.Utils;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

/// <summary>
/// Push to talk turned into text on this device with Whisper (package com.whisper.unity, model in
/// StreamingAssets/Whisper). Nothing is sent anywhere, and the PC and the headset use the same recogniser.
/// The microphone stays open as a ring buffer, so the first word is not cut off. Added by VoiceAssistant.
/// </summary>
public class WhisperInput : MonoBehaviour
{
    private const string ModelFile = "Whisper/ggml-tiny.en.bin";
    private const int RingSeconds = 20;
    private const float MaxSeconds = 15f;
    private const float PreRollSeconds = 0.3f;
    private const float SilenceDb = -50f;

    // Words to expect: the commands and well-known airports (typed here, not read from the flight data).
    private const string Prompt =
        "Voice commands: help, clear, stop, show, where is, route from, connect, filter cargo, open the dashboard, " +
        "start tour, go to centre, play timeline, show clusters, map view. Airports: Istanbul, Sabiha Gokcen, Ankara, " +
        "Izmir, Antalya, London, Heathrow, Gatwick, Paris, Charles de Gaulle, Orly, Marseille, Toulouse, Nice, Lyon, " +
        "Frankfurt, Munich, Berlin, Amsterdam, Brussels, Madrid, Barcelona, Lisbon, Porto, Rome, Milan, Venice, Zurich, " +
        "Geneva, Vienna, Copenhagen, Oslo, Stockholm, Helsinki, Reykjavik, Warsaw, Krakow, Gdansk, Prague, Budapest, " +
        "Athens, Thessaloniki, Dublin, Manchester.";

    /// <summary>Part of the device's name; empty = the headset microphone, else the first one.</summary>
    public string microphoneName = "";

    /// <summary>The words, or null and what went wrong.</summary>
    public event Action<string, string> Heard;

    /// <summary>A press is in progress (the button is down).</summary>
    public bool Recording => recording;

    /// <summary>The model or the library cannot be used: the other voice paths take over.</summary>
    public bool Failed { get; private set; }

    private WhisperWrapper model;
    private WhisperParams parameters;
    private AudioClip mic;
    private string device;
    private int skip;          // devices passed over because they were silent
    private int start;         // ring position where this press began
    private float pressedAt;
    private bool recording;
    private int turn;          // a new press makes the older result worthless

    private async void Start()
    {
        try
        {
            LogUtils.Level = LogLevel.Warning; // the package would print what was said
            WhisperContextParams context = WhisperContextParams.GetDefaultParams();
            context.UseGpu = false; // the same on PC and headset, and the GPU is busy rendering
            parameters = WhisperParams.GetDefaultParams();
            parameters.Language = "en";
            parameters.InitialPrompt = Prompt;
            parameters.NoContext = true;
            parameters.SingleSegment = true;
            parameters.ThreadsCount = Mathf.Clamp(SystemInfo.processorCount / 2, 2, 4);
            float began = Time.realtimeSinceStartup;
            model = await WhisperWrapper.InitFromFileAsync(Application.streamingAssetsPath + "/" + ModelFile, context);
            if (model == null) Fail("the model could not be loaded");
            else Debug.Log($"WhisperInput: model ready in {Time.realtimeSinceStartup - began:F1} s.");
        }
        catch (Exception ex)
        {
            Fail(ex.GetType().Name + ": " + ex.Message);
        }
    }

    private void Fail(string why)
    {
        Failed = true;
        CloseMic();
        Debug.LogWarning($"WhisperInput: not available ({why}); using the other voice input.");
    }

    private void Update()
    {
        if (!Failed && model != null && mic == null) OpenMic();
        if (recording && Time.realtimeSinceStartup - pressedAt > MaxSeconds) EndPress();
    }

    private void OnDisable()
    {
        recording = false;
        turn++;
        CloseMic();
    }

    private void OpenMic()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!Permission.HasUserAuthorizedPermission(Permission.Microphone))
        {
            if (!permissionAsked) Permission.RequestUserPermission(Permission.Microphone);
            permissionAsked = true;
            return;
        }
#endif
        string[] all = Microphone.devices;
        if (all.Length == 0) return;
        int first = Array.FindIndex(all, d => !string.IsNullOrEmpty(microphoneName)
            ? d.IndexOf(microphoneName, StringComparison.OrdinalIgnoreCase) >= 0
            : d.IndexOf("headset", StringComparison.OrdinalIgnoreCase) >= 0);
        device = all[(Mathf.Max(0, first) + skip) % all.Length];
        Microphone.GetDeviceCaps(device, out int min, out int max);
        mic = Microphone.Start(device, true, RingSeconds, max > 0 ? Mathf.Clamp(16000, min, max) : 16000);
        if (mic != null) Debug.Log($"WhisperInput: microphone '{device}' at {mic.frequency} Hz.");
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    private bool permissionAsked;
#endif

    private void CloseMic()
    {
        if (mic == null) return;
        Microphone.End(device);
        Destroy(mic);
        mic = null;
    }

    /// <summary>The button went down. Returns null when listening, else why not.</summary>
    public string BeginPress()
    {
        if (model == null) return "The speech model is still loading. Try again in a moment.";
        if (mic == null) return "No microphone.";
        turn++;
        int back = Mathf.RoundToInt(PreRollSeconds * mic.frequency);
        start = (Microphone.GetPosition(device) - back + mic.samples) % mic.samples;
        pressedAt = Time.realtimeSinceStartup;
        recording = true;
        return null;
    }

    /// <summary>The button went up: the words arrive later through Heard.</summary>
    public void EndPress()
    {
        if (!recording || mic == null) return;
        recording = false;
        int length = (Microphone.GetPosition(device) - start + mic.samples) % mic.samples;
        if (length < mic.frequency / 5)
        {
            Heard?.Invoke(null, "Hold the button while you talk.");
            return;
        }
        var samples = new float[length * mic.channels];
        mic.GetData(samples, start); // wraps around the ring
        AudioClip said = AudioClip.Create("Said", length, mic.channels, mic.frequency, false);
        said.SetData(samples, 0);
        Recognise(said);
    }

    private async void Recognise(AudioClip said)
    {
        int mine = turn;
        var samples = new float[said.samples * said.channels];
        said.GetData(samples, 0);
        int rate = said.frequency, channels = said.channels;
        Destroy(said);

        float peak = 0f;
        foreach (float v in samples) peak = Mathf.Max(peak, Mathf.Abs(v));
        float db = peak > 1e-6f ? 20f * Mathf.Log10(peak) : -120f;
        if (db < SilenceDb)
        {
            // Not decoded: Whisper makes up words from silence.
            string was = device;
            Debug.LogWarning($"WhisperInput: '{was}' delivered (almost) silence, peak {db:F0} dB.");
            if (Microphone.devices.Length > 1)
            {
                skip++;
                CloseMic(); // Update opens the next one
            }
            Heard?.Invoke(null, $"No sound from '{was}'. Check the microphone in the system sound settings.");
            return;
        }

        try
        {
            float began = Time.realtimeSinceStartup;
            WhisperResult result = await model.GetTextAsync(samples, rate, channels, parameters);
            if (this == null || mine != turn) return;
            string text = Clean(result?.Result);
            Debug.Log($"WhisperInput: {(float)samples.Length / channels / rate:F1} s of audio (peak {db:F0} dB) " +
                      $"recognised in {Time.realtimeSinceStartup - began:F2} s.");
            Heard?.Invoke(text.Length > 0 ? text : null, text.Length > 0 ? null : "I didn't catch that.");
        }
        catch (Exception ex)
        {
            Fail(ex.GetType().Name + ": " + ex.Message);
            Heard?.Invoke(null, "Speech recognition failed.");
        }
    }

    // Without the sound descriptions ("(water rushing)") and the words Whisper invents for noise.
    private static string Clean(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = Regex.Replace(text, @"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*", " ").Trim();
        return Regex.IsMatch(text, @"^(you|thank you|thanks for watching)?[.!?\s]*$", RegexOptions.IgnoreCase) ? "" : text;
    }
}
