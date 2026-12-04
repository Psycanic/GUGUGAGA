using Howard.Audio;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace Howard.Progression
{
    public enum EnemyPhase : byte { Alive, Sleeping, Dying }

    [DefaultExecutionOrder(450)]
    public class EnemySequence : NetworkBehaviour
    {
        public NetworkObject fragmentPrefab;
        public Transform visual;
        public Animator animator;
        public string sleepTrigger, deathTrigger;
        [Min(.1f)] public float duration = 2;
        [Min(0)] public float dropTime = 1, deathSoundTime;
        public WorldAudioEmitter emitter;
        readonly NetworkVariable<EnemyPhase> phase = new();
        readonly NetworkVariable<double> started = new();
        public EnemyPhase Phase => phase.Value;
        Vector3 initialScale, initialPosition;
        SpriteRenderer sprite;
        bool dropped, playedSound, usingAnimator;
        double retryAt;

        void Awake()
        {
            sprite = visual.GetComponent<SpriteRenderer>();
            initialScale = visual.localScale;
            initialPosition = visual.localPosition;
        }

        internal bool Transition(EnemyPhase from, EnemyPhase to)
        {
            if (!IsServer || !IsSpawned || phase.Value != from) return false;
            GetComponent<EnemyBrain>().SuspendAI();
            started.Value = NetworkManager.ServerTime.Time;
            phase.Value = to;
            return true;
        }

        public override void OnNetworkSpawn()
        {
            phase.OnValueChanged += Animate;
            Animate(EnemyPhase.Alive, Phase);
        }

        void Animate(EnemyPhase old, EnemyPhase next)
        {
            string trigger = next == EnemyPhase.Sleeping ? sleepTrigger : next == EnemyPhase.Dying ? deathTrigger : null;
            usingAnimator = animator && animator.runtimeAnimatorController && !string.IsNullOrEmpty(trigger) &&
                System.Array.Exists(animator.parameters,p => p.type == AnimatorControllerParameterType.Trigger && p.name == trigger);
            if (usingAnimator) animator.SetTrigger(trigger);
        }

        void LateUpdate()
        {
            if (!IsSpawned || Phase == EnemyPhase.Alive) return;
            if (sprite) sprite.enabled = true; // Both roles witness sleep and death.
            double now = NetworkManager.ServerTime.Time;
            float elapsed = (float)(now - started.Value);
            bool sleeping = Phase == EnemyPhase.Sleeping;
            if (!usingAnimator)
            {
                float t = Mathf.SmoothStep(0, 1, Mathf.Clamp01(elapsed / (sleeping ? .6f : Mathf.Max(.1f,duration))));
                float factor = Mathf.Lerp(sleeping ? 1 : initialDyingHeight, sleeping ? .45f : .06f, t);
                visual.localScale = Vector3.Scale(initialScale, new Vector3(1,factor,1));
                visual.localPosition = new Vector3(initialPosition.x,initialPosition.y * factor,initialPosition.z);
                if (sleeping) initialDyingHeight = factor;
            }
            if (sleeping) return;
            if (!playedSound && elapsed >= Mathf.Clamp(deathSoundTime,0,duration))
            {
                playedSound = true;
                if (emitter) emitter.Play(emitter.death);
            }
            if (!IsServer) return;
            if (!dropped && elapsed >= Mathf.Clamp(dropTime,0,duration) && now >= retryAt)
            {
                dropped = DropFragment();
                retryAt = now + .5;
            }
            if (dropped && elapsed >= duration) NetworkObject.Despawn(false);
        }
        float initialDyingHeight = 1;

        bool DropFragment()
        {
            var box = fragmentPrefab.GetComponent<BoxCollider>();
            Vector3 half = Vector3.Scale(box.size, fragmentPrefab.transform.localScale) * .5f;
            for (int i = 0; i < 25; i++)
            {
                Vector3 candidate = transform.position + Quaternion.Euler(0,i*45,0) * Vector3.forward * (1+i/8);
                if (!NavMesh.SamplePosition(candidate,out var nav,.8f,NavMesh.AllAreas)) continue;
                if (!Physics.Raycast(nav.position + Vector3.up*.5f,Vector3.down,out var floor,1.5f,~0,QueryTriggerInteraction.Ignore) ||
                    floor.normal.y < .7f || Mathf.Abs(floor.point.y-nav.position.y) > .45f) continue;
                var point = floor.point + Vector3.up * (half.y+.06f);
                if (Physics.CheckBox(point, half, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore)) continue;
                Instantiate(fragmentPrefab,point,Quaternion.identity).Spawn(true);
                return true;
            }
            return false;
        }
        public override void OnNetworkDespawn() => phase.OnValueChanged -= Animate;
    }
}
