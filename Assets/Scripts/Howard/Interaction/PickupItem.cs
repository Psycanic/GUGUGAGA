using Unity.Netcode;
using UnityEngine;

namespace Howard.Interaction
{
    [DefaultExecutionOrder(300)]
    [RequireComponent(typeof(Rigidbody))]
    public class PickupItem : NetworkBehaviour
    {
        readonly NetworkVariable<ulong> holder = new(ulong.MaxValue);
        readonly NetworkVariable<double> availableAt = new();
        public bool Available => IsSpawned && holder.Value == ulong.MaxValue &&
                                 NetworkManager.ServerTime.Time >= availableAt.Value;
        [SerializeField] Transform visual;
        [SerializeField] string displayName;
        [Tooltip("Leave empty to use mesh renderers beneath Visual.")]
        [SerializeField] MeshRenderer[] outlineRenderers;
        string fallbackName;
        public string DisplayName => string.IsNullOrWhiteSpace(displayName) ? fallbackName : displayName;
        public MeshRenderer[] OutlineRenderers => outlineRenderers;
        public bool IsHeld => IsSpawned && holder.Value != ulong.MaxValue;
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
            body = GetComponent<Rigidbody>();
            shapes = System.Array.FindAll(GetComponentsInChildren<Collider>(),
                c => c.enabled && !c.isTrigger && c.attachedRigidbody == body);
            body.isKinematic = true;
        }

        public override void OnNetworkSpawn()
        {
            holder.OnValueChanged += OnHolderChanged;
            ApplyPhysics();
        }

        void OnHolderChanged(ulong previous, ulong current) => ApplyPhysics();

        void ApplyPhysics()
        {
            bool loose = holder.Value == ulong.MaxValue;
            body.isKinematic = !IsServer || !loose;
            foreach (var shape in shapes) shape.enabled = loose;
            if (loose && visual != null) visual.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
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
            carrier = player;
            holder.Value = player.NetworkObjectId;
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

        internal void Release(Vector3 velocity, float cooldown)
        {
            if (!IsSpawned || !IsServer || holder.Value == ulong.MaxValue) return;
            carrier = null;
            availableAt.Value = NetworkManager.ServerTime.Time + cooldown;
            holder.Value = ulong.MaxValue;
            body.linearVelocity = velocity;
            body.angularVelocity = Vector3.zero;
            body.WakeUp();
        }

        public override void OnNetworkDespawn()
        {
            holder.OnValueChanged -= OnHolderChanged;
            if (carrier != null) carrier.Forget(this);
            carrier = null;
        }
    }
}
