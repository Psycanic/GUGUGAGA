using System;
using Howard.Puzzles;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.EventSystems;

namespace Howard.Interaction
{
    [DefaultExecutionOrder(200)] // Sample the view after CharacterLook.LateUpdate.
    [RequireComponent(typeof(PlayerSignals))]
    public class PickupInteractor : NetworkBehaviour
    {
        [SerializeField] CharacterAssigner assigner;
        [SerializeField] Transform eye, holdPoint;
        [SerializeField] Vector3 originOffset;
        [SerializeField, Min(0.05f)] float radius = 3f;
        [SerializeField] LayerMask detectionLayers = ~0;
        [SerializeField, Range(0, 180)] float relativeYawLimit;
        [Tooltip("Initial speed along camera forward, metres per second.")]
        [SerializeField, Min(0)] float throwSpeed = 7f;
        [Tooltip("Extra world-up velocity. Zero follows the camera exactly.")]
        [SerializeField, Min(0)] float upwardSpeed;
        [Tooltip("Offset from the hold point in camera-oriented world metres.")]
        [SerializeField] Vector3 releasePositionOffset = new(0, 0, 0.15f);
        [Tooltip("Seconds before a released object can be picked up again.")]
        [SerializeField, Min(0)] float throwCooldown = 0.5f;
        [SerializeField] bool showAimDebug;
        [SerializeField] InputAction pickup = new("Pick Up", InputActionType.Button, "<Keyboard>/f");
        [SerializeField] InputAction toss = new("Throw", InputActionType.Button, "<Mouse>/leftButton");

        [SerializeField] Key useKey = Key.E;
        public PuzzleStation Station { get; private set; }
        public string UseKeyLabel => useKey.ToString();
        internal PickupItem Held => held;
        Collider[] overlaps = new Collider[16];
        RaycastHit[] stationHits = new RaycastHit[8];
        PlayerSignals signals;
        PickupItem selected, held;
        readonly NetworkVariable<Vector2> heldLook = new();
        float nextAimUpdate;
        public bool HasLocalTarget => isActiveAndEnabled && Ready && IsOwner &&
                                      !signals.IsHolding && selected != null && selected.Available;

        public PickupItem LocalTarget => HasLocalTarget ? selected : null;
        public Camera ViewCamera { get; private set; }

        bool Ready => IsSpawned && assigner != null && assigner.HasAssignedPair();
        Vector3 Origin => transform.TransformPoint(originOffset);

        void Awake()
        {
            signals = GetComponent<PlayerSignals>();
            ViewCamera = eye.GetComponentInChildren<Camera>(true);
        }

        public override void OnLostOwnership()
        {
            selected = null;
            Station = null;
        }
        void OnEnable() { pickup.Enable(); toss.Enable(); }
        void OnDisable() { pickup.Disable(); toss.Disable(); selected = null; Station = null; }

        public override void OnDestroy()
        {
            pickup.Dispose();
            toss.Dispose();
            base.OnDestroy();
        }

        void LateUpdate()
        {
            Station = null;
            if (!Ready || !IsOwner) { selected = null; return; }
            var angles = eye.localEulerAngles;
            Vector2 aim = new(Mathf.DeltaAngle(0, angles.y), Mathf.DeltaAngle(0, angles.x));
            Station = FindStation(eye.rotation);
            if (Station && Keyboard.current != null && Keyboard.current[useKey].wasPressedThisFrame)
                UseRpc(Station.NetworkObject, Station.Revision, aim);
            if (signals.IsHolding)
            {
                selected = null;
                if (toss.WasPressedThisFrame())
                {
                    if (EventSystem.current == null || !EventSystem.current.IsPointerOverGameObject())
                        ThrowRpc(eye.forward);
                }
                else if (Time.unscaledTime >= nextAimUpdate)
                {
                    AimRpc(aim);
                    nextAimUpdate = Time.unscaledTime + 0.05f;
                }
                return;
            }

            var candidate = Station ? null : Find(eye.rotation);
            selected = candidate;
            if (candidate != null && pickup.WasPressedThisFrame())
                PickupRpc(candidate.NetworkObject, aim);
        }

        PuzzleStation FindStation(Quaternion view)
        {
            int count;
            while ((count = Physics.RaycastNonAlloc(eye.position, view * Vector3.forward, stationHits, radius,
                detectionLayers, QueryTriggerInteraction.Ignore)) == stationHits.Length)
                Array.Resize(ref stationHits, stationHits.Length * 2);
            Collider nearest = null;
            float distance = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                var hit = stationHits[i];
                if (hit.distance >= distance || hit.collider.GetComponentInParent<PlayerSignals>()) continue;
                nearest = hit.collider;
                distance = hit.distance;
            }
            var station = nearest ? nearest.GetComponentInParent<PuzzleStation>() : null;
            return station && station.IsSpawned ? station : null;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        internal void UseRpc(NetworkObjectReference requested, int revision, Vector2 aim)
        {
            if (!AcceptAim(aim) || !requested.TryGet(out var obj, NetworkManager)) return;
            var station = FindStation(ReplicatedView);
            if (station && station.NetworkObject == obj && station.Revision == revision) station.Use(this);
        }

        PickupItem Find(Quaternion view, NetworkObject requested = null)
        {
            Vector3 origin = Origin;
            Vector3 forward = Vector3.ProjectOnPlane(view * Vector3.forward, Vector3.up).normalized;
            int count;
            while ((count = Physics.OverlapSphereNonAlloc(origin, radius, overlaps, detectionLayers,
                       QueryTriggerInteraction.Ignore)) == overlaps.Length)
                Array.Resize(ref overlaps, overlaps.Length * 2);

            PickupItem best = null;
            float highest = -2f, nearest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                var collider = overlaps[i];
                var item = collider.attachedRigidbody;
                if (item == null || !item.TryGetComponent<PickupItem>(out var prop) || !prop.Available) continue;
                if (requested != null && prop.NetworkObject != requested) continue;
                // Use the collider center as the pickup point, including authored collider offsets.
                Vector3 point = collider.bounds.center;
                Vector3 delta = point - origin;
                float distance = delta.sqrMagnitude;
                if (distance > radius * radius || Vector3.Dot(forward, delta) < 0f) continue;
                float score = Vector3.Dot(view * Vector3.forward, (point - eye.position).normalized);
                if (score > highest || (score == highest && distance < nearest))
                { best = prop; highest = score; nearest = distance; }
            }
            return best;
        }

        bool AcceptAim(Vector2 aim)
        {
            if (!Ready || !float.IsFinite(aim.x) || !float.IsFinite(aim.y)) return false;
            heldLook.Value = new Vector2(Mathf.Clamp(aim.x, -relativeYawLimit, relativeYawLimit),
                Mathf.Clamp(aim.y, -89f, 89f));
            return true;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        internal void PickupRpc(NetworkObjectReference requested, Vector2 aim)
        {
            if (held != null || !AcceptAim(aim) || !requested.TryGet(out var obj, NetworkManager)) return;
            // Ranking is local to the view. Recheck the requested collider on the
            // server even if interpolation makes another eligible prop rank first.
            var item = Find(ReplicatedView, obj);
            TakeItem(item);
        }

        internal bool TakeItem(PickupItem item)
        {
            if (!IsServer || held || !item || !item.Available) return false;
            if (item.TryGetComponent<PuzzleItem>(out var quest) && quest.kind == PuzzleKind.Fragment)
            {
                if (!EnemyPuzzle.Active) return false;
                EnemyPuzzle.Active.escape.Collect(item);
                return true;
            }
            if (!item.Take(this)) return false;
            held = item;
            signals.SetHoldingServer(true);
            return true;

        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner, Delivery = RpcDelivery.Unreliable)]
        void AimRpc(Vector2 aim) { if (held != null) AcceptAim(aim); }

        Quaternion ReplicatedView => transform.rotation *
            Quaternion.Euler(heldLook.Value.y, heldLook.Value.x, 0f);

        internal Pose GetHeldPose()
        {
            if (IsOwner) return new Pose(holdPoint.position, holdPoint.rotation);
            return PoseFromView(ReplicatedView);
        }

        Pose PoseFromView(Quaternion view)
        {
            return new Pose(eye.position + view * Vector3.Scale(eye.lossyScale, holdPoint.localPosition),
                view * holdPoint.localRotation);
        }

        void FixedUpdate()
        {
            if (IsSpawned && IsServer && held != null && !Ready) Drop();
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        internal void ThrowRpc(Vector3 direction)
        {
            if (held == null || !Ready || !float.IsFinite(direction.sqrMagnitude) ||
                Mathf.Abs(direction.sqrMagnitude - 1f) > 0.01f) return;

            // The owner supplies camera direction, never a release point or speed.
            // Allow some yaw skew between the click and the last networked body pose.
            Vector3 flat = Vector3.ProjectOnPlane(direction, Vector3.up);
            if (flat.sqrMagnitude < 0.00001f ||
                Vector3.Angle(flat, transform.forward) > relativeYawLimit + 45f) return;
            Quaternion view = Quaternion.LookRotation(direction, Vector3.up);
            var pose = PoseFromView(view);
            pose.position += view * releasePositionOffset;
            if (!held.TryPlaceForRelease(eye.position, pose)) return;
            Release(direction.normalized * throwSpeed + Vector3.up * upwardSpeed, true);
        }

        void Drop()
        {
            // If teardown removed the eye, the parked pickup origin is the fallback.
            if (held != null && held.IsSpawned && NetworkManager != null && !NetworkManager.ShutdownInProgress &&
                eye != null && holdPoint != null)
                held.TryPlaceForRelease(eye.position, GetHeldPose());
            Release(Vector3.zero);
        }

        void Release(Vector3 velocity, bool thrown = false)
        {
            if (held != null) held.Release(velocity, throwCooldown, thrown);
            held = null;
            if (signals != null && signals.IsSpawned && signals.IsServer) signals.SetHoldingServer(false);
        }

        internal void Forget(PickupItem item)
        {
            if (held != item) return;
            held = null;
            if (signals != null && signals.IsSpawned && signals.IsServer) signals.SetHoldingServer(false);
        }

        public override void OnNetworkDespawn()
        {
            if (held != null) Drop();
            selected = null;
        }

#if UNITY_EDITOR
        void OnDrawGizmosSelected()
        {
            if (showAimDebug && eye != null && holdPoint != null)
            {
                Gizmos.color = Color.yellow;
                Vector3 release = holdPoint.position + eye.rotation * releasePositionOffset;
                Gizmos.DrawWireSphere(release, 0.06f);
                Gizmos.DrawRay(release, eye.forward * throwSpeed + Vector3.up * upwardSpeed);
            }
            var facing = eye != null ? eye.forward : transform.forward;
            var forward = Vector3.ProjectOnPlane(facing, Vector3.up).normalized;
            var right = Vector3.Cross(Vector3.up, forward);
            var center = Origin;
            UnityEditor.Handles.color = selected != null ? Color.green : Color.cyan;
            UnityEditor.Handles.DrawWireDisc(center, forward, radius);
            for (int i = 0; i < 4; i++)
            {
                var across = Quaternion.AngleAxis(45 * i, forward) * right;
                UnityEditor.Handles.DrawWireArc(center, Vector3.Cross(across, forward), across, 180, radius);
            }
            Gizmos.color = UnityEditor.Handles.color;
            Gizmos.DrawSphere(center, 0.04f);
            Gizmos.DrawLine(center, center + forward * radius);
        }
#endif
    }
}
