using System;
using UnityEngine;

/// <summary>
/// Continuously loops two or three pre-recorded clips, crossfading them according to live loudness.
/// It does not pass through the speech waveform or use spectral-band information.
/// </summary>
[CreateAssetMenu(menuName = "Voice/Layered Gated Continuous Playback Filter")]
public sealed class LayeredGatedContinuousPlaybackFilter : VoiceFilter
{
    const int BlendTableSize = 128;

    [SerializeField, Tooltip("Assign two or three clips, ordered from softest to loudest.")]
    AudioClip[] layersLowToHigh;
    [SerializeField, Tooltip("Level each clip before playback to reduce its internal volume swings.")]
    bool levelSamples;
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
    [SerializeField, Range(1f, 30f), Tooltip("Scales live loudness across the soft-to-loud layers.")]
    float loudnessSensitivity = 6f;
    [SerializeField, Range(50f, 300f), Tooltip("Smooths layer transitions to prevent rapid switching.")]
    float layerBlendSmoothingMs = 120f;
    [SerializeField, Range(0f, 2f), Tooltip("Overall output level; start low and tune by listening.")]
    float outputGain = 0.35f;
    [SerializeField, Range(0f, 150f), Tooltip("Overlap at the end and start of each sample loop.")]
    float loopCrossfadeMs = 70f;

    [NonSerialized] LoopingSamplePlayer[] m_Players;
    [NonSerialized] float[] m_LayerGains;
    [NonSerialized] float[] m_CrossfadeOut;
    [NonSerialized] float[] m_CrossfadeIn;
    [NonSerialized] EnvelopeFollower m_Envelope;
    [NonSerialized] VoiceGate m_Gate;
    [NonSerialized] float m_GateMix;
    [NonSerialized] float m_AttackStep;
    [NonSerialized] float m_ReleaseStep;
    [NonSerialized] float m_LayerBlendCoefficient;

    /// <summary>Loads the ordered clips and prepares the gate and crossfade curves.</summary>
    public override void Initialize(int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (layersLowToHigh == null || layersLowToHigh.Length < 2 || layersLowToHigh.Length > 3)
            throw new InvalidOperationException("Assign two or three audio layers, ordered from softest to loudest.");

        m_Players = new LoopingSamplePlayer[layersLowToHigh.Length];
        m_LayerGains = new float[layersLowToHigh.Length];
        var crossfadeSamples = (int)(sampleRate * loopCrossfadeMs * 0.001f);
        for (var index = 0; index < layersLowToHigh.Length; index++)
        {
            var samples = VoiceClipUtility.LoadNormalizedClip(layersLowToHigh[index], sampleRate);
            if (samples == null)
                throw new InvalidOperationException($"Layer {index + 1} must be a readable, non-silent audio clip.");
            if (levelSamples)
                VoiceClipUtility.Level(samples, sampleRate);

            m_Players[index] = new LoopingSamplePlayer();
            m_Players[index].Initialize(samples, crossfadeSamples);
        }

        m_CrossfadeOut = new float[BlendTableSize];
        m_CrossfadeIn = new float[BlendTableSize];
        for (var index = 0; index < BlendTableSize; index++)
        {
            var phase = index / (float)(BlendTableSize - 1) * (float)(Math.PI * 0.5d);
            m_CrossfadeOut[index] = (float)Math.Cos(phase);
            m_CrossfadeIn[index] = (float)Math.Sin(phase);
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
        m_GateMix = 0f;
        m_AttackStep = 1f / Math.Max(1, (int)(sampleRate * 0.02f));
        m_ReleaseStep = 1f / Math.Max(1, (int)(sampleRate * 0.12f));
        m_LayerBlendCoefficient = 1f - VoiceGate.GetCoefficient(sampleRate, layerBlendSmoothingMs);
    }

    /// <summary>Uses speech loudness to select adjacent sample layers without preserving its phonemes.</summary>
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
            var envelope = m_Envelope.Process(GetMonoInput(data, offset, channels));
            var isOpen = m_Gate.Process(envelope);
            UpdateGateMix(isOpen ? 1f : 0f);
            UpdateLayerGains(Math.Min(1f, envelope * loudnessSensitivity));

            var output = 0f;
            if (m_GateMix > 0.001f)
            {
                for (var layer = 0; layer < m_Players.Length; layer++)
                    output += m_Players[layer].Process(1f) * m_LayerGains[layer];
            }

            output = (float)Math.Tanh(output * m_GateMix * outputGain);
            for (var channel = 0; channel < channels; channel++)
                data[offset + channel] = output;
        }

        for (var index = frameCount * channels; index < data.Length; index++)
            data[index] = 0f;
    }

    void UpdateLayerGains(float loudness)
    {
        var position = loudness * (m_LayerGains.Length - 1);
        var lowerLayer = (int)position;
        var upperLayer = Math.Min(lowerLayer + 1, m_LayerGains.Length - 1);
        var fraction = position - lowerLayer;
        var tablePosition = fraction * (BlendTableSize - 1);
        var tableIndex = (int)tablePosition;
        var nextTableIndex = Math.Min(tableIndex + 1, BlendTableSize - 1);
        var tableFraction = tablePosition - tableIndex;
        var lowerGain = Lerp(m_CrossfadeOut[tableIndex], m_CrossfadeOut[nextTableIndex], tableFraction);
        var upperGain = Lerp(m_CrossfadeIn[tableIndex], m_CrossfadeIn[nextTableIndex], tableFraction);

        for (var layer = 0; layer < m_LayerGains.Length; layer++)
        {
            var target = layer == lowerLayer ? lowerGain : layer == upperLayer ? upperGain : 0f;
            m_LayerGains[layer] += (target - m_LayerGains[layer]) * m_LayerBlendCoefficient;
        }
    }

    void UpdateGateMix(float target)
    {
        if (target > m_GateMix)
            m_GateMix = Math.Min(target, m_GateMix + m_AttackStep);
        else if (target < m_GateMix)
            m_GateMix = Math.Max(target, m_GateMix - m_ReleaseStep);
    }

    static float GetMonoInput(float[] data, int offset, int channels)
    {
        var mono = 0f;
        for (var channel = 0; channel < channels; channel++)
            mono += data[offset + channel];
        return mono / channels;
    }

    static float Lerp(float first, float second, float fraction) =>
        first + (second - first) * fraction;
}
