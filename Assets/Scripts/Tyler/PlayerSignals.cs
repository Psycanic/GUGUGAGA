using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// On both the parent and baby prefabs: shared facts about a player.
// Holds state only. Enemies, UI, audio, etc. read it or subscribe to its events.
[RequireComponent(typeof(NetworkObject))]
public class PlayerSignals : NetworkBehaviour
{
    static readonly List<PlayerSignals> s_Active = new();

    [SerializeField] Transform aimPoint; // roughly chest height; used for line of sight

    // Set by server-side item logic, readable everywhere.
    readonly NetworkVariable<bool> m_IsHolding = new(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    // Set by the owning client's voice code, readable everywhere.
    readonly NetworkVariable<bool> m_IsTalking = new(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    public static IReadOnlyList<PlayerSignals> Active => s_Active;

    public bool IsHolding => m_IsHolding.Value;
    public bool IsTalking => m_IsTalking.Value;
    public Vector3 AimPosition => aimPoint != null ? aimPoint.position : transform.position + Vector3.up;

    public event Action<bool> HoldingChanged;
    public event Action<bool> TalkingChanged;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics() => s_Active.Clear();

    public override void OnNetworkSpawn()
    {
        if (!s_Active.Contains(this))
            s_Active.Add(this);

        m_IsHolding.OnValueChanged += OnHoldingChanged;
        m_IsTalking.OnValueChanged += OnTalkingChanged;

        if (IsServer)
            m_IsHolding.Value = false;
    }

    public override void OnNetworkDespawn()
    {
        s_Active.Remove(this);

        m_IsHolding.OnValueChanged -= OnHoldingChanged;
        m_IsTalking.OnValueChanged -= OnTalkingChanged;
    }

    // Call from server-authoritative item logic when the player starts or stops holding an item.
    public void SetHoldingServer(bool isHolding)
    {
        if (!IsServer || !IsSpawned)
        {
            Debug.LogError("Holding state may only be set by the server after spawn.", this);
            return;
        }

        m_IsHolding.Value = isHolding;
    }

    // Call from the owning client's voice code (voice activity true or false).
    public void SetTalkingOwner(bool isTalking)
    {
        if (!IsOwner || !IsSpawned)
            return;

        m_IsTalking.Value = isTalking;
    }

    void OnHoldingChanged(bool previous, bool current) => HoldingChanged?.Invoke(current);
    void OnTalkingChanged(bool previous, bool current) => TalkingChanged?.Invoke(current);
}