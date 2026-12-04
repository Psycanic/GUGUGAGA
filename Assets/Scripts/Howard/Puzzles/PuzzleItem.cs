using Howard.Interaction;
using UnityEngine;

namespace Howard.Puzzles
{
    public enum PuzzleKind { Paper, Pen, Circle, Disc, Finisher, Fragment }

    [RequireComponent(typeof(PickupItem))]
    public class PuzzleItem : MonoBehaviour
    {
        public PuzzleKind kind;
        public int discId;
        public AudioClip music;
        internal void Impact(Collider hit, bool inFlight)
        {
            var director = EnemyPuzzle.Active;
            if (!director || !director.IsServer || !inFlight) return;
            var enemy = hit.GetComponentInParent<EnemyBrain>();
            bool accepted = false;
            if (enemy && enemy.IsSpawned && enemy.TryGetComponent<Howard.Progression.EnemySequence>(out var sequence))
            {
                if (enemy == director.hand && kind == PuzzleKind.Circle)
                    accepted = sequence.Transition(Howard.Progression.EnemyPhase.Alive, Howard.Progression.EnemyPhase.Dying);
                else if (enemy == director.ear && kind == director.finishingKind)
                    accepted = sequence.Transition(Howard.Progression.EnemyPhase.Sleeping, Howard.Progression.EnemyPhase.Dying);
            }
            if (director.debugLogging) Debug.Log($"[Server] Thrown {kind} contacted {hit.name}, accepted={accepted}",this);
        }
    }
}
