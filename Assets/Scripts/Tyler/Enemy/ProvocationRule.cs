using UnityEngine;

// One way an enemy gets provoked. Put exactly one rule component on each enemy prefab.
public abstract class ProvocationRule : MonoBehaviour
{
    // State the enemy enters when this rule fires.
    public abstract EnemyStateId Response { get; }

    // Server tick. True while provoked; position is where the enemy should head.
    public abstract bool Evaluate(out Vector3 position);
}
