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

    void OnDrawGizmosSelected()
    {
        if (!Application.isPlaying)
            return;

        var sounds = SoundBus.GetLive();
        bool heard = false;
        float nearestDistanceSquared = float.PositiveInfinity;
        Vector3 nearestPosition = default;

        for (int i = 0; i < sounds.Count; i++)
        {
            var sound = sounds[i];
            float distanceSquared = (sound.Position - transform.position).sqrMagnitude;
            bool inRange = distanceSquared <= sound.Radius * sound.Radius;

            Gizmos.color = inRange ? Color.green : Color.gray;
            Gizmos.DrawWireSphere(sound.Position, sound.Radius);

            if (!inRange || distanceSquared >= nearestDistanceSquared)
                continue;

            nearestDistanceSquared = distanceSquared;
            nearestPosition = sound.Position;
            heard = true;
        }

        if (heard)
        {
            Gizmos.color = Color.green;
            Gizmos.DrawLine(transform.position, nearestPosition);
            Gizmos.DrawSphere(nearestPosition, 0.15f);
        }
    }
}
