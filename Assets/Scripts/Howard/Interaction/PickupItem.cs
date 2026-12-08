using System;
using System.Collections.Generic;
using Unity.Netcode;
using Howard.Progression;
using Howard.Puzzles;
using UnityEngine;

namespace Howard.Interaction
{
    [DefaultExecutionOrder(300)]
    [RequireComponent(typeof(Rigidbody))]
    public class PickupItem : NetworkBehaviour
    {
        static readonly HashSet<PickupItem> spawnedItems = new();
        public static IReadOnlyCollection<PickupItem> SpawnedItems => spawnedItems;
        public static event Action SpawnedItemsChanged;

        readonly NetworkVariable<ulong> holder = new(ulong.MaxValue);
        readonly NetworkVariable<double> availableAt = new();
        readonly NetworkVariable<bool> docked = new();
        public bool InFlight { get; private set; }
        public bool HeldBy(PickupInteractor player) => player && IsHeld && holder.Value == player.NetworkObjectId;
        public Vector3 GameplayPosition => IsHeld && carrier ? carrier.GetHeldPose().position : transform.position;
        public bool Available => !docked.Value && IsSpawned && holder.Value == ulong.MaxValue &&
                                 NetworkManager.ServerTime.Time >= availableAt.Value;
        [SerializeField] Transform visual;
        [SerializeField] string displayName;
        [Tooltip("Leave empty to use mesh renderers beneath Visual.")]
        [SerializeField] MeshRenderer[] outlineRenderers;
        string fallbackName;
        public string DisplayName => string.IsNullOrWhiteSpace(displayName) ? fallbackName : displayName;
        public MeshRenderer[] OutlineRenderers => outlineRenderers;
        public bool IsHeld => IsSpawned && holder.Value != ulong.MaxValue;
        PuzzleItem puzzle;
        Howard.Audio.PickupAudioOverride specialAudio;
        [SerializeField, Min(0)] float minimumImpactSpeed = .8f, impactCooldown = .25f;
        bool impactPending;
        double nextImpact;
        bool TraceCircle => puzzle && puzzle.kind == PuzzleKind.Circle && EnemyPuzzle.Active && EnemyPuzzle.Active.debugLogging;
        Rigidbody body;
        Collider[] shapes;
        float releaseRadius;
        PickupInteractor carrier;

        void Awake()
        {
            fallbackName = name.Replace("(Clone)", "").Replace('_', ' ').Trim();
            if (fallbackName.Length == 0) fallbackName = "Item";
            if (outlineRenderers == null || outlineRenderers.Length == 0)
                outlineRenderers = (visual ? visual : transform).GetComponentsInChildren<MeshRenderer>(true);
            puzzle = GetComponent<PuzzleItem>();
            specialAudio = GetComponent<Howard.Audio.PickupAudioOverride>();
            body = GetComponent<Rigidbody>();
            shapes = System.Array.FindAll(GetComponentsInChildren<Collider>(),
                c => c.enabled && !c.isTrigger && c.attachedRigidbody == body);
            body.isKinematic = true;
        }

        public override void OnNetworkSpawn()
        {
            docked.OnValueChanged += OnDockChanged;
            holder.OnValueChanged += OnHolderChanged;
            ApplyPhysics();
            if (spawnedItems.Add(this))
                SpawnedItemsChanged?.Invoke();
        }

        void OnDockChanged(bool previous, bool current) => ApplyPhysics();

        void OnHolderChanged(ulong previous, ulong current) => ApplyPhysics();

        void ApplyPhysics()
        {
            bool loose = !docked.Value && holder.Value == ulong.MaxValue;
            body.isKinematic = !IsServer || !loose;
            foreach (var shape in shapes) shape.enabled = loose;
            if (holder.Value == ulong.MaxValue && visual != null) visual.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        }

        internal bool Take(PickupInteractor player)
        {
            if (!IsServer || !Available) return false;
            // Store a conservative envelope about the pivot before disabling shapes.
            releaseRadius = 0;
            foreach (var shape in shapes)
            {
                Bounds b = shape.bounds;
                float extent = shape is BoxCollider box
                    ? Vector3.Scale(box.size * 0.5f, box.transform.lossyScale).magnitude
                    : b.extents.magnitude;
                releaseRadius = Mathf.Max(releaseRadius, Vector3.Distance(b.center, transform.position) + extent);
            }
            InFlight = false;
            impactPending = false;
            if (specialAudio) specialAudio.Cue(false,player.GetHeldPose().position);
            else if (EnemyPuzzle.Active) EnemyPuzzle.Active.escape.ItemCue(EscapeProgress.Cue.Pickup,player.GetHeldPose().position);
            carrier = player;
            holder.Value = player.NetworkObjectId;
            if (TraceCircle) Debug.Log($"[Server] MagicCircle #{NetworkObjectId} picked up by {player.name}.", this);
            return true;
        }

        void LateUpdate()
        {
            if (!IsSpawned || holder.Value == ulong.MaxValue || visual == null) return;
            if (carrier == null || !carrier.IsSpawned || carrier.NetworkObjectId != holder.Value)
            {
                if (!NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(holder.Value, out var obj) ||
                    !obj.TryGetComponent(out carrier)) return;
            }
            var pose = carrier.GetHeldPose();
            visual.SetPositionAndRotation(pose.position, pose.rotation);
        }

        // Server only. The compound collider envelope about the pivot
        // also covers rotated corners. Never advance a release through a wall.
        internal bool TryPlaceForRelease(Vector3 eye, Pose pose)
        {
            float radius = releaseRadius + 0.01f;
            // Unity sweeps do not report a collider already enclosing the start.
            foreach (var overlap in Physics.OverlapSphere(eye, radius, Physics.AllLayers, QueryTriggerInteraction.Ignore))
                if (overlap.GetComponentInParent<PlayerSignals>() == null) return false;
            Vector3 segment = pose.position - eye;
            float distance = segment.magnitude;
            if (distance < 0.001f) return false;
            Vector3 direction = segment / distance;
            foreach (var hit in Physics.SphereCastAll(eye, radius, direction, distance,
                         Physics.AllLayers, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider.GetComponentInParent<PlayerSignals>() == null)
                    distance = Mathf.Min(distance, hit.distance - 0.015f);
            }
            // Include both characters in the final clearance test.
            for (; distance > 0f; distance -= 0.08f)
            {
                Vector3 point = eye + direction * distance;
                if (Physics.CheckSphere(point, radius, Physics.AllLayers, QueryTriggerInteraction.Ignore)) continue;
                body.position = point;
                body.rotation = pose.rotation;
                GetComponent<Unity.Netcode.Components.NetworkTransform>().Teleport(point, pose.rotation, transform.localScale);
                return true;
            }
            return false;
        }

        internal void Release(Vector3 velocity, float cooldown, bool thrown = false)
        {
            if (!IsSpawned || !IsServer || holder.Value == ulong.MaxValue) return;
            carrier = null;
            InFlight = thrown;
            impactPending = thrown || !specialAudio;
            availableAt.Value = NetworkManager.ServerTime.Time + cooldown;
            holder.Value = ulong.MaxValue;
            body.linearVelocity = velocity;
            body.angularVelocity = Vector3.zero;
            body.WakeUp();
            if (thrown && !specialAudio && EnemyPuzzle.Active) EnemyPuzzle.Active.escape.ItemCue(EscapeProgress.Cue.Throw,body.position);
            if (TraceCircle) Debug.Log($"[Server] MagicCircle #{NetworkObjectId} released at {body.position}, thrown={thrown}, velocity={velocity}.", this);
        }

        internal void Dock(Transform slot)
        {
            docked.Value = true;
            carrier.Forget(this);
            carrier = null;
            holder.Value = ulong.MaxValue;
            body.position = slot.position;
            body.rotation = slot.rotation;
            GetComponent<Unity.Netcode.Components.NetworkTransform>().Teleport(slot.position, slot.rotation, transform.localScale);
        }

        internal bool Retrieve(PickupInteractor player)
        {
            if (!IsServer || !docked.Value || player.Held) return false;
            docked.Value = false;
            availableAt.Value = 0;
            return player.TakeItem(this);
        }

        void OnTriggerEnter(Collider other)
        {
            if (IsSpawned && IsServer && puzzle && other.GetComponentInParent<EnemyBrain>())
                puzzle.Impact(other, InFlight);
        }

        void OnCollisionEnter(Collision collision)
        {
            if (!IsSpawned || !IsServer) return;
            if (impactPending && collision.contactCount > 0 && collision.relativeVelocity.sqrMagnitude >= minimumImpactSpeed * minimumImpactSpeed &&
                NetworkManager.ServerTime.Time >= nextImpact)
            {
                impactPending = false;
                nextImpact = NetworkManager.ServerTime.Time + impactCooldown;
                var point = collision.GetContact(0).point;
                if (specialAudio) specialAudio.Cue(true,point);
                else if (EnemyPuzzle.Active) EnemyPuzzle.Active.escape.ItemCue(EscapeProgress.Cue.Impact,point);
            }
            if (!InFlight) return;
            if (puzzle) puzzle.Impact(collision.collider, InFlight);
            InFlight = false;
        }

        public override void OnNetworkDespawn()
        {
            docked.OnValueChanged -= OnDockChanged;
            holder.OnValueChanged -= OnHolderChanged;
            if (carrier != null) carrier.Forget(this);
            carrier = null;
            if (spawnedItems.Remove(this))
                SpawnedItemsChanged?.Invoke();
        }
    }
}
