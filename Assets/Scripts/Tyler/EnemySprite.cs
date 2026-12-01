using Unity.Netcode;
using UnityEngine;

[RequireComponent(typeof(SpriteRenderer), typeof(Animator))]
public class EnemySprite : MonoBehaviour
{
    static readonly int IsWalkingParameter = Animator.StringToHash("IsWalking");

    [SerializeField, Min(0f)] float movementThreshold = 0.05f;

    SpriteRenderer m_SpriteRenderer;
    Animator m_Animator;
    CharacterLook m_LocalPlayer;
    Vector3 m_PreviousPosition;
    bool m_HasPreviousPosition;

    void Awake()
    {
        m_SpriteRenderer = GetComponent<SpriteRenderer>();
        m_Animator = GetComponent<Animator>();
    }

    void LateUpdate()
    {
        UpdateVisibility();
        UpdateMovementAnimation();
        Billboard();
    }

    void UpdateMovementAnimation()
    {
        Vector3 currentPosition = transform.position;
        if (m_HasPreviousPosition && m_Animator != null)
        {
            Vector3 displacement = currentPosition - m_PreviousPosition;
            displacement.y = 0f;
            float speed = displacement.magnitude / Mathf.Max(Time.deltaTime, 0.0001f);
            m_Animator.SetBool(IsWalkingParameter, speed > movementThreshold);
        }

        m_PreviousPosition = currentPosition;
        m_HasPreviousPosition = true;
    }

    void UpdateVisibility()
    {
        var networkManager = NetworkManager.Singleton;
        var roles = PartyRoleCoordinator.Instance;
        m_SpriteRenderer.enabled =
            networkManager != null &&
            networkManager.IsListening &&
            roles != null &&
            roles.IsSpawned &&
            roles.HasBothRoles &&
            roles.BabyOwnerClientId == networkManager.LocalClientId;
    }

    void Billboard()
    {
        if (m_LocalPlayer == null || !m_LocalPlayer.IsSpawned || !m_LocalPlayer.IsOwner)
            m_LocalPlayer = FindLocalPlayer();

        if (m_LocalPlayer == null)
            return;

        Vector3 direction = m_LocalPlayer.transform.position - transform.position;
        direction.y = 0f;
        if (direction.sqrMagnitude < 0.0001f)
            return;

        transform.rotation = Quaternion.LookRotation(direction, Vector3.up);
    }

    static CharacterLook FindLocalPlayer()
    {
        var networkManager = NetworkManager.Singleton;
        if (networkManager == null || !networkManager.IsListening)
            return null;

        foreach (var character in FindObjectsByType<CharacterLook>())
        {
            if (character.IsSpawned && character.IsOwner)
                return character;
        }

        return null;
    }
}
