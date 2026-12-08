using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Reusable mic-mute button and voice status text. only talks to PartyVoiceController.
/// </summary>
public class VoiceChatUI : MonoBehaviour
{
    public static VoiceChatUI Instance { get; private set; }

    [SerializeField] Button muteButton;
    [SerializeField] TMP_Text muteButtonLabel; // optional
    [SerializeField] TMP_Text statusText;      // optional

    VoiceChatController m_Controller;

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);
    }

    void OnEnable()
    {
        if (muteButton == null)
        {
            Debug.LogError("Assign the mute button on VoiceChatView.", this);
            enabled = false;
            return;
        }

        muteButton.onClick.AddListener(OnMuteClicked);
        VoiceChatController.Changed += Bind;
        Bind(VoiceChatController.Instance);
    }

    void OnDisable()
    {
        VoiceChatController.Changed -= Bind;
        if (muteButton != null)
        {
            muteButton.onClick.RemoveListener(OnMuteClicked);
        }

        Bind(null);
    }

    void Bind(VoiceChatController controller)
    {
        if (m_Controller == controller)
        {
            Refresh();
            return;
        }

        if (m_Controller != null)
            m_Controller.StateChanged -= Refresh;

        m_Controller = controller;
        if (m_Controller != null)
            m_Controller.StateChanged += Refresh;

        Refresh();
    }

    void Refresh()
    {
        var connected = m_Controller != null && m_Controller.State == VoiceConnectionState.Connected;

        if (muteButton != null)
            muteButton.interactable = connected;

        if (muteButtonLabel != null)
            muteButtonLabel.text = m_Controller != null && m_Controller.IsMuted ? "Unmute (M)" : "Mute (M)";

        if (statusText != null)
            statusText.text = m_Controller != null ? m_Controller.StatusMessage : "Voice not connected.";
    }

    void OnMuteClicked() => m_Controller?.ToggleMute();
}