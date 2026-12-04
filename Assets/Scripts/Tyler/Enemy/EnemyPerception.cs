using UnityEngine;

// Server-side: asks this prefab's ProvocationRule what the enemy should react to.
public class EnemyPerception : MonoBehaviour
{
    ProvocationRule m_Rule;
    bool m_WarnedMissingRule;

    public bool HasStimulus { get; private set; }
    public Vector3 StimulusPosition { get; private set; }
    public Vector3 LastKnownPosition { get; private set; }
    public EnemyStateId Response => m_Rule != null ? m_Rule.Response : EnemyStateId.Wander;

    void Awake()
    {
        m_Rule = GetComponent<ProvocationRule>();
        LastKnownPosition = transform.position;
    }

    internal void Refresh()
    {
        if (m_Rule == null)
        {
            if (!m_WarnedMissingRule)
            {
                Debug.LogError("Add a ProvocationRule (HoldingRule, HoldingInSightRule, or HearingRule) to this enemy.", this);
                m_WarnedMissingRule = true;
            }

            HasStimulus = false;
            return;
        }

        HasStimulus = m_Rule.Evaluate(out var position);
        if (!HasStimulus)
            return;

        StimulusPosition = position;
        LastKnownPosition = position;
    }

    void OnDrawGizmosSelected()
    {
        if (!HasStimulus)
            return;

        Gizmos.color = Color.red;
        Gizmos.DrawSphere(StimulusPosition, 0.15f);
    }
}
