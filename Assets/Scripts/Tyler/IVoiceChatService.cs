using System;
using System.Threading.Tasks;
using UnityEngine.Audio;

/// <summary>
/// Provider-independent voice chat operations. Nothing outside the implementing class
/// (currently VivoxVoiceChatService) should reference a voice SDK type.
/// </summary>
public interface IVoiceChatService
{
    bool IsMuted { get; }

    event Action<bool> MuteChanged;

    /// <summary>A remote participant entered the channel. The argument is their player ID.</summary>
    event Action<string> ParticipantJoined;

    /// <summary>A remote participant left the channel. The argument is their player ID.</summary>
    event Action<string> ParticipantLeft;

    Task JoinAsync(string channelName);
    Task LeaveAsync();

    /// <summary>Stops/starts sending the local microphone. Safe to call before joining.</summary>
    void SetMuted(bool muted);

    /// <summary>
    /// Routes one remote participant's incoming voice through an audio mixer group
    /// (for example one containing a Pitch Shifter). Pass null to play the voice unfiltered.
    /// Works whether or not the participant has joined yet.
    /// </summary>
    void SetParticipantFilter(string playerId, AudioMixerGroup filter);
}