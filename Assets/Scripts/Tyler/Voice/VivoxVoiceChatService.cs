using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Services.Vivox;
using UnityEngine;

/// <summary>
/// Vivox implementation of IVoiceChatService
/// 2D group channel
///
/// Voice filtering is receiver-side: each remote participant gets a Vivox participant tap
/// (an AudioSource carrying only that player's voice), where a VoiceFilterRunner processes the samples
/// </summary>
public class VivoxVoiceChatService : IVoiceChatService
{
    sealed class ParticipantState
    {
        public VivoxParticipant Participant;
        public VoiceFilter Filter;
        public VoiceFilter FilterInstance;
    }

    readonly Dictionary<string, ParticipantState> m_Participants = new();

    string m_ChannelName;
    bool m_Initialized;
    bool m_Subscribed;
    VivoxParticipant m_Self;

    public bool IsMuted { get; private set; }

    public event Action<bool> MuteChanged;
    public event Action<string> ParticipantJoined;
    public event Action<string> ParticipantLeft;

    public bool IsLocalSpeaking { get; private set; }
    public event Action<bool> LocalSpeakingChanged;

    public async Task JoinAsync(string channelName)
    {
        if (string.IsNullOrWhiteSpace(channelName))
            throw new ArgumentException("A channel name is required.", nameof(channelName));

        if (m_ChannelName == channelName) return;
        if (m_ChannelName != null) await LeaveAsync();

        await EnsureLoggedInAsync();
        Subscribe();

        // Set before joining: participant events can arrive while the join is still awaiting.
        m_ChannelName = channelName;
        try
        {
            await VivoxService.Instance.JoinGroupChannelAsync(channelName, ChatCapability.AudioOnly);
        }
        catch
        {
            m_ChannelName = null;
            throw;
        }
    }

    public async Task LeaveAsync()
    {
        if (m_ChannelName == null) return;

        UnwatchSelf();

        var channelName = m_ChannelName;
        m_ChannelName = null;

        foreach (var pair in m_Participants)
        {
            var state = pair.Value;
            if (state.Participant == null) continue;

            DestroyTap(state);
        }

        m_Participants.Clear();

        try
        {
            await VivoxService.Instance.LeaveChannelAsync(channelName);
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"Could not leave voice channel cleanly: {exception.Message}");
        }
    }

    public void SetMuted(bool muted)
    {
        if (IsMuted == muted)
        {
            return;
        }

        IsMuted = muted;
        ApplyMute();
        MuteChanged?.Invoke(muted);
    }

    public void SetParticipantFilter(string participantId, VoiceFilter filter)
    {
        if (string.IsNullOrEmpty(participantId))
        {
            return;
        }

        if (!m_Participants.TryGetValue(participantId, out var state))
        {
            if (filter == null) return;
            state = new ParticipantState();
            m_Participants.Add(participantId, state);
        }

        if (state.Filter == filter && (filter == null || state.FilterInstance != null)) return;

        state.Filter = filter;
        ApplyFilter(participantId);
    }

    async Task EnsureLoggedInAsync()
    {
        if (!m_Initialized)
        {
            await VivoxService.Instance.InitializeAsync();
            m_Initialized = true;
        }

        if (!VivoxService.Instance.IsLoggedIn)
        {
            await VivoxService.Instance.LoginAsync();
        }

        ApplyMute();
    }

    void ApplyMute()
    {
        if (!m_Initialized) return;

        if (IsMuted) VivoxService.Instance.MuteInputDevice();
        else VivoxService.Instance.UnmuteInputDevice();
    }

    void Subscribe()
    {
        if (m_Subscribed) return;

        VivoxService.Instance.ParticipantAddedToChannel += OnParticipantAdded;
        VivoxService.Instance.ParticipantRemovedFromChannel += OnParticipantRemoved;
        m_Subscribed = true;
    }

    void OnParticipantAdded(VivoxParticipant participant)
    {
        if (participant.ChannelName != m_ChannelName) return;
        if (participant.IsSelf)
        {
            WatchSelf(participant);
            return;
        }

        var participantId = participant.PlayerId;
        var state = GetOrCreateParticipantState(participantId);
        state.Participant = participant;

        CreateTap(participant);
        ApplyFilter(participantId);
        ParticipantJoined?.Invoke(participantId);
    }

    void OnParticipantRemoved(VivoxParticipant participant)
    {
        if (participant.ChannelName != m_ChannelName) return;

        if (participant.IsSelf)
        {
            UnwatchSelf();
            return;
        }

        var participantId = participant.PlayerId;
        if (!m_Participants.TryGetValue(participantId, out var state)) return;

        DestroyTap(state);
        m_Participants.Remove(participantId);
        ParticipantLeft?.Invoke(participantId);
    }

    void WatchSelf(VivoxParticipant participant)
    {
        UnwatchSelf();
        m_Self = participant;
        m_Self.ParticipantSpeechDetected += OnSelfSpeechDetected;
        SetLocalSpeaking(m_Self.SpeechDetected);
    }

    void UnwatchSelf()
    {
        if (m_Self != null)
            m_Self.ParticipantSpeechDetected -= OnSelfSpeechDetected;

        m_Self = null;
        SetLocalSpeaking(false);
    }

    void OnSelfSpeechDetected() => SetLocalSpeaking(m_Self != null && m_Self.SpeechDetected);

    void SetLocalSpeaking(bool speaking)
    {
        if (IsLocalSpeaking == speaking) return;

        IsLocalSpeaking = speaking;
        LocalSpeakingChanged?.Invoke(speaking);
    }

    ParticipantState GetOrCreateParticipantState(string participantId)
    {
        if (!m_Participants.TryGetValue(participantId, out var state))
        {
            state = new ParticipantState();
            m_Participants.Add(participantId, state);
        }

        return state;
    }

    static void CreateTap(VivoxParticipant participant)
    {
        try
        {
            // silenceInChannelAudioMix: the voice is heard only through the tap's AudioSource,
            // so it is not played twice (once filtered, once raw).
            var tap = participant.CreateVivoxParticipantTap($"VoiceTap_{participant.PlayerId}", true);
            if (tap == null)
            {
                Debug.LogWarning("Vivox could not create a participant tap; voice will play unfiltered.");
                return;
            }

            tap.transform.SetParent(null);
            UnityEngine.Object.DontDestroyOnLoad(tap);

            if (participant.ParticipantTapAudioSource != null)
                participant.ParticipantTapAudioSource.spatialBlend = 0f; // 2D voice
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"Participant tap unavailable; voice filter disabled: {exception.Message}");
        }
    }

    void DestroyTap(ParticipantState state)
    {
        var participant = state.Participant;
        if (participant.ParticipantTapAudioSource != null &&
            participant.ParticipantTapAudioSource.TryGetComponent<VoiceFilterRunner>(out var runner))
        {
            runner.SetFilter(null);
        }

        DestroyFilterInstance(state);

        try
        {
            participant.DestroyVivoxParticipantTap();
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"Could not destroy participant tap: {exception.Message}");
        }
    }

    void ApplyFilter(string participantId)
    {
        if (!m_Participants.TryGetValue(participantId, out var state) || state.Participant == null) return;

        var participant = state.Participant;
        var source = participant.ParticipantTapAudioSource;
        if (source == null) return;

        if (!source.TryGetComponent<VoiceFilterRunner>(out var runner))
            runner = source.gameObject.AddComponent<VoiceFilterRunner>();

        if (state.Filter == null)
        {
            runner.SetFilter(null);
            DestroyFilterInstance(state);
            return;
        }

        var instance = UnityEngine.Object.Instantiate(state.Filter);
        try
        {
            instance.Initialize(AudioSettings.outputSampleRate);
        }
        catch
        {
            UnityEngine.Object.Destroy(instance);
            throw;
        }

        runner.SetFilter(instance);
        DestroyFilterInstance(state);
        state.FilterInstance = instance;
    }

    static void DestroyFilterInstance(ParticipantState state)
    {
        if (state.FilterInstance != null)
        {
            UnityEngine.Object.Destroy(state.FilterInstance);
            state.FilterInstance = null;
        }
    }
}