using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Howard.Player
{
    // Lives on Parent. Only Baby's owner writes Baby's networked transform.
    public class BabyCarry : NetworkBehaviour
    {
        enum Pose : byte { FrontRear, RaisedRear, RaisedForward }

        [SerializeField] CharacterAssigner assigner;
        [SerializeField] NetworkObject baby;
        [SerializeField] Transform frontRear, raisedRear, raisedForward;
        [SerializeField] Transform leftArm, rightArm;
        [Tooltip("Right shoulder in Parent space. The left shoulder mirrors X.")]
        [SerializeField] Vector3 shoulderOffset = new(0.40f, 0.32f, 0.10f);
        [Tooltip("Right grip relative to Baby’s center, along Parent axes. The left grip mirrors X.")]
        [SerializeField] Vector3 gripOffset = new(0.19f, -0.14f, 0f);
        [SerializeField, Min(0.1f)] float duration = 0.65f;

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
                return;
            }

            if (IsOwner && Keyboard.current != null && Keyboard.current.cKey.wasPressedThisFrame)
                CycleRpc();

            if (!baby.IsOwner)
            {
                driving = false;
                return;
            }
            var pose = target.Value;
            if (!driving || appliedTarget != pose)
            {
                driving = true;
                appliedTarget = pose;
                startPosition = baby.transform.localPosition;
                startYaw = Mathf.DeltaAngle(0f, baby.transform.localEulerAngles.y);
                // A rear pose is always +180 so both directions turn through +90.
                if (startYaw < -179f) startYaw += 360f;
                elapsed = 0f;
            }

            if (elapsed >= duration) return;
            elapsed = Mathf.Min(duration, elapsed + Time.deltaTime);
            float blend = Mathf.SmoothStep(0f, 1f, elapsed / duration);
            Transform marker = pose == Pose.FrontRear ? frontRear :
                pose == Pose.RaisedRear ? raisedRear : raisedForward;
            Vector3 destination = transform.InverseTransformPoint(marker.position);
            float yaw = (Quaternion.Inverse(transform.rotation) * marker.rotation).eulerAngles.y;
            if (yaw > 359.9f) yaw = 0f;
            baby.transform.SetLocalPositionAndRotation(
                Vector3.Lerp(startPosition, destination, blend),
                Quaternion.Euler(0f, Mathf.Lerp(startYaw, yaw, blend), 0f));
        }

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
        }

        void LateUpdate()
        {
            if (!RolesAssigned()) return;

            // Fit the arms to the body as rendered here, including remote interpolation.
            PlaceArm(leftArm, -1f);
            PlaceArm(rightArm, 1f);
        }

        void PlaceArm(Transform arm, float side)
        {
            Vector3 shoulder = new(side * shoulderOffset.x, shoulderOffset.y, shoulderOffset.z);
            Vector3 grip = baby.transform.localPosition + new Vector3(side * gripOffset.x, gripOffset.y, gripOffset.z);
            Vector3 reach = grip - shoulder;
            arm.localPosition = (shoulder + grip) * 0.5f;
            arm.localRotation = Quaternion.FromToRotation(Vector3.up, reach);
            arm.localScale = new Vector3(0.14f, reach.magnitude, 0.14f);
        }
    }
}
