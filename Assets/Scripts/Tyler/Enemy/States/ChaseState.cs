using UnityEngine;

// Follows the stimulus position and switches to Investigate as soon as aggro ends.
// Only enemies whose rule responds with Chase (for example HoldingRule or HoldingInSightRule) ever enter this.
internal sealed class ChaseState : IEnemyState
{
    const float DestinationRefreshInterval = 0.2f;

    readonly EnemyBrain m_Brain;
    float m_NextDestinationUpdate;
    bool m_WarnedDestinationFailure;

    internal ChaseState(EnemyBrain brain)
    {
        m_Brain = brain;
    }

    public void Enter()
    {
        m_Brain.Agent.ResetPath();
        m_Brain.Agent.isStopped = false;
        m_NextDestinationUpdate = 0f;
    }

    public void Tick()
    {
        var perception = m_Brain.Perception;
        if (!perception.HasStimulus)
        {
            m_Brain.SetState(EnemyStateId.Investigate);
            return;
        }

        if (Time.time < m_NextDestinationUpdate)
            return;

        m_NextDestinationUpdate = Time.time + DestinationRefreshInterval;
        if (m_Brain.Agent.SetDestination(perception.StimulusPosition))
        {
            m_WarnedDestinationFailure = false;
        }
        else if (!m_WarnedDestinationFailure)
        {
            Debug.LogWarning("Enemy could not set a chase destination.", m_Brain);
            m_WarnedDestinationFailure = true;
        }
    }

    public void Exit()
    {
    }
}
