using System;
using UnityEngine;

/// <summary>Synthesizes non-phonetic babble from the incoming voice's rhythm and pitch.</summary>
[CreateAssetMenu(menuName = "Voice/Babble Synth Filter")]
public sealed class BabbleSynthFilter : VoiceFilter
{
    [SerializeField, Range(1f, 3f)] float pitchScale = 1.7f;
    [SerializeField, Range(1f, 2f)] float formantScale = 1.3f;
    [SerializeField, Range(10f, 150f)] float glideMs = 40f;
    [SerializeField, Range(50f, 300f)] float vowelSwitchMs = 110f;
    [SerializeField, Range(0f, 1f)] float noiseAmount = 0.25f;
    [SerializeField, Range(0f, 0.2f)] float gateThreshold = 0.015f;
    [SerializeField, Range(0f, 2f)] float outputGain = 0.35f;

    [NonSerialized] EnvelopeFollower m_Envelope;
    [NonSerialized] PitchTracker m_PitchTracker;
    [NonSerialized] Biquad[] m_Formants;
    [NonSerialized] float[] m_FormantCenters;
    [NonSerialized] System.Random m_Random;
    [NonSerialized] int m_SampleRate;
    [NonSerialized] int m_SamplesUntilVowel;
    [NonSerialized] int m_CoefficientCountdown;
    [NonSerialized] int m_CurrentVowel;
    [NonSerialized] float m_Phase;
    [NonSerialized] float m_Gate;
    [NonSerialized] float m_VoicingMix;
    [NonSerialized] float m_PreviousEnvelope;
    [NonSerialized] float m_GlideCoefficient;
    [NonSerialized] float m_VoicingCoefficient;

    /// <summary>Builds resonators and analysis state before audio processing begins.</summary>
    public override void Initialize(int sampleRate)
    {
        if (sampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        }

        m_SampleRate = sampleRate;
        m_Random = new System.Random();
        m_Envelope = new EnvelopeFollower();
        m_Envelope.Initialize(sampleRate);
        m_PitchTracker = new PitchTracker();
        m_PitchTracker.Initialize(sampleRate);
        m_Formants = new Biquad[3];
        m_FormantCenters = new float[3];
        m_GlideCoefficient = (float)Math.Exp(-1d / (sampleRate * Math.Max(0.01f, glideMs) * 0.001d));
        m_VoicingCoefficient = (float)Math.Exp(-1d / (sampleRate * 0.02d));
        m_SamplesUntilVowel = 0;
        m_CoefficientCountdown = 0;
        m_Phase = 0f;
        m_Gate = 0f;
        m_VoicingMix = 0f;
        m_PreviousEnvelope = 0f;
        SetRandomVowel();
        for (var index = 0; index < m_FormantCenters.Length; index++)
        {
            m_FormantCenters[index] = GetFormant(m_CurrentVowel, index) * formantScale;
        }

        UpdateFormantCoefficients();
    }

    /// <summary>Discards the input waveform and writes synthesized formant babble to each channel.</summary>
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
            UpdateVowel(envelope);

            var confidence = m_PitchTracker.Confidence;
            m_VoicingMix += (confidence - m_VoicingMix) * (1f - m_VoicingCoefficient);
            var targetGate = envelope > gateThreshold ? 1f : 0f;
            m_Gate += (targetGate - m_Gate) * 0.0025f;

            if (m_CoefficientCountdown-- <= 0)
            {
                UpdateFormantCoefficients();
                m_CoefficientCountdown = 95;
            }

            var baseFrequency = m_PitchTracker.Frequency > 0f ? m_PitchTracker.Frequency : 150f;
            var jitter = 0.98f + (float)m_Random.NextDouble() * 0.04f;
            var saw = NextPolyBlepSaw(baseFrequency * pitchScale * jitter);
            var noise = (float)(m_Random.NextDouble() * 2d - 1d);
            var source = saw * m_VoicingMix + noise * (1f - m_VoicingMix);
            source += noise * noiseAmount * (1f - m_VoicingMix);

            var resonated = m_Formants[0].Process(source) +
                            m_Formants[1].Process(source) +
                            m_Formants[2].Process(source);
            var compressedEnvelope = envelope / (1f + envelope * 2f);
            var output = SoftClip(resonated * 4f * compressedEnvelope * m_Gate * outputGain);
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

    void UpdateVowel(float envelope)
    {
        var onset = envelope > gateThreshold && m_PreviousEnvelope <= gateThreshold;
        m_PreviousEnvelope = envelope;
        if (onset || m_SamplesUntilVowel <= 0 && m_VoicingMix > 0.3f)
        {
            SetRandomVowel();
        }

        m_SamplesUntilVowel--;
        for (var index = 0; index < m_FormantCenters.Length; index++)
        {
            var target = GetFormant(m_CurrentVowel, index) * formantScale;
            m_FormantCenters[index] = target + (m_FormantCenters[index] - target) * m_GlideCoefficient;
        }
    }

    void SetRandomVowel()
    {
        m_CurrentVowel = m_Random.Next(0, 5);
        var interval = Math.Max(1f, vowelSwitchMs * 0.75f +
                                    (float)m_Random.NextDouble() * vowelSwitchMs * 0.5f);
        m_SamplesUntilVowel = (int)(m_SampleRate * interval * 0.001f);
    }

    void UpdateFormantCoefficients()
    {
        for (var index = 0; index < m_Formants.Length; index++)
        {
            m_Formants[index].SetBandpass(m_SampleRate, m_FormantCenters[index], 7f);
        }
    }

    float NextPolyBlepSaw(float frequency)
    {
        var increment = Math.Min(0.45f, frequency / m_SampleRate);
        var value = 2f * m_Phase - 1f - PolyBlep(m_Phase, increment);
        var shiftedPhase = m_Phase + 0.5f;
        if (shiftedPhase >= 1f) shiftedPhase -= 1f;
        value += PolyBlep(shiftedPhase, increment);
        m_Phase += increment;
        if (m_Phase >= 1f) m_Phase -= 1f;
        return value;
    }

    static float PolyBlep(float phase, float increment)
    {
        if (phase < increment)
        {
            var t = phase / increment;
            return t + t - t * t - 1f;
        }

        if (phase > 1f - increment)
        {
            var t = (phase - 1f) / increment;
            return t * t + t + t + 1f;
        }

        return 0f;
    }

    static float GetFormant(int vowel, int index)
    {
        switch (vowel)
        {
            case 0: return index == 0 ? 800f : index == 1 ? 1200f : 2600f;
            case 1: return index == 0 ? 500f : index == 1 ? 1900f : 2600f;
            case 2: return index == 0 ? 300f : index == 1 ? 2200f : 3000f;
            case 3: return index == 0 ? 500f : index == 1 ? 900f : 2400f;
            default: return index == 0 ? 350f : index == 1 ? 1000f : 2300f;
        }
    }

    static float SoftClip(float value) => (float)Math.Tanh(value);
}
