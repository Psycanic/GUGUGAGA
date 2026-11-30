using System;
using System.Threading.Tasks;

/// <summary>
/// Provider-independent voice chat operations. Nothing outside the implementing class
/// (currently VivoxVoiceChatService) should reference a voice SDK type.
/// </summary>
public interface IVoiceChatService
{
    bool IsMuted { get; }

    event Action<bool> MuteChanged;

    /// <summary>A remote participant entered. The argument is an opaque voice-service participant ID.</summary>
    event Action<string> ParticipantJoined;

    /// <summary>A remote participant left. The argument is an opaque voice-service participant ID.</summary>
    event Action<string> ParticipantLeft;

    /// <summary>True while speech is detected on the local microphone.</summary>
    bool IsLocalSpeaking { get; }

    event Action<bool> LocalSpeakingChanged;

    Task JoinAsync(string channelName);
    Task LeaveAsync();

    /// <summary>Stops/starts sending the local microphone. Safe to call before joining.</summary>
    void SetMuted(bool muted);

    /// <summary>
    /// Routes one remote participant's incoming voice through a receiver-side sample filter.
    /// Use the opaque participant ID from the join event; it is not a Netcode client ID.
    /// Pass null to play the voice unfiltered.
    /// Works whether or not the participant has joined yet.
    /// </summary>
    void SetParticipantFilter(string participantId, VoiceFilter filter);
}