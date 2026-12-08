using Howard.Puzzles;
using Unity.Netcode;
using UnityEngine;

namespace Howard.Audio
{
    [RequireComponent(typeof(CharacterController))]
    public class SurfaceFootsteps : NetworkBehaviour
    {
        enum WalkingSurface : byte { Stopped, Dry, Wet }

        public AudioSource source;
        public AudioClip dry, wet, squeak;
        public CharacterAssigner assigner;
        public LayerMask groundLayers = ~0;
        [Min(.01f)] public float groundProbeLift = .12f, groundProbeDepth = .26f, triggerProbeRadius = .08f;
        [Min(.1f)] public float stride = 1.6f;
#if HOWARD_PUZZLE_CHECKS
        internal int dryStarts, wetStarts, squeaks;
#endif
        readonly NetworkVariable<WalkingSurface> walking = new();
        readonly Collider[] nearby = new Collider[16];
        CharacterController controller;
        FootstepSurface previousSurface;
        Vector3 previous;
        double movingUntil;
        float distance;

        public override void OnNetworkSpawn()
        {
            controller = GetComponent<CharacterController>();
            previous = transform.position;
            walking.OnValueChanged += Playback;
            Playback(WalkingSurface.Stopped, walking.Value);
        }

        void Playback(WalkingSurface before, WalkingSurface after)
        {
#if HOWARD_PUZZLE_CHECKS
            if (after == WalkingSurface.Dry) dryStarts++;
            if (after == WalkingSurface.Wet) wetStarts++;
#endif
            source.Stop();
            source.clip = after switch
            {
                WalkingSurface.Dry => dry,
                WalkingSurface.Wet => wet,
                _ => null
            };
            source.loop = true;
            if (source.clip) source.Play();
        }

        void FixedUpdate()
        {
            if (!IsSpawned || !IsServer) return;
            Vector3 delta = transform.position - previous;
            previous = transform.position;
            float step = new Vector2(delta.x, delta.z).magnitude;
            double now = NetworkManager.ServerTime.Time;
            if (step > .002f) movingUntil = now + .12;
            var foot = transform.TransformPoint(controller.center - Vector3.up * (controller.height * .5f));
            if (now >= movingUntil || !assigner.HasAssignedPair() || step > stride * 2 ||
                !Physics.Raycast(foot + Vector3.up * groundProbeLift, Vector3.down, out var hit, groundProbeLift + groundProbeDepth, groundLayers, QueryTriggerInteraction.Ignore))
            {
                walking.Value = WalkingSurface.Stopped;
                previousSurface = null;
                distance = 0;
                return;
            }

            // Only the supporting face selects a solid surface. Nearby ramp edges
            // and undersides must not mark adjacent ordinary floor as squeaky.
            var surface = hit.collider.GetComponent<FootstepSurface>();
            if (!surface)
            {
                int count = Physics.OverlapSphereNonAlloc(hit.point, triggerProbeRadius, nearby,
                    groundLayers, QueryTriggerInteraction.Collide);
                for (int i = 0; i < count; i++)
                    if (nearby[i].isTrigger && nearby[i].TryGetComponent(out surface)) break;
            }

            walking.Value = surface && surface.wet ? WalkingSurface.Wet : WalkingSurface.Dry;
            if (step <= .002f) return;
            distance += step;
            bool entering = previousSurface != surface;
            previousSurface = surface;
            if (!entering && distance < stride) return;
            distance = 0;
            if (!surface || !surface.squeaky || now < surface.nextSqueak) return;
            surface.nextSqueak = now + surface.cooldown;
            if (surface.noiseRadius > 0 && surface.loudness > 0)
                SoundBus.Emit(hit.point, surface.noiseRadius, .4f, SoundBus.NoiseType.Footstep, surface.loudness);
            SqueakRpc(hit.point, surface.squeakVolume);
        }

        [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
        void SqueakRpc(Vector3 point, float volume)
        {
#if HOWARD_PUZZLE_CHECKS
            squeaks++;
#endif
            if (EnemyPuzzle.Active) EnemyPuzzle.Active.escape.PlayAt(squeak, point, volumeScale: volume);
        }

        public override void OnNetworkDespawn()
        {
            walking.OnValueChanged -= Playback;
            source.Stop();
        }
    }
}
