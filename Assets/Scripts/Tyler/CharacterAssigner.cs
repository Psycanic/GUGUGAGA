using Unity.Netcode;
using UnityEngine;

public class CharacterAssigner : NetworkBehaviour
{
    [SerializeField] NetworkObject parent;
    [SerializeField] NetworkObject baby;

    readonly NetworkVariable<bool> m_OwnershipAssigned = new(false);

    // Check locally observed ownership as well as the server's completion flag:
    // the two ownership messages and this variable may arrive on different frames.
    public bool HasAssignedPair()
    {
        var roles = PartyRoleCoordinator.Instance;
        return IsSpawned && NetworkManager != null && NetworkManager.IsListening &&
               !NetworkManager.ShutdownInProgress && m_OwnershipAssigned.Value &&
               roles != null && roles.IsSpawned && roles.RolesLocked && roles.HasBothRoles &&
               parent != null && parent.IsSpawned && baby != null && baby.IsSpawned &&
               parent.OwnerClientId == roles.ParentOwnerClientId &&
               baby.OwnerClientId == roles.BabyOwnerClientId;
    }

    public override void OnNetworkSpawn()
    {
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;

        if (!IsServer)
        {
            return;
        }

        if (NetworkManager.SceneManager == null)
        {
            Debug.LogError("Enable NGO scene management to assign the party characters.");
            return;
        }

        NetworkManager.SceneManager.OnLoadEventCompleted += OnLoadEventCompleted;
    }

    public override void OnNetworkDespawn()
    {
        if (NetworkManager != null && NetworkManager.SceneManager != null)
        {
            NetworkManager.SceneManager.OnLoadEventCompleted -= OnLoadEventCompleted;
        }
    }

    void OnLoadEventCompleted(
        string sceneName,
        UnityEngine.SceneManagement.LoadSceneMode loadSceneMode,
        System.Collections.Generic.List<ulong> clientsCompleted,
        System.Collections.Generic.List<ulong> clientsTimedOut)
    {
        if (sceneName == "Main" && clientsTimedOut.Count == 0)
        {
            AssignOwnershipIfReady();
        }
    }

    void AssignOwnershipIfReady()
    {
        if (m_OwnershipAssigned.Value || !IsServer)
        {
            return;
        }

        if (parent == null || baby == null)
        {
            Debug.LogError("Assign the Parent and Baby NetworkObjects in CharacterAssigner.");
            return;
        }

        if (!parent.IsSpawned || !baby.IsSpawned)
        {
            return;
        }

        if (PartyRoleCoordinator.Instance == null ||
            !PartyRoleCoordinator.Instance.TryGetRoleOwners(out var parentOwner, out var babyOwner))
        {
            Debug.LogError("The party has no complete Parent/Baby role assignment.");
            return;
        }

        if (!NetworkManager.ConnectedClients.ContainsKey(parentOwner) ||
            !NetworkManager.ConnectedClients.ContainsKey(babyOwner)) return;

        if (parent.OwnerClientId != parentOwner) parent.ChangeOwnership(parentOwner);
        if (baby.OwnerClientId != babyOwner) baby.ChangeOwnership(babyOwner);
        m_OwnershipAssigned.Value = true;
    }
}