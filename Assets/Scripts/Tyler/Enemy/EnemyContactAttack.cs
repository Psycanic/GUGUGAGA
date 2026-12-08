using Howard.Progression;
using Unity.Netcode;
using UnityEngine;

[RequireComponent(typeof(EnemyBrain))]
public class EnemyContactAttack : NetworkBehaviour
{
    [SerializeField, Min(0.1f)] float attackRadius = 1.25f;
    [SerializeField, Min(0.05f)] float contactDuration = 0.5f;

    double m_ContactStartedAt = double.NaN;

    void Update()
    {
        if (!IsServer || !IsSpawned || !CanAttack())
        {
            m_ContactStartedAt = double.NaN;
            return;
        }

        var players = PlayerSignals.Active;
        bool inRange = false;
        float radiusSquared = attackRadius * attackRadius;
        for (int i = 0; i < players.Count; i++)
        {
            var player = players[i];
            if (player == null || !player.IsSpawned)
                continue;
            if ((player.transform.position - transform.position).sqrMagnitude <= radiusSquared)
            {
                inRange = true;
                break;
            }
        }

        if (!inRange)
        {
            m_ContactStartedAt = double.NaN;
            return;
        }

        double now = NetworkManager.ServerTime.Time;
        if (double.IsNaN(m_ContactStartedAt))
            m_ContactStartedAt = now;
        if (now - m_ContactStartedAt < contactDuration)
            return;

        m_ContactStartedAt = now;
        EscapeProgress.Active?.TryLoseLife();
    }

    bool CanAttack()
    {
        var progress = EscapeProgress.Active;
        if (progress == null || !progress.IsSpawned || progress.Finished ||
            progress.assigner == null || !progress.assigner.HasAssignedPair())
            return false;

        return !TryGetComponent<Howard.Progression.EnemySequence>(out var sequence) ||
               sequence.Phase == Howard.Progression.EnemyPhase.Alive;
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(transform.position, attackRadius);
    }
}
