using UnityEngine;

// Hears live sounds from the SoundBus and heads for the nearest one that reaches it. Never chases.
public class HearingRule : ProvocationRule
{
    public override EnemyStateId Response => EnemyStateId.Investigate;

    public override bool Evaluate(out Vector3 position)
    {
        position = default;
        bool heard = false;
        float bestDistanceSquared = float.PositiveInfinity;
        var sounds = SoundBus.GetLive();

        for (int i = 0; i < sounds.Count; i++)
        {
            var sound = sounds[i];
            float distanceSquared = (sound.Position - transform.position).sqrMagnitude;
            if (distanceSquared > sound.Radius * sound.Radius || distanceSquared >= bestDistanceSquared)
                continue;

            bestDistanceSquared = distanceSquared;
            position = sound.Position;
            heard = true;
        }

        return heard;
    }
}
