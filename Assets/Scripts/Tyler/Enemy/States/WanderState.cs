using UnityEngine;

// Chooses reachable NavMesh points, pauses briefly at each, and yields to the rule's response.
internal sealed class WanderState : IEnemyState
{
    const float RetryDelay = 1f;

    readonly EnemyBrain m_Brain;
    bool m_HasDestination;
    bool m_IsWaiting;
    float m_Timer;

    internal WanderState(EnemyBrain brain)
    {
        m_Brain = brain;
    }

    public void Enter()
    {
        m_Brain.Agent.ResetPath();
        m_Brain.Agent.isStopped = false;
        m_IsWaiting = false;
        StartWandering();
    }

    public void Tick()
    {
        var perception = m_Brain.Perception;
        if (perception.HasStimulus)
        {
            m_Brain.SetState(perception.Response);
            return;
        }

        if (m_IsWaiting)
        {
            if (Time.time >= m_Timer)
            {
                m_IsWaiting = false;
                StartWandering();
            }

            return;
        }

        if (!m_HasDestination)
        {
            if (Time.time >= m_Timer)
                StartWandering();
            return;
        }

        if (!m_Brain.HasReachedDestination)
            return;

        m_Brain.Agent.isStopped = true;
        m_HasDestination = false;
        m_IsWaiting = true;
        m_Timer = Time.time + Random.Range(1f, 3f);
    }

    public void Exit()
    {
    }

    void StartWandering()
    {
        m_HasDestination = m_Brain.TryPickWanderDestination();
        m_Brain.Agent.isStopped = !m_HasDestination;
        if (!m_HasDestination)
            m_Timer = Time.time + RetryDelay;
    }
}
