using Unity.Netcode;
using UnityEngine;

public class CharacterLook : NetworkBehaviour
{
    CharacterInput input;
    [SerializeField] Transform cameraPivot;
    [SerializeField] float sensitivity = 0.1f;
    [SerializeField] float maxPitch = 89f;

    [SerializeField] bool lookRelativeToBody;
    [SerializeField, Range(0f, 180f)] float maxRelativeYaw = 75f;

    float yaw;
    float pitch;
    // TODO: rotate head, pass transform to server?

    void Awake()
    {
        input = GetComponent<CharacterInput>();
    }

    void LateUpdate()
    {
        if (!IsSpawned || !IsOwner) return;

        Vector2 look = input.Look * sensitivity;
        if (lookRelativeToBody)
            yaw = Mathf.Clamp(yaw + look.x, -maxRelativeYaw, maxRelativeYaw);
        else
            transform.Rotate(Vector3.up * look.x);
        pitch = Mathf.Clamp(pitch - look.y, -maxPitch, maxPitch);
        cameraPivot.localRotation = Quaternion.Euler(pitch, yaw, 0f);
    }
}