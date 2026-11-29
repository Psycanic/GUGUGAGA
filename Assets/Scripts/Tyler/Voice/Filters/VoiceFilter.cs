using UnityEngine;

/// <summary>Receiver-side DSP asset; each participant receives its own initialized instance.</summary>
public abstract class VoiceFilter : ScriptableObject
{
    /// <summary>Allocates and prepares DSP state on Unity's main thread.</summary>
    public abstract void Initialize(int sampleRate);

    /// <summary>Replaces interleaved input samples in place on Unity's audio thread.</summary>
    public abstract void Process(float[] data, int channels);
}
