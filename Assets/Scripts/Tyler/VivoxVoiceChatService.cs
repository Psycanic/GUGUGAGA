using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Services.Vivox;
using UnityEngine;
using UnityEngine.Audio;

/// <summary>
/// Vivox implementation of IVoiceChatService
/// 2D group channel
///
/// Voice filtering is receiver-side: each remote participant gets a Vivox participant tap
/// (an AudioSource carrying only that player's voice), and the filter is that AudioSource's
/// output mixer group. Vivox has no supported hook for altering outgoing microphone audio.
/// </summary>
public class VivoxVoiceChatService : IVoiceChatService
{
    readonly Dictionary<string, VivoxParticipant> m_Participants = new();
    readonly Dictionary<string, AudioMixerGroup> m_Filters = new();

    string m_ChannelName;
    bool m_Initialized;
    bool m_Subscribed;

    public bool IsMuted { get; private set; }

    public event Action<bool> MuteChanged;
    public event Action<string> ParticipantJoined;
    public event Action<string> ParticipantLeft;

    public async Task JoinAsync(string channelName)
    {
        if (string.IsNullOrWhiteSpace(channelName))
        {
            throw new ArgumentException("A channel name is required.", nameof(channelName));
        }

        if (m_ChannelName == channelName)
        {
            return;
        }

        if (m_ChannelName != null)
        {
            await LeaveAsync();
        }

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
        if (m_ChannelName == null)
        {
            return;
        }

        var channelName = m_ChannelName;
        m_ChannelName = null;

        foreach (var participant in m_Participants.Values)
        {
            DestroyTap(participant);
        }

        m_Participants.Clear();
        m_Filters.Clear();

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

    public void SetParticipantFilter(string playerId, AudioMixerGroup filter)
    {
        if (string.IsNullOrEmpty(playerId))
        {
            return;
        }

        if (filter != null)
        {
            m_Filters[playerId] = filter;
        }
        else
        {
            m_Filters.Remove(playerId);
        }

        ApplyFilter(playerId);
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
        if (participant.IsSelf || participant.ChannelName != m_ChannelName) return;

        var playerId = participant.PlayerId;
        m_Participants[playerId] = participant;
        CreateTap(participant);
        ApplyFilter(playerId);
        ParticipantJoined?.Invoke(playerId);
    }

    void OnParticipantRemoved(VivoxParticipant participant)
    {
        if (participant.IsSelf || participant.ChannelName != m_ChannelName) return;

        var playerId = participant.PlayerId;
        DestroyTap(participant);
        m_Participants.Remove(playerId);
        m_Filters.Remove(playerId);
        ParticipantLeft?.Invoke(playerId);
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

    static void DestroyTap(VivoxParticipant participant)
    {
        try
        {
            participant.DestroyVivoxParticipantTap();
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"Could not destroy participant tap: {exception.Message}");
        }
    }

    void ApplyFilter(string playerId)
    {
        if (!m_Participants.TryGetValue(playerId, out var participant)) return;

        var source = participant.ParticipantTapAudioSource;
        if (source == null)
        {
            return;
        }

        m_Filters.TryGetValue(playerId, out var filter);
        source.outputAudioMixerGroup = filter; // null restores the default, unfiltered output
    }
}