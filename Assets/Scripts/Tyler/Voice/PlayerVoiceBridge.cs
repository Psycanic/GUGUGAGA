using Unity.Netcode;
using UnityEngine;

// Owner-only glue: copies local voice activity into PlayerSignals.
// Voice code knows nothing about players, and PlayerSignals knows nothing about voice.
// Put this on the parent and baby prefabs next to PlayerSignals.
[RequireComponent(typeof(PlayerSignals))]
public class PlayerVoiceBridge : NetworkBehaviour
{
    PlayerSignals m_Signals;
    VoiceChatController m_Controller;

    void Awake()
    {
        m_Signals = GetComponent<PlayerSignals>();
    }

    public override void OnNetworkSpawn()
    {
        if (!IsOwner)
            return;

        VoiceChatController.Changed += Bind;
        Bind(VoiceChatController.Instance);
    }

    public override void OnNetworkDespawn()
    {
        if (!IsOwner)
            return;

        VoiceChatController.Changed -= Bind;
        Bind(null);
    }

    void Bind(VoiceChatController controller)
    {
        if (m_Controller != null)
            m_Controller.LocalSpeakingChanged -= OnSpeakingChanged;

        m_Controller = controller;
        if (m_Controller != null)
            m_Controller.LocalSpeakingChanged += OnSpeakingChanged;

        OnSpeakingChanged(m_Controller != null && m_Controller.IsLocalSpeaking);
    }

    void OnSpeakingChanged(bool speaking) => m_Signals.SetTalkingOwner(speaking);
}
