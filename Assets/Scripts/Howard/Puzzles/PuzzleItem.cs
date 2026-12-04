using Howard.Interaction;
using UnityEngine;

namespace Howard.Puzzles
{
    public enum PuzzleKind { Paper, Pen, Circle, Disc }

    [RequireComponent(typeof(PickupItem))]
    public class PuzzleItem : MonoBehaviour
    {
        public PuzzleKind kind;
        public int discId;
        internal void Impact(Collider hit, bool inFlight)
        {
            if (kind != PuzzleKind.Circle) return;
            var director = EnemyPuzzle.Active;
            var enemy = hit.GetComponentInParent<EnemyBrain>();
            if (!director || !director.IsServer) return;
            string rejection = !inFlight ? "not in flight" : !enemy || enemy != director.hand ? "not the assigned Hand" :
                !enemy.IsSpawned ? "Hand already despawned" : null;
            if (director.debugLogging)
                Debug.Log($"[Server] MagicCircle #{GetComponent<PickupItem>().NetworkObjectId} contacted {hit.name} " +
                    $"(enemy={enemy?.name}, trigger={hit.isTrigger}): {rejection ?? "accepted"}.", this);
            if (rejection == null) director.Defeat(enemy);
        }
    }
}
