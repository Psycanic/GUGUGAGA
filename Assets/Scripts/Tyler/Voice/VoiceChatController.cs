using System;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

public enum VoiceConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Failed
}

/// <summary>
/// Persistent owner of party voice chat. Joins the voice channel when a party is created or
/// joined, stays alive across scene loads, and picks each remote voice's filter from roles.
///
/// Knows nothing about Vivox, talks to IVoiceChatService only
/// </summary>
public class VoiceChatController : MonoBehaviour
{
    public static VoiceChatController Instance { get; private set; }
    public static event Action<VoiceChatController> Changed;

    [Header("Filters")]
    [SerializeField] VoiceFilter parentVoiceFilter;
    [SerializeField] VoiceFilter babyVoiceFilter;

    IVoiceChatService m_Voice;
    NetworkManager m_WatchedNetworkManager;
    string m_RemoteParticipantId;
    bool m_IsJoining;

    public event Action StateChanged;

    public VoiceConnectionState State { get; private set; } = VoiceConnectionState.Disconnected;
    public string StatusMessage { get; private set; } = "Voice not connected.";
    public bool IsMuted => m_Voice.IsMuted;

    // Muting also forces this to false: the SDK stops reporting speech changes while muted,
    // so a mute mid-sentence could otherwise leave the last "speaking" state stuck on.
    public bool IsLocalSpeaking => m_Voice.IsLocalSpeaking && !m_Voice.IsMuted;
    public event Action<bool> LocalSpeakingChanged;

    void Update()
    {
        if (State == VoiceConnectionState.Connected &&
            Keyboard.current != null &&
            Keyboard.current.mKey.wasPressedThisFrame)
            ToggleMute();
    }

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);

        m_Voice = new VivoxVoiceChatService();
        m_Voice.MuteChanged += OnMuteChanged;
        m_Voice.LocalSpeakingChanged += OnLocalSpeakingChanged;
        m_Voice.ParticipantJoined += OnVoiceParticipantJoined;
        m_Voice.ParticipantLeft += OnVoiceParticipantLeft;

        PartySessionService.PartyJoined += OnPartyJoined;
        PartyRoleCoordinator.Changed += OnRoleCoordinatorChanged;

        Changed?.Invoke(this);
    }

    void OnDestroy()
    {
        if (Instance != this) return;

        PartySessionService.PartyJoined -= OnPartyJoined;
        PartyRoleCoordinator.Changed -= OnRoleCoordinatorChanged;
        m_Voice.MuteChanged -= OnMuteChanged;
        m_Voice.LocalSpeakingChanged -= OnLocalSpeakingChanged;
        m_Voice.ParticipantJoined -= OnVoiceParticipantJoined;
        m_Voice.ParticipantLeft -= OnVoiceParticipantLeft;
        UnwatchNetworkManager();

        Instance = null;
        Changed?.Invoke(null);
    }

    public void ToggleMute() => m_Voice.SetMuted(!m_Voice.IsMuted);

    async void OnPartyJoined(PartyContext party)
    {
        if (m_IsJoining) return;

        m_IsJoining = true;
        SetState(VoiceConnectionState.Connecting, "Connecting voice...");
        try
        {
            WatchNetworkManager();
            await m_Voice.JoinAsync($"party-{party.SessionId}");
            SetState(VoiceConnectionState.Connected, "Voice connected.");
            RefreshFilters();
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            SetState(VoiceConnectionState.Failed, $"Voice unavailable: {exception.Message}");
        }
        finally
        {
            m_IsJoining = false;
        }
    }

    async void LeaveVoice()
    {
        m_RemoteParticipantId = null;
        try
        {
            await m_Voice.LeaveAsync();
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"Voice leave failed: {exception.Message}");
        }

        SetState(VoiceConnectionState.Disconnected, "Voice not connected.");
    }

    void OnVoiceParticipantJoined(string participantId)
    {
        // The party holds two players, so there is exactly one remote voice.
        m_RemoteParticipantId = participantId;
        RefreshFilters();
    }

    void OnVoiceParticipantLeft(string participantId)
    {
        if (m_RemoteParticipantId == participantId)
        {
            m_RemoteParticipantId = null;
        }
    }

    void OnRoleCoordinatorChanged(PartyRoleCoordinator _)
    {
        RefreshFilters();
    }

    void RefreshFilters()
    {
        if (m_RemoteParticipantId != null)
            m_Voice.SetParticipantFilter(m_RemoteParticipantId, ResolveRemoteFilter());
    }

    // Apply the remote participant's selected role even if the local player has not selected one.
    VoiceFilter ResolveRemoteFilter()
    {
        var roles = PartyRoleCoordinator.Instance;
        if (roles == null || !roles.TryGetTeammateRole(out var teammateRole)) return null;
        return teammateRole == PartyRole.Baby ? babyVoiceFilter : parentVoiceFilter;
    }

    void WatchNetworkManager()
    {
        var networkManager = NetworkManager.Singleton;
        if (networkManager == null || networkManager == m_WatchedNetworkManager) return;

        UnwatchNetworkManager();
        m_WatchedNetworkManager = networkManager;
        m_WatchedNetworkManager.OnClientStopped += OnNetworkClientStopped;
    }

    void UnwatchNetworkManager()
    {
        if (m_WatchedNetworkManager != null)
            m_WatchedNetworkManager.OnClientStopped -= OnNetworkClientStopped;
        m_WatchedNetworkManager = null;
    }

    void OnNetworkClientStopped(bool _) => LeaveVoice();

    void OnMuteChanged(bool _)
    {
        StateChanged?.Invoke();
        LocalSpeakingChanged?.Invoke(IsLocalSpeaking);
    }

    void OnLocalSpeakingChanged(bool _) => LocalSpeakingChanged?.Invoke(IsLocalSpeaking);

    void SetState(VoiceConnectionState state, string message)
    {
        State = state;
        StatusMessage = message;
        StateChanged?.Invoke();
    }
}