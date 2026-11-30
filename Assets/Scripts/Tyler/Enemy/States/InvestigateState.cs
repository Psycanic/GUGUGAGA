using UnityEngine;

// Walks to a sound (or a lost target's last position), looks around, then returns to Wander.
// For rules that respond with Investigate, new sounds retarget the walk; it never escalates to Chase.
internal sealed class InvestigateState : IEnemyState
{
    const float LookAroundDuration = 3f;
    const float LookAroundTurnRate = 120f;
    const float RetargetInterval = 0.25f;
    const float RetargetMinDistance = 1f;

    readonly EnemyBrain m_Brain;
    bool m_IsLooking;
    float m_LookUntil;
    float m_NextRetarget;
    Vector3 m_Destination;

    internal InvestigateState(EnemyBrain brain)
    {
        m_Brain = brain;
    }

    public void Enter()
    {
        m_Brain.Agent.ResetPath();
        m_Brain.Agent.isStopped = false;
        m_IsLooking = false;
        m_NextRetarget = Time.time + RetargetInterval;

        var perception = m_Brain.Perception;
        m_Destination = perception.HasStimulus ? perception.StimulusPosition : perception.LastKnownPosition;
        if (!m_Brain.TrySetDestination(m_Destination))
            StartLooking();
    }

    public void Tick()
    {
        var perception = m_Brain.Perception;
        if (perception.HasStimulus)
        {
            if (perception.Response == EnemyStateId.Chase)
            {
                m_Brain.SetState(EnemyStateId.Chase);
                return;
            }

            TryRetarget(perception.StimulusPosition);
        }

        if (m_IsLooking)
        {
            m_Brain.Agent.transform.Rotate(0f, LookAroundTurnRate * Time.deltaTime, 0f);
            if (Time.time >= m_LookUntil)
                m_Brain.SetState(EnemyStateId.Wander);
            return;
        }

        if (m_Brain.HasReachedDestination)
            StartLooking();
    }

    public void Exit()
    {
        // Restore agent-controlled turning before entering another movement state.
        m_Brain.Agent.updateRotation = true;
    }

    void TryRetarget(Vector3 position)
    {
        if (Time.time < m_NextRetarget)
            return;

        m_NextRetarget = Time.time + RetargetInterval;
        if ((position - m_Destination).sqrMagnitude < RetargetMinDistance * RetargetMinDistance)
            return;

        if (!m_Brain.TrySetDestination(position))
            return;

        m_Destination = position;
        StopLooking();
    }

    void StartLooking()
    {
        m_Brain.Agent.isStopped = true;
        // Rotate manually while stopped; otherwise the agent can override the search turn.
        m_Brain.Agent.updateRotation = false;
        m_IsLooking = true;
        m_LookUntil = Time.time + LookAroundDuration;
    }

    void StopLooking()
    {
        m_Brain.Agent.isStopped = false;
        m_Brain.Agent.updateRotation = true;
        m_IsLooking = false;
    }
}
