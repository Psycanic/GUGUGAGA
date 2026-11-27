using System;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Audio;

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
    [SerializeField] AudioMixerGroup parentVoiceFilter;
    [SerializeField] AudioMixerGroup babyVoiceFilter;

    IVoiceChatService m_Voice;
    NetworkManager m_WatchedNetworkManager;
    string m_RemotePlayerId;
    bool m_IsJoining;

    public event Action StateChanged;

    public VoiceConnectionState State { get; private set; } = VoiceConnectionState.Disconnected;
    public string StatusMessage { get; private set; } = "Voice not connected.";
    public bool IsMuted => m_Voice.IsMuted;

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
        m_RemotePlayerId = null;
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

    void OnVoiceParticipantJoined(string playerId)
    {
        // The party holds two players, so there is exactly one remote voice.
        m_RemotePlayerId = playerId;
        RefreshFilters();
    }

    void OnVoiceParticipantLeft(string playerId)
    {
        if (m_RemotePlayerId == playerId)
        {
            m_RemotePlayerId = null;
        }
    }

    void OnRoleCoordinatorChanged(PartyRoleCoordinator _) => RefreshFilters();

    void RefreshFilters()
    {
        if (m_RemotePlayerId != null)
        {
            m_Voice.SetParticipantFilter(m_RemotePlayerId, ResolveRemoteFilter());
        }
    }

    // With two players and fixed Parent/Baby roles, the remote speaker's role is the opposite of
    // the local player's, so no mapping between NGO client IDs and voice IDs is needed.
    AudioMixerGroup ResolveRemoteFilter()
    {
        var roles = PartyRoleCoordinator.Instance;
        var networkManager = NetworkManager.Singleton;
        if (roles == null || networkManager == null || !roles.IsSpawned ||
            !roles.TryGetRoleOwners(out var parentOwner, out var babyOwner))
        {
            return null; // roles not settled yet: unfiltered
        }

        var localClientId = networkManager.LocalClientId;
        if (localClientId == parentOwner) return babyVoiceFilter;
        if (localClientId == babyOwner) return parentVoiceFilter;
        return null;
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
        {
            m_WatchedNetworkManager.OnClientStopped -= OnNetworkClientStopped;
        }

        m_WatchedNetworkManager = null;
    }

    void OnNetworkClientStopped(bool _) => LeaveVoice();

    void OnMuteChanged(bool _) => StateChanged?.Invoke();

    void SetState(VoiceConnectionState state, string message)
    {
        State = state;
        StatusMessage = message;
        StateChanged?.Invoke();
    }
}