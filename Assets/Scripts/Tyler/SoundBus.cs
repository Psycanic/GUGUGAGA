using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// Server-only list of short-lived sounds. Voice re-emits while talking; props emit once.
public static class SoundBus
{
    public readonly struct Sound
    {
        public readonly Vector3 Position;
        public readonly float Radius;
        public readonly float ExpiresAt;

        public Sound(Vector3 position, float radius, float expiresAt)
        {
            Position = position;
            Radius = radius;
            ExpiresAt = expiresAt;
        }
    }

    static readonly List<Sound> s_Sounds = new();

    public static bool IsServer =>
        NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics() => s_Sounds.Clear();

    // Call from server-authoritative logic only. Radius is how far the sound carries.
    public static void Emit(Vector3 position, float radius, float duration = 0.4f)
    {
        if (!IsServer)
        {
            Debug.LogError("Sounds must be emitted by the server.");
            return;
        }

        if (!float.IsFinite(radius) || radius <= 0f || !float.IsFinite(duration) || duration <= 0f)
        {
            Debug.LogError("Sound radius and duration must be positive, finite values.");
            return;
        }

        s_Sounds.Add(new Sound(position, radius, Time.time + duration));
    }

    // Live sounds only; expired ones are dropped here.
    public static IReadOnlyList<Sound> GetLive()
    {
        float now = Time.time;
        for (int i = s_Sounds.Count - 1; i >= 0; i--)
        {
            if (s_Sounds[i].ExpiresAt <= now)
                s_Sounds.RemoveAt(i);
        }

        return s_Sounds;
    }
}
