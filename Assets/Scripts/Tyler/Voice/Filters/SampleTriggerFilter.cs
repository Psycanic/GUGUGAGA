using System;
using UnityEngine;

/// <summary>
/// Plays pre-recorded baby clips at phrase onsets, crossfading to another clip while speech continues.
/// Live loudness and optional pitch affect the samples, not the original speech waveform.
/// </summary>
[CreateAssetMenu(menuName = "Voice/Sample Trigger Filter")]
public sealed class SampleTriggerFilter : VoiceFilter
{
    [SerializeField, Tooltip("Short, varied nonverbal sounds; one is chosen for each phrase.")]
    AudioClip[] clips;
    [SerializeField, Range(1, 8), Tooltip("Maximum number of overlapping sample playbacks.")]
    int maxVoices = 5;
    [SerializeField, Range(100f, 1200f), Tooltip("Minimum time between sample triggers.")]
    float minRetriggerMs = 500f;
    [SerializeField, Range(0f, 1f), Tooltip("How strongly live pitch changes sample playback rate; 0 disables it.")]
    float pitchTrackAmount = 0.5f;
    [SerializeField, Range(100f, 2000f), Tooltip("Silence duration before active samples begin fading out.")]
    float cutAfterMs = 800f;
    [SerializeField, Range(0.001f, 0.2f), Tooltip("Minimum envelope required to open the phrase gate.")]
    float onsetThreshold = 0.025f;
    [SerializeField, Range(0.001f, 0.1f), Tooltip("Minimum envelope to keep the gate open; keep below the open threshold.")]
    float gateCloseThreshold = 0.012f;
    [SerializeField, Range(1.1f, 8f), Tooltip("Open threshold multiplier for the tracked noise floor.")]
    float noiseFloorOpenRatio = 2.5f;
    [SerializeField, Range(0.5f, 5f), Tooltip("Close threshold multiplier for the noise floor; keep below the open ratio.")]
    float noiseFloorCloseRatio = 1.5f;
    [SerializeField, Range(50f, 400f), Tooltip("Keep the gate open briefly through gaps between words.")]
    float hangoverMs = 220f;
    [SerializeField, Range(30f, 300f), Tooltip("Crossfade duration between clips and when a new phrase starts.")]
    float retriggerFadeMs = 120f;
    [SerializeField, Range(0f, 2f), Tooltip("Overall output level; start low and tune by listening.")]
    float outputGain = 0.4f;

    [NonSerialized] float[][] m_ClipSamples;
    [NonSerialized] Voice[] m_Voices;
    [NonSerialized] EnvelopeFollower m_Envelope;
    [NonSerialized] VoiceGate m_Gate;
    [NonSerialized] PitchTracker m_PitchTracker;
    [NonSerialized] System.Random m_Random;
    [NonSerialized] int m_RefractorySamples;
    [NonSerialized] int m_CutAfterSamples;
    [NonSerialized] int m_FadeSamples;
    [NonSerialized] int m_RetriggerFadeSamples;
    [NonSerialized] int m_SamplesSinceTrigger;
    [NonSerialized] int m_SilenceSamples;
    [NonSerialized] int m_LastClipIndex = -1;
    [NonSerialized] long m_VoiceAge;
    [NonSerialized] float m_LoudnessGain;

    struct Voice
    {
        public bool Active;
        public bool FadingOut;
        public int ClipIndex;
        public float Position;
        public float Step;
        public float Gain;
        public int FadeInElapsed;
        public int FadeInTotal;
        public int FadeOutRemaining;
        public int FadeOutTotal;
        public long Age;
    }

    /// <summary>Loads, downmixes, resamples, trims, and normalizes clips on Unity's main thread.</summary>
    public override void Initialize(int sampleRate)
    {
        if (sampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        }

        m_Random = new System.Random();
        m_Envelope = new EnvelopeFollower();
        m_Envelope.Initialize(sampleRate);
        m_PitchTracker = new PitchTracker();
        m_PitchTracker.Initialize(sampleRate);
        m_Gate = new VoiceGate();
        m_Gate.Initialize(
            sampleRate,
            hangoverMs,
            onsetThreshold,
            gateCloseThreshold,
            noiseFloorOpenRatio,
            noiseFloorCloseRatio);
        m_RefractorySamples = (int)(sampleRate * minRetriggerMs * 0.001f);
        m_CutAfterSamples = (int)(sampleRate * cutAfterMs * 0.001f);
        m_FadeSamples = Math.Max(1, (int)(sampleRate * 0.08f));
        m_RetriggerFadeSamples = Math.Max(1, (int)(sampleRate * retriggerFadeMs * 0.001f));
        m_SamplesSinceTrigger = m_RefractorySamples;
        m_SilenceSamples = 0;
        m_LastClipIndex = -1;
        m_VoiceAge = 0;
        m_LoudnessGain = 0f;
        m_Voices = new Voice[Math.Max(1, maxVoices)];
        m_ClipSamples = VoiceClipUtility.LoadNormalizedClips(clips, sampleRate);

        if (m_ClipSamples.Length == 0)
        {
            Debug.LogWarning($"{nameof(SampleTriggerFilter)} has no readable, non-silent clips.");
        }
    }

    /// <summary>Detects phrase onsets and writes only the selected sound samples.</summary>
    public override void Process(float[] data, int channels)
    {
        if (channels <= 0)
        {
            Array.Clear(data, 0, data.Length);
            return;
        }

        var frameCount = data.Length / channels;
        var envelope = 0f;
        for (var frame = 0; frame < frameCount; frame++)
        {
            var offset = frame * channels;
            var mono = 0f;
            for (var channel = 0; channel < channels; channel++)
            {
                mono += data[offset + channel];
            }

            mono /= channels;
            envelope = m_Envelope.Process(mono);
            m_PitchTracker.Push(mono);
            var wasOpen = m_Gate.IsOpen;
            var isOpen = m_Gate.Process(envelope);

            if (m_SamplesSinceTrigger < m_RefractorySamples)
            {
                m_SamplesSinceTrigger++;
            }
            m_SilenceSamples = isOpen ? 0 : Math.Min(m_CutAfterSamples, m_SilenceSamples + 1);
            var targetGain = Math.Max(0.15f, Math.Min(1.5f, envelope / Math.Max(0.01f, onsetThreshold * 2f)));
            m_LoudnessGain += (targetGain - m_LoudnessGain) * 0.01f;

            var phraseStarted = isOpen && !wasOpen;
            var clipNearEnd = isOpen && wasOpen && IsCurrentClipNearEnd();
            if ((phraseStarted || clipNearEnd)
                && m_SamplesSinceTrigger >= m_RefractorySamples
                && m_ClipSamples.Length > 0)
            {
                m_SamplesSinceTrigger = 0;
                StartVoice();
            }

            var cut = m_SilenceSamples >= m_CutAfterSamples;
            var output = 0f;
            for (var voiceIndex = 0; voiceIndex < m_Voices.Length; voiceIndex++)
            {
                output += ProcessVoice(ref m_Voices[voiceIndex], cut);
            }

            output = (float)Math.Tanh(output * outputGain);
            for (var channel = 0; channel < channels; channel++)
            {
                data[offset + channel] = output;
            }
        }

        for (var index = frameCount * channels; index < data.Length; index++)
        {
            data[index] = 0f;
        }
    }

    void StartVoice()
    {
        for (var index = 0; index < m_Voices.Length; index++)
        {
            if (!m_Voices[index].Active || m_Voices[index].FadingOut) continue;

            m_Voices[index].FadingOut = true;
            m_Voices[index].FadeOutRemaining = m_RetriggerFadeSamples;
            m_Voices[index].FadeOutTotal = m_RetriggerFadeSamples;
        }

        var slot = -1;
        for (var index = 0; index < m_Voices.Length; index++)
        {
            if (!m_Voices[index].Active)
            {
                slot = index;
                break;
            }

            if (slot < 0 || m_Voices[index].Age < m_Voices[slot].Age)
            {
                slot = index;
            }
        }

        var clipIndex = m_Random.Next(m_ClipSamples.Length);
        if (m_ClipSamples.Length > 1 && clipIndex == m_LastClipIndex)
        {
            clipIndex = (clipIndex + 1 + m_Random.Next(m_ClipSamples.Length - 1)) % m_ClipSamples.Length;
        }

        m_LastClipIndex = clipIndex;
        var pitchRatio = m_PitchTracker.Confidence > 0.25f
            ? m_PitchTracker.Frequency / 220f
            : 1f;
        pitchRatio = Math.Max(0.65f, Math.Min(1.8f, pitchRatio));
        pitchRatio = 1f + (pitchRatio - 1f) * pitchTrackAmount;
        pitchRatio *= 0.97f + (float)m_Random.NextDouble() * 0.06f;

        m_Voices[slot] = new Voice
        {
            Active = true,
            ClipIndex = clipIndex,
            Position = 0f,
            Step = pitchRatio,
            Gain = 1f,
            FadeInElapsed = 0,
            FadeInTotal = m_RetriggerFadeSamples,
            FadeOutRemaining = 0,
            FadeOutTotal = 0,
            Age = ++m_VoiceAge
        };
    }

    // Starts another clip within one fade window of the active clip ending.
    bool IsCurrentClipNearEnd()
    {
        var hasPlayingVoice = false;
        for (var index = 0; index < m_Voices.Length; index++)
        {
            var voice = m_Voices[index];
            if (!voice.Active || voice.FadingOut) continue;

            hasPlayingVoice = true;
            var samplesRemaining = m_ClipSamples[voice.ClipIndex].Length - voice.Position;
            var outputFramesRemaining = samplesRemaining / voice.Step;
            if (outputFramesRemaining <= m_RetriggerFadeSamples)
            {
                return true;
            }
        }

        return !hasPlayingVoice;
    }

    float ProcessVoice(ref Voice voice, bool cut)
    {
        if (!voice.Active)
        {
            return 0f;
        }

        if (cut && !voice.FadingOut)
        {
            voice.FadingOut = true;
            voice.FadeOutRemaining = m_FadeSamples;
            voice.FadeOutTotal = m_FadeSamples;
        }

        var samples = m_ClipSamples[voice.ClipIndex];
        var index = (int)voice.Position;
        if (index >= samples.Length)
        {
            voice.Active = false;
            return 0f;
        }

        var next = Math.Min(index + 1, samples.Length - 1);
        var fraction = voice.Position - index;
        var sample = samples[index] + (samples[next] - samples[index]) * fraction;
        var fadeIn = Math.Min(1f, voice.FadeInElapsed / (float)voice.FadeInTotal);
        voice.FadeInElapsed++;
        var fadeOut = voice.FadingOut ? voice.FadeOutRemaining / (float)voice.FadeOutTotal : 1f;
        voice.Position += voice.Step;
        if (voice.FadingOut && --voice.FadeOutRemaining <= 0)
        {
            voice.Active = false;
        }

        return sample * voice.Gain * m_LoudnessGain * fadeIn * fadeOut;
    }
}
