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
        enum Mode { FixedCounts, WeightedRandom }

        [Serializable] class Entry
        {
            public PickupItem prefab;
            [Min(0)] public int fixedCount = 2;
            [Min(0)] public float weight = 1;
            [NonSerialized] public SpawnPlacementValidator geometry;
            [NonSerialized] public int spawned, requested;
        }

        [Header("Spawn area (world units in the area's rotated axes)")]
        [SerializeField] Vector3 spawnAreaSize = new(2, 3, 4), spawnAreaCenterOffset;
        [SerializeField] bool drawGizmos = true;
        [SerializeField] Color gizmoColor = Color.cyan;
        [Header("Spawn configuration")]
        [SerializeField] Mode spawnMode;
        [SerializeField, Min(0)] int totalSpawnCount = 6;
        [SerializeField] List<Entry> prefabEntries = new();
        [SerializeField] bool useRandomSeed = true;
        [SerializeField] int randomSeed = 42;
        [Header("Surface placement")]
        [SerializeField] LayerMask supportSurfaceLayers = ~0;
        [Tooltip("Optional explicit board list. Empty discovers static BoxCollider top faces in the volume.")]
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

        readonly List<PickupItem> managed = new();
        bool generated, busy;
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
            generated = busy = true;
            StartCoroutine(Generate());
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

        IEnumerator Generate()
        {
            // Scene NGO objects and their colliders finish spawning before querying.
            yield return null;
            Physics.SyncTransforms();
            var surfaces = Surfaces();
            var rng = useRandomSeed ? new System.Random(randomSeed) : new System.Random(Guid.NewGuid().GetHashCode());
            double weightSum = 0;
            long fixedTotal = 0;
            foreach (var e in prefabEntries)
            {
                if (e == null) continue;
                e.requested = e.spawned = 0;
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
            int[] failures = new int[4];
            int fixedIndex = 0, budget = 0;
            for (long n = 0; n < count && surfaces.Count > 0; n++)
            {
                if (!CanManage) yield break;
                Entry e;
                if (spawnMode == Mode.WeightedRandom)
                {
                    if (weightSum <= 0) break;
                    double roll = rng.NextDouble() * weightSum;
                    e = null;
                    foreach (var candidate in prefabEntries)
                    {
                        if (candidate == null || !(candidate.weight > 0) || !float.IsFinite(candidate.weight)) continue;
                        e = candidate;
                        roll -= candidate.weight;
                        if (roll < 0) break;
                    }
                }
                else
                {
                    while (prefabEntries[fixedIndex] == null ||
                           prefabEntries[fixedIndex].requested >= prefabEntries[fixedIndex].fixedCount) fixedIndex++;
                    e = prefabEntries[fixedIndex];
                }
                e.requested++;
                for (int attempt = 0; attempt < Mathf.Clamp(maxPlacementAttempts,1,256); attempt++)
                {
                    if (++budget >= 48) { budget = 0; yield return null; Physics.SyncTransforms(); }
                    if (e.geometry == null) break;
                    var board = surfaces[rng.Next(surfaces.Count)];
                    if (!board || !board.enabled || !board.gameObject.activeInHierarchy) { failures[1]++; continue; }
                    var failure = e.geometry.Place(board, Center, Half, transform.rotation, e.prefab.transform.rotation,
                        randomYawRotation, rng, Mathf.Clamp(surfaceContactTolerance,0,0.01f),
                        Mathf.Max(0,minimumClearance), collisionLayers, out var position, out var rotation);
                    if (failure != SpawnPlacementValidator.Failure.None) { failures[(int)failure]++; continue; }
                    var item = Instantiate(e.prefab, position, rotation);
                    SceneManager.MoveGameObjectToScene(item.gameObject, gameObject.scene);
                    item.NetworkObject.Spawn(true);
                    managed.Add(item);
                    e.spawned++;
                    runtimeSpawnedCount = managed.Count;
                    Physics.SyncTransforms();
                    break;
                }
            }

            var report = new System.Text.StringBuilder($"Spawned {managed.Count}/{count}, unplaced {count-managed.Count}. Boards: {surfaces.Count}. Rejected attempts: footprint {failures[1]}, volume {failures[2]}, collision {failures[3]}.");
            foreach (var e in prefabEntries)
                if (e != null) report.Append($" {e.prefab?.name ?? "(missing)"}: {e.spawned}/{(spawnMode == Mode.FixedCounts ? Mathf.Max(0,e.fixedCount) : e.requested)}.");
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
        public void Regenerate() { if (TryClear()) Spawn(); }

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
            Gizmos.color = gizmoColor;
            Gizmos.matrix = Matrix4x4.TRS(Center,transform.rotation,Vector3.one);
            Gizmos.DrawWireCube(Vector3.zero,Half*2);
        }
    }
}
