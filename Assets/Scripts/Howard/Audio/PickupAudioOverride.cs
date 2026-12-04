using Howard.Puzzles;
using Unity.Netcode;
using UnityEngine;

namespace Howard.Audio
{
    [RequireComponent(typeof(AudioSource))]
    public class PickupAudioOverride : NetworkBehaviour
    {
        public AudioClip pickupSfx, impactSfx;
        public bool emitImpactNoise;
        [Min(.1f)] public float noiseRadius = 8, loudness = 1;
#if HOWARD_PUZZLE_CHECKS
        internal int pickups, impacts;
        internal Vector3 impactPoint;
#endif
        internal void Cue(bool landing, Vector3 point)
        {
            if (!IsServer || !IsSpawned) return;
            if (landing && emitImpactNoise)
                SoundBus.Emit(point,noiseRadius,.4f,SoundBus.NoiseType.ThrowImpact,loudness);
            PlayRpc(landing,point);
        }
        [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
        void PlayRpc(bool landing, Vector3 point)
        {
            #if HOWARD_PUZZLE_CHECKS
            if (landing) { impacts++; impactPoint=point; } else pickups++;
#endif
            if (EnemyPuzzle.Active)
                EnemyPuzzle.Active.escape.PlayAt(landing ? impactSfx : pickupSfx, point,GetComponent<AudioSource>());
        }
    }
}
