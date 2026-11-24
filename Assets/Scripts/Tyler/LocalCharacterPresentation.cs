using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class LocalCharacterPresentation : NetworkBehaviour
{
    [SerializeField] List<GameObject> activeForNonOwnerOnly = new();
    [SerializeField] List<GameObject> activeForOwnerOnly = new();

    [SerializeField] List<Renderer> visibleForNonOwnerOnly = new();

    [SerializeField] CharacterAssigner assigner;
    bool localView;

    void Awake() => ApplyPresentation(false);

    // Observe the complete pair, including changes to the other character's
    // ownership or lifetime that do not trigger an ownership callback here.
    void LateUpdate()
    {
        bool eligible = IsSpawned && IsOwner && assigner != null && assigner.HasAssignedPair();
        if (eligible != localView) ApplyPresentation(eligible);
    }

    public override void OnLostOwnership() => ApplyPresentation(false);
    public override void OnNetworkDespawn() => ApplyPresentation(false);
    void OnDisable() => ApplyPresentation(false);

    void ApplyPresentation(bool isOwner)
    {
        localView = isOwner;
        foreach (var bodyRenderer in visibleForNonOwnerOnly)
        {
            if (bodyRenderer != null)
                bodyRenderer.enabled = !isOwner;
        }

        foreach (var gameObjectToHide in activeForNonOwnerOnly)
        {
            if (gameObjectToHide != null)
            {
                gameObjectToHide.SetActive(!isOwner);
            }
        }

        foreach (var gameObjectToShow in activeForOwnerOnly)
        {
            if (gameObjectToShow != null)
            {
                gameObjectToShow.SetActive(isOwner);
            }
        }
    }
}
