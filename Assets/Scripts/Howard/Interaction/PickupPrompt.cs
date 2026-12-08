using System.Collections.Generic;
using TMPro;
using Howard.Puzzles;
using Unity.Netcode;
using UnityEngine;

namespace Howard.Interaction
{
    [DefaultExecutionOrder(400)]
    public class PickupPrompt : MonoBehaviour
    {
        [SerializeField] PickupInteractor parent, baby;
        [SerializeField] GameObject panel;
        [SerializeField] TMP_Text itemNameLabel, actionLabel;
        [SerializeField] PickupTargetOutline outline;
        [SerializeField] Material babyOnlyGlowMaterial;
        [SerializeField, Min(100)] float stationPanelWidth = 470;
        string lastName;
        RectTransform panelRect;
        float pickupWidth;
        PickupItem[] handEnemyPuzzleItems = System.Array.Empty<PickupItem>();
        PickupItem[] hearingEnemyPuzzleItems = System.Array.Empty<PickupItem>();
        MeshRenderer[] handEnemyPuzzleRenderers = System.Array.Empty<MeshRenderer>();
        MeshRenderer[] hearingEnemyPuzzleRenderers = System.Array.Empty<MeshRenderer>();

        void Awake()
        {
            panelRect = panel.GetComponent<RectTransform>();
            pickupWidth = panelRect.sizeDelta.x;
        }

        void OnEnable()
        {
            PickupItem.SpawnedItemsChanged += RefreshGlowGroups;
            PuzzleStation.SpawnedStationsChanged += RefreshGlowGroups;
            RefreshGlowGroups();
        }

        void LateUpdate()
        {
            DrawBabyOnlyGroupGlows();

            var source = parent && (parent.LocalTarget || parent.Station) ? parent : baby;
            var target = source ? source.LocalTarget : null;
            var station = source && source.isActiveAndEnabled && source.IsSpawned && source.IsOwner ? source.Station : null;
            bool visible = target || station;
            if (panel.activeSelf != visible) panel.SetActive(visible);
            if (!visible) return;
            float width = station ? stationPanelWidth : pickupWidth;
            if (panelRect.sizeDelta.x != width)
                panelRect.sizeDelta = new Vector2(width, panelRect.sizeDelta.y);
            var displayName = station ? station.Label(source) : target.DisplayName;
            if (lastName != displayName)
            {
                itemNameLabel.text = displayName;
                lastName = displayName;
            }
            actionLabel.text = station ? $"[{source.UseKeyLabel}] Use" : "[Left Click] Pick Up";
            outline.Draw(station ? station.renderers : target.OutlineRenderers, source.ViewCamera);
        }

        void DrawBabyOnlyGroupGlows()
        {
            var roles = PartyRoleCoordinator.Instance;
            var networkManager = NetworkManager.Singleton;
            if (!babyOnlyGlowMaterial || !baby || !baby.IsSpawned || !baby.IsOwner ||
                roles == null || !roles.IsSpawned || networkManager == null || !networkManager.IsListening ||
                roles.BabyOwnerClientId != networkManager.LocalClientId)
                return;

            if (HasHeldItem(handEnemyPuzzleItems))
                outline.Draw(handEnemyPuzzleRenderers, baby.ViewCamera, babyOnlyGlowMaterial);
            if (HasHeldItem(hearingEnemyPuzzleItems))
                outline.Draw(hearingEnemyPuzzleRenderers, baby.ViewCamera, babyOnlyGlowMaterial);
        }

        void RefreshGlowGroups()
        {
            var handPuzzleItems = new List<PickupItem>();
            var hearingPuzzleItems = new List<PickupItem>();
            var handPuzzleMeshes = new List<MeshRenderer>();
            var hearingPuzzleMeshes = new List<MeshRenderer>();
            var seenHandPuzzleMeshes = new HashSet<MeshRenderer>();
            var seenHearingPuzzleMeshes = new HashSet<MeshRenderer>();

            foreach (var pickup in PickupItem.SpawnedItems)
            {
                if (!pickup || !pickup.TryGetComponent<PuzzleItem>(out var item)) continue;
                if (item.kind == PuzzleKind.Paper || item.kind == PuzzleKind.Pen ||
                    item.kind == PuzzleKind.Circle || item.kind == PuzzleKind.Finisher)
                {
                    handPuzzleItems.Add(pickup);
                    AddRenderers(handPuzzleMeshes, seenHandPuzzleMeshes, pickup.OutlineRenderers);
                }
                else if (item.kind == PuzzleKind.Disc)
                {
                    hearingPuzzleItems.Add(pickup);
                    AddRenderers(hearingPuzzleMeshes, seenHearingPuzzleMeshes, pickup.OutlineRenderers);
                }
            }

            foreach (var station in PuzzleStation.SpawnedStations)
            {
                if (station.kind == StationKind.Book)
                    AddStationRenderers(handPuzzleMeshes, seenHandPuzzleMeshes, station);
                else if (station.kind == StationKind.Tester || station.kind == StationKind.Broadcast)
                    AddStationRenderers(hearingPuzzleMeshes, seenHearingPuzzleMeshes, station);
            }

            handEnemyPuzzleItems = handPuzzleItems.ToArray();
            hearingEnemyPuzzleItems = hearingPuzzleItems.ToArray();
            handEnemyPuzzleRenderers = handPuzzleMeshes.ToArray();
            hearingEnemyPuzzleRenderers = hearingPuzzleMeshes.ToArray();
        }

        static bool HasHeldItem(PickupItem[] items)
        {
            foreach (var pickup in items)
                if (pickup && pickup.IsHeld)
                    return true;
            return false;
        }

        static void AddStationRenderers(
            List<MeshRenderer> renderers, HashSet<MeshRenderer> seen, PuzzleStation station)
        {
            if (station.renderers != null && station.renderers.Length > 0)
                AddRenderers(renderers, seen, station.renderers);
            else
                AddRenderers(renderers, seen, station.GetComponentsInChildren<MeshRenderer>(true));
        }

        static void AddRenderers(
            List<MeshRenderer> renderers, HashSet<MeshRenderer> seen, MeshRenderer[] candidates)
        {
            if (candidates == null) return;
            foreach (var renderer in candidates)
                if (renderer && seen.Add(renderer))
                    renderers.Add(renderer);
        }

        void OnDisable()
        {
            PickupItem.SpawnedItemsChanged -= RefreshGlowGroups;
            PuzzleStation.SpawnedStationsChanged -= RefreshGlowGroups;
            lastName = null;
            if (panel != null) panel.SetActive(false);
        }
    }
}
