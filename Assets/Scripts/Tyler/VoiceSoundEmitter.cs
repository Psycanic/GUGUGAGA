using Unity.Netcode;
using UnityEngine;

// Server-only: turns "this player is talking" into a steady trickle of sounds at their position.
[RequireComponent(typeof(PlayerSignals))]
public class VoiceSoundEmitter : NetworkBehaviour
{
    [SerializeField, Min(0.1f)] float radius = 8f;
    [SerializeField, Min(0.05f)] float emitInterval = 0.2f;
    [SerializeField, Min(0.1f)] float soundDuration = 0.35f; // keep above emitInterval

    PlayerSignals m_Signals;
    float m_NextEmit;

    void Awake()
    {
        m_Signals = GetComponent<PlayerSignals>();
    }

    void Update()
    {
        if (!IsServer || !IsSpawned || !m_Signals.IsTalking || Time.time < m_NextEmit)
            return;

        m_NextEmit = Time.time + emitInterval;
        SoundBus.Emit(transform.position, radius, Mathf.Max(soundDuration, emitInterval * 1.5f), SoundBus.NoiseType.Voice);
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.cyan;
        Gizmos.DrawWireSphere(transform.position, radius);
    }
}
