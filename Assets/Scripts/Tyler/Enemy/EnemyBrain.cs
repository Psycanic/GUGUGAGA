using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.AI;

// Server-only coordinator: perception supplies targets, states drive the agent, and NGO syncs the state.
[RequireComponent(typeof(NetworkObject), typeof(NetworkTransform), typeof(NavMeshAgent))]
[RequireComponent(typeof(EnemyPerception))]
public class EnemyBrain : NetworkBehaviour
{
    [SerializeField, Min(0.1f)] float spawnSnapDistance = 2f;
    [SerializeField, Min(0.1f)] float wanderRadius = 8f;
    [SerializeField, Min(0.1f)] float destinationSnapDistance = 1.5f;
    [SerializeField, Min(1)] int wanderSampleAttempts = 10;

    readonly NetworkVariable<EnemyStateId> m_NetworkState = new(
        EnemyStateId.Wander, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    NavMeshAgent m_Agent;
    NavMeshObstacle[] m_Obstacles;
    EnemyPerception m_Perception;
    NavMeshPath m_Path;
    IEnemyState m_CurrentState;
    bool m_Ready;
    float m_NextWanderWarningTime;

    public NavMeshAgent Agent => m_Agent;
    public EnemyPerception Perception => m_Perception;
    public EnemyStateId CurrentState => m_NetworkState.Value;

    void Awake()
    {
        m_Agent = GetComponent<NavMeshAgent>();
        m_Obstacles = GetComponentsInChildren<NavMeshObstacle>(true);
        m_Perception = GetComponent<EnemyPerception>();
        m_Path = new NavMeshPath();

        if (m_Agent != null)
            m_Agent.enabled = false;
    }

    public override void OnNetworkSpawn()
    {
        if (m_Agent == null || m_Perception == null)
        {
            Debug.LogError("EnemyBrain requires a NavMeshAgent and EnemyPerception.", this);
            return;
        }

        if (!IsServer)
        {
            // Clients only display the NetworkTransform; they never run local navigation.
            m_Agent.enabled = false;
            foreach (var obstacle in m_Obstacles)
                obstacle.enabled = false;
            return;
        }

        m_Agent.enabled = true;
        if (!NavMesh.SamplePosition(transform.position, out var hit, spawnSnapDistance, m_Agent.areaMask) ||
            !m_Agent.Warp(hit.position))
        {
            Debug.LogError("Enemy could not be placed on the NavMesh; check its spawn position and bake.", this);
            m_Agent.enabled = false;
            return;
        }

        m_NetworkState.Value = EnemyStateId.Wander;
        m_Ready = true;
        SetState(EnemyStateId.Wander);
    }

    public override void OnNetworkDespawn() => SuspendAI();

    internal void SuspendAI()
    {
        m_Ready = false;
        m_CurrentState?.Exit();
        m_CurrentState = null;
        if (m_Agent != null)
            m_Agent.enabled = false;
    }

    void Update()
    {
        if (!IsServer || !IsSpawned || !m_Ready)
            return;

        m_Perception.Refresh();
        m_CurrentState?.Tick();
    }

    internal void SetState(EnemyStateId nextState)
    {
        if (!IsServer || !m_Ready || (m_CurrentState != null && m_NetworkState.Value == nextState))
            return;

        m_CurrentState?.Exit();
        m_NetworkState.Value = nextState;
        m_CurrentState = nextState switch
        {
            EnemyStateId.Wander => new WanderState(this),
            EnemyStateId.Investigate => new InvestigateState(this),
            EnemyStateId.Chase => new ChaseState(this),
            _ => throw new System.ArgumentOutOfRangeException(nameof(nextState), nextState, null)
        };
        m_CurrentState.Enter();
    }

    internal bool TryPickWanderDestination()
    {
        for (int i = 0; i < wanderSampleAttempts; i++)
        {
            Vector2 offset = Random.insideUnitCircle * wanderRadius;
            Vector3 candidate = transform.position + new Vector3(offset.x, 0f, offset.y);
            float sampleDistance = Mathf.Max(m_Agent.height, 0.5f);

            if (!NavMesh.SamplePosition(candidate, out var hit, sampleDistance, m_Agent.areaMask))
                continue;

            float minimumDistance = Mathf.Max(m_Agent.stoppingDistance * 2f, 0.5f);
            if ((hit.position - m_Agent.nextPosition).sqrMagnitude < minimumDistance * minimumDistance)
                continue;

            if (TrySetDestinationOnNavMesh(hit.position))
                return true;
        }

        if (Time.time >= m_NextWanderWarningTime)
        {
            Debug.LogWarning("Enemy could not find a reachable wander point; it will retry.", this);
            m_NextWanderWarningTime = Time.time + 5f;
        }

        return false;
    }

    internal bool TrySetDestination(Vector3 position)
    {
        if (!NavMesh.SamplePosition(position, out var hit, destinationSnapDistance, m_Agent.areaMask))
            return false;

        return TrySetDestinationOnNavMesh(hit.position);
    }

    internal bool HasReachedDestination =>
        !m_Agent.pathPending &&
        (!m_Agent.hasPath || m_Agent.remainingDistance <= m_Agent.stoppingDistance);

    bool TrySetDestinationOnNavMesh(Vector3 position)
    {
        // Reject partial paths so wander and investigate destinations are actually reachable.
        if (!m_Agent.CalculatePath(position, m_Path) || m_Path.status != NavMeshPathStatus.PathComplete)
            return false;

        return m_Agent.SetDestination(position);
    }
}
