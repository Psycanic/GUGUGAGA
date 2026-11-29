using System.Collections;
using UnityEngine;

/// <summary>Plays microphone input through a filter for quick local testing.</summary>
[RequireComponent(typeof(AudioSource), typeof(VoiceFilterRunner))]
public sealed class VoiceFilterPreview : MonoBehaviour
{
    [SerializeField] VoiceFilter filter;

    AudioSource m_AudioSource;
    VoiceFilterRunner m_Runner;
    VoiceFilter m_RuntimeFilter;
    AudioClip m_MicrophoneClip;
    string m_ActiveDevice;
    bool m_IsRecording;

    IEnumerator Start()
    {
        var devices = Microphone.devices;
        var audioConfiguration = AudioSettings.GetConfiguration();
        var inputDevices = devices.Length == 0 ? "(none)" : string.Join(", ", devices);
        var selectedDevice = devices.Length == 0 ? "(none)" : devices[0];
        Debug.Log(
            $"Voice filter preview I/O: microphones=[{inputDevices}], using='{selectedDevice}'; " +
            $"Unity output config={audioConfiguration.speakerMode}, {audioConfiguration.sampleRate} Hz, " +
            $"DSP buffer={audioConfiguration.dspBufferSize}.",
            this);

        if (filter == null)
        {
            Debug.LogError("Assign a VoiceFilter asset to the preview.", this);
            yield break;
        }

        if (devices.Length == 0)
        {
            Debug.LogError("No microphone devices are available.", this);
            yield break;
        }

        m_ActiveDevice = devices[0];
        m_AudioSource = GetComponent<AudioSource>();
        m_Runner = GetComponent<VoiceFilterRunner>();
        m_AudioSource.playOnAwake = false;
        m_AudioSource.loop = true;
        m_AudioSource.spatialBlend = 0f;

        m_RuntimeFilter = Instantiate(filter);
        try
        {
            m_RuntimeFilter.Initialize(AudioSettings.outputSampleRate);
        }
        catch
        {
            Destroy(m_RuntimeFilter);
            m_RuntimeFilter = null;
            throw;
        }

        m_MicrophoneClip = Microphone.Start(
            m_ActiveDevice,
            true,
            1,
            AudioSettings.outputSampleRate);
        if (m_MicrophoneClip == null)
        {
            Debug.LogError($"Could not start microphone '{m_ActiveDevice}'.", this);
            DestroyRuntimeFilter();
            yield break;
        }

        m_IsRecording = true;
        m_Runner.SetFilter(m_RuntimeFilter);
        while (Microphone.GetPosition(m_ActiveDevice) <= 0)
        {
            if (!Microphone.IsRecording(m_ActiveDevice))
            {
                Debug.LogError($"Microphone '{m_ActiveDevice}' stopped before recording audio.", this);
                Microphone.End(m_ActiveDevice);
                m_IsRecording = false;
                m_Runner.SetFilter(null);
                DestroyRuntimeFilter();
                yield break;
            }

            yield return null;
        }

        m_AudioSource.clip = m_MicrophoneClip;
        m_AudioSource.Play();
    }

    void OnDestroy()
    {
        if (m_AudioSource != null)
            m_AudioSource.Stop();
        if (m_Runner != null)
            m_Runner.SetFilter(null);
        if (m_IsRecording)
            Microphone.End(m_ActiveDevice);

        DestroyRuntimeFilter();
    }

    void DestroyRuntimeFilter()
    {
        if (m_RuntimeFilter == null)
            return;

        Destroy(m_RuntimeFilter);
        m_RuntimeFilter = null;
    }
}
