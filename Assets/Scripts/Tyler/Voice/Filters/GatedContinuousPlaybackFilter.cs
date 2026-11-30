using System;
using UnityEngine;

/// <summary>
/// Plays pre recorded baby audio; live speech controls only the gate, loudness, and optional pitch.
/// The speech waveform and its phoneme-shaped spectrum are not passed through.
/// </summary>
[CreateAssetMenu(menuName = "Voice/Gated Continuous Playback Filter")]
public sealed class GatedContinuousPlaybackFilter : VoiceFilter
{
    [SerializeField, Tooltip("Long, nonverbal recordings. Each loops with an equal-power crossfade.")]
    AudioClip[] clips;
    [SerializeField, Tooltip("Level the recordings before playback to reduce their internal volume swings.")]
    bool levelSamples;
    [SerializeField, Tooltip("After a long pause, choose another clip or a random position in the current one.")]
    bool randomizeAfterLongPause;
    [SerializeField, Range(500f, 5000f), Tooltip("Closed-gate pause required before randomizing playback.")]
    float variationPauseMs = 1500f;
    [SerializeField, Range(50f, 400f), Tooltip("Keep the gate open briefly through gaps between words.")]
    float hangoverMs = 200f;
    [SerializeField, Range(0.001f, 0.2f), Tooltip("Minimum envelope required to open the gate.")]
    float gateOpenThreshold = 0.02f;
    [SerializeField, Range(0.001f, 0.1f), Tooltip("Minimum envelope to keep the gate open; keep below the open threshold.")]
    float gateCloseThreshold = 0.01f;
    [SerializeField, Range(1.1f, 8f), Tooltip("Open threshold multiplier for the tracked noise floor.")]
    float noiseFloorOpenRatio = 2.5f;
    [SerializeField, Range(0.5f, 5f), Tooltip("Close threshold multiplier for the noise floor; keep below the open ratio.")]
    float noiseFloorCloseRatio = 1.5f;
    [SerializeField, Range(5f, 50f), Tooltip("How quickly live loudness rises.")]
    float envelopeAttackMs = 15f;
    [SerializeField, Range(50f, 300f), Tooltip("How quickly live loudness falls.")]
    float envelopeReleaseMs = 120f;
    [SerializeField, Range(1f, 30f), Tooltip("Scales live loudness to control sample volume.")]
    float envelopeSensitivity = 6f;
    [SerializeField, Range(0f, 1f), Tooltip("0 disables pitch-follow; higher values make playback rate follow live pitch.")]
    float pitchFollow = 0.15f;
    [SerializeField, Range(70f, 300f), Tooltip("Live pitch that corresponds to normal playback rate.")]
    float referencePitch = 180f;
    [SerializeField, Range(0f, 0.3f), Tooltip("Maximum playback-rate deviation from normal.")]
    float rateClamp = 0.25f;
    [SerializeField, Range(0f, 2f), Tooltip("Overall output level; start low and tune by listening.")]
    float outputGain = 0.35f;
    [SerializeField, Range(0f, 150f), Tooltip("Overlap at the end and start of each sample loop.")]
    float loopCrossfadeMs = 70f;

    [NonSerialized] LoopingSamplePlayer[] m_Players;
    [NonSerialized] EnvelopeFollower m_Envelope;
    [NonSerialized] VoiceGate m_Gate;
    [NonSerialized] PitchTracker m_PitchTracker;
    [NonSerialized] System.Random m_Random;
    [NonSerialized] int m_CurrentClip;
    [NonSerialized] int m_VariationPauseSamples;
    [NonSerialized] int m_ClosedSamples;
    [NonSerialized] bool m_HasOpened;
    [NonSerialized] float m_GateMix;
    [NonSerialized] float m_PlaybackRate;
    [NonSerialized] float m_AttackStep;
    [NonSerialized] float m_ReleaseStep;
    [NonSerialized] float m_RateCoefficient;

    /// <summary>Prepares clip data and analysis state before the audio callback uses them.</summary>
    public override void Initialize(int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));

        var clipSamples = VoiceClipUtility.LoadNormalizedClips(clips, sampleRate);
        if (clipSamples.Length == 0)
            throw new InvalidOperationException($"{nameof(GatedContinuousPlaybackFilter)} requires a readable audio clip.");

        if (levelSamples)
        {
            foreach (var samples in clipSamples)
                VoiceClipUtility.Level(samples, sampleRate);
        }

        m_Random = new System.Random();
        m_CurrentClip = m_Random.Next(clipSamples.Length);
        m_Players = new LoopingSamplePlayer[clipSamples.Length];
        var crossfadeSamples = (int)(sampleRate * loopCrossfadeMs * 0.001f);
        for (var index = 0; index < m_Players.Length; index++)
        {
            m_Players[index] = new LoopingSamplePlayer();
            m_Players[index].Initialize(clipSamples[index], crossfadeSamples);
        }

        m_Envelope = new EnvelopeFollower();
        m_Envelope.Initialize(sampleRate, envelopeAttackMs, envelopeReleaseMs);
        m_Gate = new VoiceGate();
        m_Gate.Initialize(
            sampleRate,
            hangoverMs,
            gateOpenThreshold,
            gateCloseThreshold,
            noiseFloorOpenRatio,
            noiseFloorCloseRatio);
        m_PitchTracker = pitchFollow > 0f ? new PitchTracker() : null;
        m_PitchTracker?.Initialize(sampleRate);

        m_VariationPauseSamples = (int)(sampleRate * variationPauseMs * 0.001f);
        m_ClosedSamples = 0;
        m_HasOpened = false;
        m_GateMix = 0f;
        m_PlaybackRate = 1f;
        m_AttackStep = 1f / Math.Max(1, (int)(sampleRate * 0.02f));
        m_ReleaseStep = 1f / Math.Max(1, (int)(sampleRate * 0.12f));
        m_RateCoefficient = VoiceGate.GetCoefficient(sampleRate, 150f);
    }

    /// <summary>Uses speech only to gate, scale, and optionally pitch-follow unrelated sample audio.</summary>
    public override void Process(float[] data, int channels)
    {
        if (channels <= 0)
        {
            Array.Clear(data, 0, data.Length);
            return;
        }

        var frameCount = data.Length / channels;
        for (var frame = 0; frame < frameCount; frame++)
        {
            var offset = frame * channels;
            var input = GetMonoInput(data, offset, channels);
            var envelope = m_Envelope.Process(input);
            m_PitchTracker?.Push(input);

            var wasOpen = m_Gate.IsOpen;
            var isOpen = m_Gate.Process(envelope);
            if (isOpen && !wasOpen)
                OnGateOpened();

            if (isOpen) m_ClosedSamples = 0;
            else if (m_ClosedSamples < m_VariationPauseSamples) m_ClosedSamples++;

            UpdateGateMix(isOpen ? 1f : 0f);
            UpdatePlaybackRate();

            var output = m_GateMix > 0.001f
                ? m_Players[m_CurrentClip].Process(m_PlaybackRate)
                : 0f;
            var level = Math.Min(1f, envelope * envelopeSensitivity);
            output = (float)Math.Tanh(output * level * m_GateMix * outputGain);
            for (var channel = 0; channel < channels; channel++)
                data[offset + channel] = output;
        }

        for (var index = frameCount * channels; index < data.Length; index++)
            data[index] = 0f;
    }

    void OnGateOpened()
    {
        if (randomizeAfterLongPause && m_HasOpened && m_ClosedSamples >= m_VariationPauseSamples)
        {
            if (m_Players.Length > 1)
            {
                var nextClip = m_Random.Next(m_Players.Length - 1);
                if (nextClip >= m_CurrentClip) nextClip++;
                m_CurrentClip = nextClip;
            }

            m_Players[m_CurrentClip].SeekRandom(m_Random);
        }

        m_HasOpened = true;
    }

    void UpdateGateMix(float target)
    {
        if (target > m_GateMix)
            m_GateMix = Math.Min(target, m_GateMix + m_AttackStep);
        else if (target < m_GateMix)
            m_GateMix = Math.Max(target, m_GateMix - m_ReleaseStep);
    }

    void UpdatePlaybackRate()
    {
        if (m_PitchTracker == null) return;

        var target = m_PlaybackRate;
        var frequency = m_PitchTracker.Frequency;
        if (frequency > 0f && m_PitchTracker.Confidence >= 0.35f)
        {
            target = 1f + pitchFollow * (frequency / referencePitch - 1f);
            target = Math.Max(1f - rateClamp, Math.Min(1f + rateClamp, target));
        }

        m_PlaybackRate += (target - m_PlaybackRate) * (1f - m_RateCoefficient);
    }

    static float GetMonoInput(float[] data, int offset, int channels)
    {
        var mono = 0f;
        for (var channel = 0; channel < channels; channel++)
            mono += data[offset + channel];
        return mono / channels;
    }
}
