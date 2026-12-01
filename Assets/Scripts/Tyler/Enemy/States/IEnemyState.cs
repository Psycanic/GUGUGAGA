// State IDs are replicated; EnemyBrain owns transitions and states own their behavior.
public enum EnemyStateId : byte
{
    Wander,
    Investigate,
    Chase
}

public interface IEnemyState
{
    void Enter();
    void Tick();
    void Exit();
}
