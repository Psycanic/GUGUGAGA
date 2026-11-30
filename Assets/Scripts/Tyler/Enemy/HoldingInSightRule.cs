using UnityEngine;

// Provoked while a player holds an item inside the detection radius and the enemy can see them.
public class HoldingInSightRule : ProvocationRule
{
    [SerializeField, Min(0f)] float detectionRadius = 12f;
    [SerializeField] LayerMask lineOfSightLayers; // walls and obstacles only (not players or items)
    [SerializeField] Transform eyes;

    PlayerSignals m_Current;
    bool m_WarnedMissingMask;

    public override EnemyStateId Response => EnemyStateId.Chase;

    public override bool Evaluate(out Vector3 position)
    {
        // Keep a valid target so distance changes do not swap between players.
        if (!IsProvoking(m_Current))
            m_Current = FindNearestProvoking();

        position = m_Current != null ? m_Current.transform.position : default;
        return m_Current != null;
    }

    PlayerSignals FindNearestProvoking()
    {
        PlayerSignals best = null;
        float bestDistanceSquared = float.PositiveInfinity;
        var players = PlayerSignals.Active;

        for (int i = 0; i < players.Count; i++)
        {
            var player = players[i];
            if (!IsProvoking(player))
                continue;

            float distanceSquared = (player.transform.position - transform.position).sqrMagnitude;
            if (distanceSquared >= bestDistanceSquared)
                continue;

            bestDistanceSquared = distanceSquared;
            best = player;
        }

        return best;
    }

    bool IsProvoking(PlayerSignals player)
    {
        if (player == null || !player.IsSpawned || !player.IsHolding)
            return false;

        float distanceSquared = (player.transform.position - transform.position).sqrMagnitude;
        return distanceSquared <= detectionRadius * detectionRadius && HasLineOfSight(player);
    }

    bool HasLineOfSight(PlayerSignals player)
    {
        if (lineOfSightLayers.value == 0)
        {
            if (!m_WarnedMissingMask)
            {
                Debug.LogError("Assign wall and obstacle layers to HoldingInSightRule's line-of-sight mask.", this);
                m_WarnedMissingMask = true;
            }

            return false;
        }

        Vector3 origin = eyes != null ? eyes.position : transform.position + Vector3.up * 1.5f;
        Vector3 direction = player.AimPosition - origin;
        float distance = direction.magnitude;
        if (distance <= Mathf.Epsilon)
            return true;

        return !Physics.Raycast(origin, direction / distance, distance, lineOfSightLayers, QueryTriggerInteraction.Ignore);
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(1f, 0.65f, 0.1f);
        Gizmos.DrawWireSphere(transform.position, detectionRadius);

        if (m_Current != null)
        {
            Gizmos.color = Color.red;
            Gizmos.DrawLine(transform.position, m_Current.transform.position);
        }
    }
}
