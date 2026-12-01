using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>Shared audio-analysis, gating, clip-preparation, and playback helpers for voice filters.</summary>
internal sealed class EnvelopeFollower
{
    float m_Attack;
    float m_Release;
    float m_Value;

    public float Value => m_Value;

    /// <summary>Configures a fast attack and slower release for speech dynamics.</summary>
    public void Initialize(int sampleRate, float attackMs = 5f, float releaseMs = 60f)
    {
        m_Attack = (float)Math.Exp(-1d / (sampleRate * attackMs * 0.001d));
        m_Release = (float)Math.Exp(-1d / (sampleRate * releaseMs * 0.001d));
        m_Value = 0f;
    }

    public float Process(float sample)
    {
        var magnitude = Math.Abs(sample);
        var coefficient = magnitude > m_Value ? m_Attack : m_Release;
        m_Value = coefficient * m_Value + (1f - coefficient) * magnitude;
        return m_Value;
    }
}

/// <summary>Noise-relative speech gate with separate open/close levels and a sample-count hangover.</summary>
internal sealed class VoiceGate
{
    float m_MinimumOpenThreshold;
    float m_MinimumCloseThreshold;
    float m_OpenNoiseRatio;
    float m_CloseNoiseRatio;
    float m_NoiseRiseCoefficient;
    float m_NoiseFallCoefficient;
    float m_NoiseFloor;
    int m_HangoverSamples;
    int m_HangoverRemaining;

    public bool IsOpen { get; private set; }

    public void Initialize(
        int sampleRate,
        float hangoverMs,
        float minimumOpenThreshold,
        float minimumCloseThreshold,
        float openNoiseRatio = 2.5f,
        float closeNoiseRatio = 1.5f,
        float noiseFloorRiseMs = 1800f,
        float noiseFloorFallMs = 300f)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (hangoverMs < 0f) throw new ArgumentOutOfRangeException(nameof(hangoverMs));
        if (minimumOpenThreshold <= minimumCloseThreshold || minimumCloseThreshold < 0f)
            throw new ArgumentOutOfRangeException(nameof(minimumOpenThreshold));
        if (openNoiseRatio <= closeNoiseRatio || closeNoiseRatio <= 0f)
            throw new ArgumentOutOfRangeException(nameof(openNoiseRatio));
        if (noiseFloorRiseMs <= 0f) throw new ArgumentOutOfRangeException(nameof(noiseFloorRiseMs));
        if (noiseFloorFallMs <= 0f) throw new ArgumentOutOfRangeException(nameof(noiseFloorFallMs));

        m_MinimumOpenThreshold = minimumOpenThreshold;
        m_MinimumCloseThreshold = minimumCloseThreshold;
        m_OpenNoiseRatio = openNoiseRatio;
        m_CloseNoiseRatio = closeNoiseRatio;
        m_NoiseRiseCoefficient = GetCoefficient(sampleRate, noiseFloorRiseMs);
        m_NoiseFallCoefficient = GetCoefficient(sampleRate, noiseFloorFallMs);
        m_NoiseFloor = minimumCloseThreshold / closeNoiseRatio;
        m_HangoverSamples = (int)(sampleRate * hangoverMs * 0.001f);
        m_HangoverRemaining = 0;
        IsOpen = false;
    }

    public bool Process(float envelope)
    {
        if (IsOpen)
        {
            if (envelope >= GetCloseThreshold())
            {
                m_HangoverRemaining = m_HangoverSamples;
                return true;
            }

            if (m_HangoverRemaining > 0)
            {
                m_HangoverRemaining--;
                return true;
            }

            IsOpen = false;
        }

        if (envelope >= GetOpenThreshold())
        {
            IsOpen = true;
            m_HangoverRemaining = m_HangoverSamples;
            return true;
        }

        var coefficient = envelope > m_NoiseFloor
            ? m_NoiseRiseCoefficient
            : m_NoiseFallCoefficient;
        m_NoiseFloor = coefficient * m_NoiseFloor + (1f - coefficient) * envelope;
        return false;
    }

    float GetOpenThreshold() => Math.Max(m_MinimumOpenThreshold, m_NoiseFloor * m_OpenNoiseRatio);

    float GetCloseThreshold() => Math.Max(m_MinimumCloseThreshold, m_NoiseFloor * m_CloseNoiseRatio);

    internal static float GetCoefficient(int sampleRate, float timeMs) =>
        (float)Math.Exp(-1d / (sampleRate * timeMs * 0.001d));
}

/// <summary>Loads clips into normalized mono buffers before audio-thread processing begins.</summary>
internal static class VoiceClipUtility
{
    const float TrimThreshold = 0.004f;
    const float NormalizedPeak = 0.9f;

    public static float[][] LoadNormalizedClips(AudioClip[] clips, int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (clips == null) return Array.Empty<float[]>();

        var loadedClips = new List<float[]>(clips.Length);
        foreach (var clip in clips)
        {
            var samples = LoadNormalizedClip(clip, sampleRate);
            if (samples != null) loadedClips.Add(samples);
        }

        return loadedClips.ToArray();
    }

    public static float[] LoadNormalizedClip(AudioClip clip, int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (clip == null || clip.samples <= 0 || clip.channels <= 0 || clip.frequency <= 0)
            return null;

        var interleaved = new float[clip.samples * clip.channels];
        if (!clip.GetData(interleaved, 0))
        {
            Debug.LogWarning($"Could not read clip '{clip.name}'. Import it as Decompress On Load.");
            return null;
        }

        var first = 0;
        var last = clip.samples - 1;
        while (first <= last && Math.Abs(DownmixFrame(interleaved, first, clip.channels)) < TrimThreshold)
            first++;
        while (last >= first && Math.Abs(DownmixFrame(interleaved, last, clip.channels)) < TrimThreshold)
            last--;
        if (first > last) return null;

        var sourceFrames = last - first + 1;
        var outputLength = Math.Max(1, (int)Math.Ceiling(sourceFrames * (double)sampleRate / clip.frequency));
        var samples = new float[outputLength];
        var sourceStep = clip.frequency / (double)sampleRate;
        var peak = 0f;
        for (var index = 0; index < samples.Length; index++)
        {
            var sourcePosition = Math.Min(last, first + index * sourceStep);
            var frame0 = (int)sourcePosition;
            var frame1 = Math.Min(last, frame0 + 1);
            var fraction = (float)(sourcePosition - frame0);
            var sample0 = DownmixFrame(interleaved, frame0, clip.channels);
            var sample1 = DownmixFrame(interleaved, frame1, clip.channels);
            samples[index] = sample0 + (sample1 - sample0) * fraction;
            peak = Math.Max(peak, Math.Abs(samples[index]));
        }

        if (peak <= 1e-6f) return null;

        var normalization = NormalizedPeak / peak;
        for (var index = 0; index < samples.Length; index++)
            samples[index] *= normalization;
        return samples;
    }

    public static void Level(float[] samples, int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));

        var envelope = new EnvelopeFollower();
        envelope.Initialize(sampleRate, 80f, 400f);
        var peak = 0f;
        for (var index = 0; index < samples.Length; index++)
        {
            var gain = Math.Min(3f, 0.18f / Math.Max(0.06f, envelope.Process(samples[index])));
            samples[index] *= gain;
            peak = Math.Max(peak, Math.Abs(samples[index]));
        }

        if (peak <= 1e-6f) return;
        var normalization = NormalizedPeak / peak;
        for (var index = 0; index < samples.Length; index++)
            samples[index] *= normalization;
    }

    static float DownmixFrame(float[] interleaved, int frame, int channels)
    {
        var offset = frame * channels;
        var mono = 0f;
        for (var channel = 0; channel < channels; channel++)
            mono += interleaved[offset + channel];
        return mono / channels;
    }
}

/// <summary>Interpolated looping sample player with a precomputed equal-power loop crossfade.</summary>
internal sealed class LoopingSamplePlayer
{
    float[] m_Samples;
    float[] m_TailGains;
    float[] m_HeadGains;
    float m_Position;
    int m_CrossfadeSamples;

    public void Initialize(float[] samples, int crossfadeSamples)
    {
        if (samples == null || samples.Length == 0)
            throw new ArgumentException("A looping sample must contain audio.", nameof(samples));

        m_Samples = samples;
        m_CrossfadeSamples = Math.Min(Math.Max(0, crossfadeSamples), samples.Length / 2);
        if (m_CrossfadeSamples < 2)
        {
            m_CrossfadeSamples = 0;
            m_TailGains = Array.Empty<float>();
            m_HeadGains = Array.Empty<float>();
            return;
        }

        m_TailGains = new float[m_CrossfadeSamples];
        m_HeadGains = new float[m_CrossfadeSamples];
        for (var index = 0; index < m_CrossfadeSamples; index++)
        {
            var phase = index / (float)(m_CrossfadeSamples - 1) * (float)(Math.PI * 0.5d);
            m_TailGains[index] = (float)Math.Cos(phase);
            m_HeadGains[index] = (float)Math.Sin(phase);
        }
    }

    public float Process(float rate)
    {
        var sample = ReadInterpolated(m_Position);
        var crossfadeStart = m_Samples.Length - m_CrossfadeSamples;
        if (m_CrossfadeSamples > 0 && m_Position >= crossfadeStart)
        {
            var crossfadePosition = m_Position - crossfadeStart;
            var gainIndex = Math.Min((int)crossfadePosition, m_CrossfadeSamples - 1);
            sample = sample * m_TailGains[gainIndex] +
                     ReadInterpolated(crossfadePosition) * m_HeadGains[gainIndex];
        }

        m_Position += rate;
        if (m_Position >= m_Samples.Length)
        {
            var loopLength = m_Samples.Length - m_CrossfadeSamples;
            m_Position = m_CrossfadeSamples + (m_Position - m_Samples.Length) % loopLength;
        }

        return sample;
    }

    public void SeekRandom(System.Random random)
    {
        var availableStartPositions = Math.Max(1, m_Samples.Length - m_CrossfadeSamples);
        m_Position = random.Next(availableStartPositions);
    }

    float ReadInterpolated(float position)
    {
        var index = (int)position;
        var next = Math.Min(index + 1, m_Samples.Length - 1);
        var fraction = position - index;
        return m_Samples[index] + (m_Samples[next] - m_Samples[index]) * fraction;
    }
}

/// <summary>Tracks voiced pitch with a decimated YIN difference function and holds weak frames.</summary>
internal sealed class PitchTracker
{
    const int WindowSize = 512;
    const int WindowMask = WindowSize - 1;
    const int HopSize = 128;
    const float MinFrequency = 70f;
    const float MaxFrequency = 500f;

    readonly float[] m_Window = new float[WindowSize];
    readonly float[] m_Differences = new float[WindowSize];

    int m_SampleRate;
    int m_WriteIndex;
    int m_Filled;
    int m_HopCount;
    bool m_DecimationPhase;
    float m_Frequency;
    float m_Confidence;

    public float Frequency => m_Frequency;
    public float Confidence => m_Confidence;

    /// <summary>Resets the fixed-size analysis window for the output sample rate.</summary>
    public void Initialize(int sampleRate)
    {
        m_SampleRate = sampleRate / 2;
        m_WriteIndex = 0;
        m_Filled = 0;
        m_HopCount = 0;
        m_DecimationPhase = false;
        m_Frequency = 0f;
        m_Confidence = 0f;
        Array.Clear(m_Window, 0, m_Window.Length);
        Array.Clear(m_Differences, 0, m_Differences.Length);
    }

    /// <summary>Feeds one original-rate mono sample; returns true when a pitch frame updates.</summary>
    public bool Push(float sample)
    {
        m_DecimationPhase = !m_DecimationPhase;
        if (m_DecimationPhase)
        {
            return false;
        }

        m_Window[m_WriteIndex] = sample;
        m_WriteIndex = (m_WriteIndex + 1) & WindowMask;
        if (m_Filled < WindowSize)
        {
            m_Filled++;
        }

        if (++m_HopCount < HopSize || m_Filled < WindowSize)
        {
            return false;
        }

        m_HopCount = 0;
        AnalyzeFrame();
        return true;
    }

    void AnalyzeFrame()
    {
        var minLag = Math.Max(2, (int)(m_SampleRate / MaxFrequency));
        var maxLag = Math.Min(WindowSize - 1, (int)(m_SampleRate / MinFrequency));
        var comparisons = WindowSize - maxLag;
        var cumulativeDifference = 0f;
        var selectedLag = -1;
        var selectedValue = 1f;

        for (var lag = 1; lag <= maxLag; lag++)
        {
            var difference = 0f;
            for (var i = 0; i < comparisons; i++)
            {
                var first = m_Window[(m_WriteIndex + i) & WindowMask];
                var second = m_Window[(m_WriteIndex + i + lag) & WindowMask];
                var delta = first - second;
                difference += delta * delta;
            }

            m_Differences[lag] = difference;
            cumulativeDifference += difference;
        }

        cumulativeDifference = 0f;
        for (var lag = 1; lag <= maxLag; lag++)
        {
            cumulativeDifference += m_Differences[lag];
            if (lag < minLag || cumulativeDifference <= 1e-12f)
            {
                m_Differences[lag] = 1f;
                continue;
            }

            m_Differences[lag] = m_Differences[lag] * lag / cumulativeDifference;
        }

        for (var lag = minLag; lag <= maxLag; lag++)
        {
            var normalizedDifference = m_Differences[lag];
            if (normalizedDifference < selectedValue)
            {
                selectedValue = normalizedDifference;
                selectedLag = lag;
            }

            if (normalizedDifference < 0.15f &&
                normalizedDifference <= m_Differences[lag - 1] &&
                (lag == maxLag || normalizedDifference <= m_Differences[lag + 1]))
            {
                selectedLag = lag;
                selectedValue = normalizedDifference;
                break;
            }
        }

        var confidence = selectedLag < 0 ? 0f : Math.Max(0f, 1f - selectedValue);
        m_Confidence += (confidence - m_Confidence) * 0.35f;
        if (selectedLag < 0 || confidence < 0.55f)
        {
            return;
        }

        var refinedLag = (float)selectedLag;
        if (selectedLag > 1 && selectedLag < maxLag)
        {
            var previous = m_Differences[selectedLag - 1];
            var current = m_Differences[selectedLag];
            var next = m_Differences[selectedLag + 1];
            var denominator = previous - 2f * current + next;
            if (Math.Abs(denominator) > 1e-12f)
            {
                refinedLag += 0.5f * (previous - next) / denominator;
            }
        }

        var frequency = m_SampleRate / refinedLag;
        if (m_Frequency > 0f && (frequency < m_Frequency * 0.5f || frequency > m_Frequency * 2f))
        {
            return;
        }

        m_Frequency = m_Frequency == 0f ? frequency : m_Frequency + (frequency - m_Frequency) * 0.25f;
    }
}

/// <summary>State-variable band-pass biquad used as a formant resonator.</summary>
internal struct Biquad
{
    float m_B0;
    float m_B1;
    float m_B2;
    float m_A1;
    float m_A2;
    float m_Z1;
    float m_Z2;

    public void SetBandpass(float sampleRate, float frequency, float q)
    {
        frequency = Math.Max(30f, Math.Min(sampleRate * 0.45f, frequency));
        var omega = 2d * Math.PI * frequency / sampleRate;
        var alpha = Math.Sin(omega) / (2d * q);
        var scale = 1d / (1d + alpha);
        m_B0 = (float)(alpha * scale);
        m_B1 = 0f;
        m_B2 = -m_B0;
        m_A1 = (float)(-2d * Math.Cos(omega) * scale);
        m_A2 = (float)((1d - alpha) * scale);
    }

    public float Process(float sample)
    {
        var output = m_B0 * sample + m_Z1;
        m_Z1 = m_B1 * sample - m_A1 * output + m_Z2;
        m_Z2 = m_B2 * sample - m_A2 * output;
        return output;
    }
}
