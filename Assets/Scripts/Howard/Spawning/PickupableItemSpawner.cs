using System;
using System.Collections;
using System.Collections.Generic;
using Howard.Interaction;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Howard.Spawning
{
    [RequireComponent(typeof(NetworkObject))]
    public class PickupableItemSpawner : NetworkBehaviour
    {
        enum Mode { FixedCounts = 0, WeightedRandom = 1, Mixed = 2 }
        enum EntryGenerationMode { FixedCount = 0, WeightedRandom = 1 }

        [Serializable] class Entry
        {
            public PickupItem prefab;
            [Tooltip("Used only in Mixed mode. Fixed entries are processed before any weighted selections.")]
            [InspectorName("Entry Generation Mode")] public EntryGenerationMode generationMode;
            [Tooltip("Requested quantity. Placement can fail when no valid physical shelf space remains.")]
            [Min(0)] public int fixedCount = 2;
            [Tooltip("Relative selection weight, not a guaranteed final percentage. Zero is never selected.")]
            [Min(0)] public float weight = 1;
            [NonSerialized] public SpawnPlacementValidator geometry;
            [NonSerialized] public int spawned, requested;
        }

        [Serializable] class SpawnStatistics
        {
            public long requestedTotal, requestedFixed, requestedWeighted;
            public int spawnedFixed, spawnedWeighted;
            public long failedFixed, failedWeighted;
            public int actualTotal;
        }

        [Header("Spawn area (world units in the area's rotated axes)")]
        [SerializeField] Vector3 spawnAreaSize = new(2, 3, 4), spawnAreaCenterOffset;
        [SerializeField] bool drawGizmos = true;
        [SerializeField] Color gizmoColor = Color.cyan;
        [Header("Spawn configuration")]
        [Tooltip("Mixed places fixed items first, then fills the remaining requested slots using weighted entries.")]
        [SerializeField] Mode spawnMode;
        [Tooltip("Weighted Random target, or Mixed total including configured fixed quantities. Failed fixed placements are not replaced.")]
        [SerializeField, Min(0)] int totalSpawnCount = 6;
        [SerializeField] List<Entry> prefabEntries = new();
        [SerializeField] bool useRandomSeed = true;
        [SerializeField] int randomSeed = 42;
        [Header("Surface placement")]
        [SerializeField] LayerMask supportSurfaceLayers = ~0;
        [Tooltip("Optional container of authored shelf regions. When assigned, its regions replace the legacy spawn volume and boards.")]
        [SerializeField] Transform shelfRegions;
        [Tooltip("Legacy board list. Empty discovers static BoxCollider top faces in the volume.")]
        [SerializeField] BoxCollider[] boards = Array.Empty<BoxCollider>();
        [SerializeField, Range(0, 45)] float maximumSurfaceSlope = 5;
        [SerializeField, Range(0, 0.01f)] float surfaceContactTolerance = 0.001f;
        [SerializeField] bool randomYawRotation = true;
        [Header("Collision validation")]
        [Tooltip("Layers requiring extra clearance. Other solid layers still block physical overlap.")]
        [SerializeField] LayerMask collisionLayers = ~0;
        [SerializeField, Min(0)] float minimumClearance = 0.04f;
        [SerializeField, Range(1, 256)] int maxPlacementAttempts = 32;
        [Header("Lifecycle")]
        [SerializeField] bool spawnAutomatically = true;
        [Tooltip("Live server count; maintained by the spawner.")]
        [SerializeField] int runtimeSpawnedCount;
        [Tooltip("Last generation diagnostics, maintained by the server. Requested counts include items that did not fit.")]
        [SerializeField] SpawnStatistics lastGeneration = new();

        readonly List<PickupItem> managed = new();
        bool generated, busy;
#if HOWARD_PUZZLE_CHECKS
        internal bool IsGenerating => busy;
        internal int VerifiedPeerPhase { get; private set; }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        internal void ConfirmShelfCheckRpc(int phase) => VerifiedPeerPhase = phase;
#endif
        Vector3 Center => transform.TransformPoint(spawnAreaCenterOffset);
        Vector3 Half => Vector3.Max(spawnAreaSize, Vector3.zero) / 2;
        bool CanManage => Application.isPlaying && IsSpawned && IsServer && !NetworkManager.ShutdownInProgress;

        public override void OnNetworkSpawn()
        {
            if (IsServer && spawnAutomatically) Spawn();
        }

        [ContextMenu("Spawn items (server Play Mode)")]
        public void Spawn()
        {
            if (!CanManage || generated || busy) return;
            if (!ValidateMixedForSpawn()) return;
            generated = busy = true;
            StartCoroutine(Generate());
        }

        // Legacy modes deliberately ignore generationMode and keep their original selection order.
        bool IsFixed(Entry entry) => spawnMode == Mode.FixedCounts ||
            (spawnMode == Mode.Mixed && entry.generationMode == EntryGenerationMode.FixedCount);

        Entry SelectEntry(long request, long fixedTotal, double weightSum, ref int fixedIndex, System.Random rng)
        {
            if (spawnMode == Mode.WeightedRandom || (spawnMode == Mode.Mixed && request >= fixedTotal))
            {
                if (weightSum <= 0) return null;
                double roll = rng.NextDouble() * weightSum;
                Entry selected = null;
                foreach (var candidate in prefabEntries)
                {
                    if (candidate == null || !(candidate.weight > 0) || !float.IsFinite(candidate.weight)) continue;
                    if (spawnMode == Mode.Mixed && candidate.generationMode != EntryGenerationMode.WeightedRandom) continue;
                    selected = candidate;
                    roll -= candidate.weight;
                    if (roll < 0) break;
                }
                return selected;
            }
            while (prefabEntries[fixedIndex] == null ||
                   (spawnMode == Mode.Mixed && !IsFixed(prefabEntries[fixedIndex])) ||
                   prefabEntries[fixedIndex].requested >= prefabEntries[fixedIndex].fixedCount) fixedIndex++;
            return prefabEntries[fixedIndex];
        }

        string MixedConfigurationError(bool validatePrefabs, out long fixedTotal, out double weightSum)
        {
            fixedTotal = 0;
            weightSum = 0;
            if (totalSpawnCount < 0) return "Total Spawn Count must be nonnegative.";
            if (prefabEntries == null) return "Prefab Entries list is missing.";
            for (int i = 0; i < prefabEntries.Count; i++)
            {
                var entry = prefabEntries[i];
                string label = $"Entry {i + 1} ({entry?.prefab?.name ?? "missing prefab"})";
                if (entry == null || !entry.prefab) return $"{label}: assign a pickupable prefab.";
                if (entry.fixedCount < 0) return $"{label}: Fixed Count must be nonnegative.";
                if (entry.weight < 0 || !float.IsFinite(entry.weight))
                    return $"{label}: Weight must be finite and nonnegative.";
                switch (entry.generationMode)
                {
                    case EntryGenerationMode.FixedCount: fixedTotal += entry.fixedCount; break;
                    case EntryGenerationMode.WeightedRandom: weightSum += entry.weight; break;
                    default: return $"{label}: unknown Entry Generation Mode.";
                }
                if (!validatePrefabs) continue;
                if (entry.prefab.gameObject.scene.IsValid() || entry.prefab.transform.parent != null ||
                    !entry.prefab.enabled || !entry.prefab.gameObject.activeSelf ||
                    !entry.prefab.TryGetComponent<NetworkObject>(out _) ||
                    !entry.prefab.TryGetComponent<NetworkTransform>(out _))
                    return $"{label}: use an active prefab with PickupItem, NetworkObject and NetworkTransform on its root.";
                if (!NetworkManager.NetworkConfig.Prefabs.Contains(entry.prefab.gameObject))
                    return $"{label}: prefab is not registered in NGO NetworkPrefabs.";
                entry.geometry = SpawnPlacementValidator.Measure(entry.prefab.gameObject);
                if (entry.geometry == null) return $"{label}: unsupported collider geometry or missing root Rigidbody.";
            }
            if (fixedTotal > totalSpawnCount)
                return $"Configured Fixed Count total {fixedTotal} exceeds Total Spawn Count {totalSpawnCount}.";
            if (fixedTotal < totalSpawnCount && weightSum <= 0)
                return $"{totalSpawnCount - fixedTotal} remaining slots require at least one valid Weighted Random entry with positive Weight.";
            return null;
        }

        bool ValidateMixedForSpawn()
        {
            if (spawnMode != Mode.Mixed) return true;
            var error = MixedConfigurationError(true, out _, out _);
            if (error == null) return true;
            Debug.LogError($"Mixed spawn configuration: {error} No items spawned.", this);
            return false;
        }

        void OnValidate()
        {
            if (spawnMode != Mode.Mixed) return;
            var error = MixedConfigurationError(false, out _, out _);
            if (error != null) Debug.LogWarning($"Mixed spawn configuration: {error}", this);
        }

        List<BoxCollider> Surfaces()
        {
            Collider[] candidates = boards.Length == 0
                ? Physics.OverlapBox(Center, Half, transform.rotation, supportSurfaceLayers, QueryTriggerInteraction.Ignore)
                : boards;
            var result = new List<BoxCollider>();
            foreach (var candidate in candidates)
            {
                if (!(candidate is BoxCollider b) || !b.enabled || b.isTrigger || !b.gameObject.activeInHierarchy ||
                    b.gameObject.scene != gameObject.scene || b.attachedRigidbody != null ||
                    b.GetComponentInParent<PickupItem>() != null || b.GetComponentInParent<PlayerSignals>() != null ||
                    (supportSurfaceLayers.value & (1 << b.gameObject.layer)) == 0 ||
                    !SpawnPlacementValidator.Orthogonal(b.transform) ||
                    Vector3.Angle(b.transform.up, Vector3.up) > maximumSurfaceSlope) continue;
                Vector3 size = Vector3.Scale(b.size, b.transform.lossyScale);
                if (size.y > Mathf.Min(size.x,size.z) || result.Contains(b)) continue;
                result.Add(b);
            }
            // Physics overlap ordering is unspecified. Hierarchy order is stable across runs.
            result.Sort((a,b) => string.CompareOrdinal(HierarchyKey(a), HierarchyKey(b)));
            return result;
        }

        static string HierarchyKey(BoxCollider b)
        {
            string key = Array.IndexOf(b.GetComponents<BoxCollider>(), b).ToString();
            for (var t = b.transform; t != null; t = t.parent) key = t.GetSiblingIndex()+"/"+key;
            return key;
        }

        int SelectRegion(ShelfSpawnSurface[] regions, int[] occupancy, Dictionary<int, int> levelCounts,
            List<int> candidates, int attempt, System.Random rng)
        {
            if (attempt == 0 || candidates.Count == 0)
            {
                candidates.Clear();
                for (int i = 0; i < regions.Length; i++)
                {
                    var region = regions[i];
                    if (!region.Usable || (region.capacity > 0 && occupancy[i] >= region.capacity)) continue;
                    if ((supportSurfaceLayers.value & (1 << region.support.gameObject.layer)) != 0 &&
                        Vector3.Angle(region.transform.up, Vector3.up) <= maximumSurfaceSlope) candidates.Add(i);
                }
            }
            // Sample uniformly among equally stocked bays on the least stocked level.
            // Remove a failed candidate for this pass so another board gets a chance.
            int selected = -1, bestLevel = int.MaxValue, bestBay = int.MaxValue, ties = 0;
            foreach (int i in candidates)
            {
                int stock = levelCounts[regions[i].level];
                if (stock > bestLevel || (stock == bestLevel && occupancy[i] > bestBay)) continue;
                if (stock < bestLevel || occupancy[i] < bestBay) ties = 0;
                bestLevel = stock;
                bestBay = occupancy[i];
                if (rng.Next(++ties) == 0) selected = i;
            }
            candidates.Remove(selected);
            return selected;
        }

        IEnumerator Generate()
        {
            // Scene NGO objects and their colliders finish spawning before querying.
            yield return null;
            Physics.SyncTransforms();
            var surfaces = shelfRegions ? new List<BoxCollider>() : Surfaces();
            var regions = shelfRegions ? shelfRegions.GetComponentsInChildren<ShelfSpawnSurface>() : Array.Empty<ShelfSpawnSurface>();
            var occupancy = new int[regions.Length];
            var levelCounts = new Dictionary<int, int>();
            var candidates = new List<int>(regions.Length);
            foreach (var region in regions) levelCounts[region.level] = 0;
            var rng = useRandomSeed ? new System.Random(randomSeed) : new System.Random(Guid.NewGuid().GetHashCode());
            double weightSum = 0;
            long fixedTotal = 0;
            foreach (var e in prefabEntries)
            {
                if (e == null) continue;
                e.requested = e.spawned = 0;
                if (spawnMode == Mode.Mixed)
                {
                    if (IsFixed(e)) fixedTotal += e.fixedCount;
                    else weightSum += e.weight;
                    continue; // Geometry was validated before starting or clearing managed items.
                }
                e.geometry = null;
                fixedTotal += Mathf.Max(0, e.fixedCount);
                if (e.weight < 0 || !float.IsFinite(e.weight)) Debug.LogWarning("Invalid spawn weight excluded.", this);
                else weightSum += e.weight;
                if (e.prefab == null || !e.prefab.TryGetComponent<NetworkTransform>(out _))
                    Debug.LogWarning($"Missing pickup prefab or NetworkTransform: {e.prefab}", this);
                else if (!NetworkManager.NetworkConfig.Prefabs.Contains(e.prefab.gameObject))
                    Debug.LogWarning($"Unregistered network prefab: {e.prefab.name}", this);
                else
                {
                    e.geometry = SpawnPlacementValidator.Measure(e.prefab.gameObject);
                    if (e.geometry == null) Debug.LogWarning($"Unsupported collider geometry on {e.prefab.name}", this);
                }
            }

            long count = spawnMode == Mode.FixedCounts ? fixedTotal : Mathf.Max(0,totalSpawnCount);
            lastGeneration = new SpawnStatistics
            {
                requestedTotal = count,
                requestedFixed = spawnMode == Mode.WeightedRandom ? 0 : fixedTotal,
                requestedWeighted = spawnMode == Mode.FixedCounts ? 0 : count - (spawnMode == Mode.Mixed ? fixedTotal : 0)
            };
            int[] failures = new int[4];
            int fixedIndex = 0, budget = 0;
            for (long n = 0; n < count && (surfaces.Count > 0 || regions.Length > 0); n++)
            {
                if (!CanManage) yield break;
                var e = SelectEntry(n, fixedTotal, weightSum, ref fixedIndex, rng);
                if (e == null) break;
                e.requested++;
                for (int attempt = 0; attempt < Mathf.Clamp(maxPlacementAttempts,1,256); attempt++)
                {
                    if (++budget >= 48)
                    {
                        budget = 0;
                        yield return null;
                        if (!CanManage) yield break;
                        Physics.SyncTransforms();
                    }
                    if (e.geometry == null) break;
                    ShelfSpawnSurface region = null;
                    BoxCollider board = null;
                    int selected = -1;
                    if (shelfRegions)
                    {
                        selected = SelectRegion(regions, occupancy, levelCounts, candidates, attempt, rng);
                        if (selected < 0) break;
                        region = regions[selected];
                    }
                    else
                    {
                        board = surfaces[rng.Next(surfaces.Count)];
                        if (!board || !board.enabled || !board.gameObject.activeInHierarchy) { failures[1]++; continue; }
                    }
                    var failure = e.geometry.Place(board, region, Center, Half, transform.rotation, e.prefab.transform.rotation,
                        randomYawRotation, rng, Mathf.Clamp(surfaceContactTolerance,0,0.01f),
                        Mathf.Max(0,minimumClearance), collisionLayers, out var position, out var rotation);
                    if (failure != SpawnPlacementValidator.Failure.None) { failures[(int)failure]++; continue; }
                    var item = Instantiate(e.prefab, position, rotation);
                    SceneManager.MoveGameObjectToScene(item.gameObject, gameObject.scene);
                    item.NetworkObject.Spawn(true);
                    managed.Add(item);
                    if (region) { occupancy[selected]++; levelCounts[region.level]++; }
                    e.spawned++;
                    if (IsFixed(e)) lastGeneration.spawnedFixed++;
                    else lastGeneration.spawnedWeighted++;
                    runtimeSpawnedCount = managed.Count;
                    Physics.SyncTransforms();
                    break;
                }
            }

            lastGeneration.actualTotal = managed.Count;
            lastGeneration.failedFixed = lastGeneration.requestedFixed - lastGeneration.spawnedFixed;
            lastGeneration.failedWeighted = lastGeneration.requestedWeighted - lastGeneration.spawnedWeighted;
            var report = new System.Text.StringBuilder($"Spawned {managed.Count}/{count}, unplaced {count-managed.Count}. " +
                $"Fixed: requested {lastGeneration.requestedFixed}, spawned {lastGeneration.spawnedFixed}, failed {lastGeneration.failedFixed}. " +
                $"Weighted: requested {lastGeneration.requestedWeighted}, spawned {lastGeneration.spawnedWeighted}, failed {lastGeneration.failedWeighted}. " +
                $"Boards/regions: {surfaces.Count + regions.Length}. Rejected attempts: footprint {failures[1]}, volume {failures[2]}, collision {failures[3]}.");
            foreach (var e in prefabEntries)
                if (e != null) report.Append($" {e.prefab?.name ?? "(missing)"}: {e.spawned}/{(IsFixed(e) ? Mathf.Max(0,e.fixedCount) : e.requested)}.");
            Debug.Log(report.ToString(), this);
            busy = false;
        }

        void LateUpdate()
        {
            if (!IsSpawned || !IsServer) return;
            managed.RemoveAll(item => item == null || !item.IsSpawned);
            runtimeSpawnedCount = managed.Count;
        }

        [ContextMenu("Clear managed items (server Play Mode)")]
        public void ClearItems() => TryClear();

        bool TryClear()
        {
            if (!CanManage || busy) return false;
            foreach (var item in managed)
                if (item && item.IsSpawned && item.IsHeld)
                {
                    Debug.LogWarning("Release all items from this spawn area before clearing or regenerating.",this);
                    return false;
                }
            foreach (var item in managed)
                if (item && item.IsSpawned) item.NetworkObject.Despawn(true);
            managed.Clear();
            runtimeSpawnedCount = 0;
            generated = false;
            return true;
        }

        [ContextMenu("Regenerate managed items (server Play Mode)")]
        public void Regenerate()
        {
            if (!CanManage || busy || !ValidateMixedForSpawn()) return;
            if (TryClear()) Spawn();
        }

        public override void OnNetworkDespawn()
        {
            StopAllCoroutines();
            managed.Clear();
            generated = busy = false;
            runtimeSpawnedCount = 0;
        }

        void OnDrawGizmos()
        {
            if (!drawGizmos) return;
            if (shelfRegions)
            {
                foreach (var region in shelfRegions.GetComponentsInChildren<ShelfSpawnSurface>()) region.DrawRegion();
                return;
            }
            Gizmos.color = gizmoColor;
            Gizmos.matrix = Matrix4x4.TRS(Center,transform.rotation,Vector3.one);
            Gizmos.DrawWireCube(Vector3.zero,Half*2);
        }
    }
}
