using UnityEngine;

/// <summary>Forwards Unity's AudioSource callback to the participant's active filter.</summary>
[RequireComponent(typeof(AudioSource))]
public sealed class VoiceFilterRunner : MonoBehaviour
{
    volatile VoiceFilter m_Filter;

    void OnEnable() => Howard.Audio.AudioManager.RouteVoice(GetComponent<AudioSource>());

    /// <summary>Swaps filters without blocking the audio callback.</summary>
    public void SetFilter(VoiceFilter filter) => m_Filter = filter;

    void OnAudioFilterRead(float[] data, int channels)
    {
        var filter = m_Filter;
        if (ReferenceEquals(filter, null)) return;
        filter.Process(data, channels);
    }
}
