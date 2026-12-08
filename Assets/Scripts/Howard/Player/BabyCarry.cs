using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Howard.Player
{
    // Lives on Parent. Only Baby's owner writes Baby's networked transform.
    [DefaultExecutionOrder(150)] // After CharacterLook, before pickup detection and held items.
    public class BabyCarry : NetworkBehaviour
    {
        enum Pose : byte { FrontRear, RaisedRear, RaisedForward }

        [SerializeField] CharacterAssigner assigner;
        [SerializeField] NetworkObject baby;
        [SerializeField] Transform frontRear, raisedRear, raisedForward;
        [SerializeField] Transform leftArm, rightArm;
        [Tooltip("Right shoulder in Parent space. The left shoulder mirrors X.")]
        [SerializeField] Vector3 shoulderOffset = new(0.40f, 0.32f, 0.10f);
        [Tooltip("Fine adjustment to the left shoulder in Parent space, in metres.")]
        [SerializeField] Vector3 leftShoulderAdjustment;
        [Tooltip("Right grip relative to Baby’s center, along Parent axes. The left grip mirrors X.")]
        [SerializeField] Vector3 gripOffset = new(0.19f, -0.14f, 0f);
        [Tooltip("Vertical distance between the hands in metres. The left hand supports above the grip midpoint.")]
        [SerializeField, Min(0f)] float gripHeightDifference;
        [SerializeField, Min(0.1f)] float duration = 0.65f;

        [SerializeField] Transform babyVisual;
        [SerializeField] LayerMask solidLayers = Physics.DefaultRaycastLayers;
        [Tooltip("World-space envelope around the imported body and camera near plane.")]
        [SerializeField, Min(.01f)] float bodyRadius = .32f;
        [SerializeField, Min(0)] float clearance = .025f;
        [SerializeField, Min(.1f)] float extensionSpeed = 2.5f;

        // Inside the standing Parent controller, even when brushing a corner.
        static readonly Vector3 SafeAnchor = new(0, .30f, 0);
        Collider[] overlaps = new Collider[12];
        RaycastHit[] obstacles = new RaycastHit[12];
        Vector3 visualRest, nominalPosition;
        float reachFraction = 1f;

        void Awake()
        {
            if (babyVisual) visualRest = babyVisual.localPosition;
        }

        public override void OnNetworkSpawn()
        {
            if (!baby) return;
            // A retracted Baby overlaps Parent by design. Preserve contact with the world.
            var carried = baby.GetComponentsInChildren<Collider>(true);
            foreach (var parentShape in GetComponentsInChildren<Collider>(true))
            {
                if (parentShape.transform.IsChildOf(baby.transform)) continue;
                foreach (var babyShape in carried)
                    if (parentShape.enabled && babyShape.enabled)
                        Physics.IgnoreCollision(parentShape, babyShape);
            }
        }

        readonly NetworkVariable<Pose> target = new(Pose.FrontRear);
        double nextSwitchTime;
        Pose appliedTarget;
        Vector3 startPosition;
        float startYaw, elapsed;
        bool driving;

        bool RolesAssigned()
        {
            return IsSpawned && assigner != null && assigner.HasAssignedPair() &&
                   baby != null && baby.IsSpawned && leftArm != null && rightArm != null &&
                   frontRear != null && raisedRear != null && raisedForward != null;
        }

        void Update()
        {
            if (!RolesAssigned())
            {
                driving = false;
                reachFraction = 1f;
                if (babyVisual) babyVisual.localPosition = visualRest;
                return;
            }

            if (IsOwner && Keyboard.current != null && Keyboard.current.cKey.wasPressedThisFrame)
                CycleRpc();
        }

        void DrivePose()
        {
            if (!baby.IsOwner)
            {
                driving = false;
                return;
            }
            var pose = target.Value;
            if (!driving || appliedTarget != pose)
            {
                startPosition = driving ? nominalPosition : baby.transform.localPosition;
                driving = true;
                appliedTarget = pose;
                startYaw = Mathf.DeltaAngle(0f, baby.transform.localEulerAngles.y);
                // A rear pose is always +180 so both directions turn through +90.
                if (startYaw < -179f) startYaw += 360f;
                elapsed = 0f;
            }

            elapsed = Mathf.Min(duration, elapsed + Time.deltaTime);
            float blend = Mathf.SmoothStep(0f, 1f, elapsed / duration);
            Transform marker = pose == Pose.FrontRear ? frontRear :
                pose == Pose.RaisedRear ? raisedRear : raisedForward;
            Vector3 destination = transform.InverseTransformPoint(marker.position);
            float yaw = (Quaternion.Inverse(transform.rotation) * marker.rotation).eulerAngles.y;
            if (yaw > 359.9f) yaw = 0f;
            nominalPosition = Vector3.Lerp(startPosition, destination, blend);
            var localPosition = Constrain(nominalPosition, ref reachFraction);
            baby.transform.SetLocalPositionAndRotation(
                localPosition,
                Quaternion.Euler(0f, Mathf.Lerp(startYaw, yaw, blend), 0f));
        }

        Vector3 Constrain(Vector3 desiredLocal, ref float fraction)
        {
            float radius = bodyRadius + clearance;
            // Sphere casts omit initial overlaps. Try the middle of the
            // controller when a low lintel or a depenetration covers the anchor.
            Vector3 anchor = SafeAnchor;
            if (Obstructed(transform.TransformPoint(anchor), radius))
            {
                anchor = Vector3.zero;
                if (Obstructed(transform.position, radius))
                {
                    fraction = 0f;
                    return anchor;
                }
            }
            Vector3 origin = transform.TransformPoint(anchor);
            Vector3 delta = transform.TransformPoint(desiredLocal) - origin;
            float length = delta.magnitude;
            if (length < .0001f) return desiredLocal;
            int count;
            while ((count = Physics.SphereCastNonAlloc(origin, radius, delta / length, obstacles,
                       length, solidLayers, QueryTriggerInteraction.Ignore)) == obstacles.Length)
                System.Array.Resize(ref obstacles, obstacles.Length * 2);

            float limit = 1f;
            for (int i = 0; i < count; ++i)
            {
                var hit = obstacles[i];
                if (!BlocksCarry(hit.collider)) continue;
                limit = Mathf.Min(limit, Mathf.Max(0f, hit.distance - .002f) / length);
            }
            float extension = Mathf.Min(limit, fraction + extensionSpeed * Time.deltaTime / length);
            // PhysX sweeps can miss a single-sided ceiling approached from its
            // underside. Overlaps see both sides; also check between endpoints
            // so a thin slab cannot disappear behind an already-clear endpoint.
            int intervals = Mathf.Max(1, Mathf.CeilToInt(length * extension / radius));
            fraction = 0f;
            for (int i = 1; i <= intervals; i++)
            {
                float probe = extension * i / intervals;
                if (Obstructed(origin + delta * probe, radius))
                {
                    float blocked = probe;
                    for (int j = 0; j < 6; j++)
                    {
                        float mid = (fraction + blocked) * .5f;
                        if (Obstructed(origin + delta * mid, radius)) blocked = mid;
                        else fraction = mid;
                    }
                    break;
                }
                fraction = probe;
            }
            return Vector3.Lerp(anchor, desiredLocal, fraction);
        }

        bool Obstructed(Vector3 point, float radius)
        {
            int count;
            while ((count = Physics.OverlapSphereNonAlloc(point, radius, overlaps, solidLayers,
                       QueryTriggerInteraction.Ignore)) == overlaps.Length)
                System.Array.Resize(ref overlaps, overlaps.Length * 2);
            for (int i = 0; i < count; ++i)
                if (BlocksCarry(overlaps[i])) return true;
            return false;
        }

        bool BlocksCarry(Collider shape) =>
            !shape.transform.IsChildOf(transform) &&
            !(shape.attachedRigidbody && shape.attachedRigidbody.TryGetComponent<Howard.Interaction.PickupItem>(out _));

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void CycleRpc(RpcParams rpcParams = default)
        {
            if (!RolesAssigned() || rpcParams.Receive.SenderClientId != OwnerClientId ||
                NetworkManager.ServerTime.Time < nextSwitchTime) return;

            target.Value = target.Value switch
            {
                Pose.FrontRear => Pose.RaisedRear,
                Pose.RaisedRear => Pose.RaisedForward,
                _ => Pose.FrontRear
            };
            nextSwitchTime = NetworkManager.ServerTime.Time + duration;
        }

        public override void OnNetworkDespawn()
        {
            driving = false;
            nextSwitchTime = 0;
            reachFraction = 1f;
            if (babyVisual) babyVisual.localPosition = visualRest;
        }

        void LateUpdate()
        {
            if (!RolesAssigned()) return;

            DrivePose();
            Vector3 gripCenter = baby.transform.localPosition;
            if (babyVisual)
            {
                // Parent may move before the remote Baby owner's next NGO update.
                // Fit only the rendered mesh in that gap. Camera and interaction
                // anchors always follow the owner-driven NetworkTransform.
                Vector3 offset = Vector3.zero;
                if (!baby.IsOwner)
                {
                    float fullReach = 1f;
                    var visible = Constrain(gripCenter, ref fullReach);
                    offset = transform.TransformVector(visible - gripCenter);
                    gripCenter = visible;
                }
                babyVisual.localPosition = visualRest + babyVisual.parent.InverseTransformVector(offset);
            }
            PlaceArm(leftArm, -1f, gripCenter);
            PlaceArm(rightArm, 1f, gripCenter);
        }

        void PlaceArm(Transform arm, float side, Vector3 gripCenter)
        {
            Vector3 shoulder = new(side * shoulderOffset.x, shoulderOffset.y, shoulderOffset.z);
            if (side < 0f) shoulder += leftShoulderAdjustment;
            float gripHeight = gripOffset.y - side * gripHeightDifference * 0.5f;
            Vector3 grip = gripCenter + new Vector3(side * gripOffset.x, gripHeight, gripOffset.z);
            Vector3 reach = grip - shoulder;
            arm.localPosition = (shoulder + grip) * 0.5f;
            arm.localRotation = Quaternion.FromToRotation(Vector3.up, reach);
            arm.localScale = new Vector3(0.14f, reach.magnitude, 0.14f);
        }
    }
}
