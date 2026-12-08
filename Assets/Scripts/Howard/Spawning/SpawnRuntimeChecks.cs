#if HOWARD_SPAWN_CHECKS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Howard.Interaction;
using Howard.Puzzles;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Components;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Howard.Spawning
{
    // Opt-in standalone loopback checks. No code or fixtures are included in normal players.
    public sealed class SpawnRuntimeChecks : MonoBehaviour
    {
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        PickupableItemSpawner spawner;
        NetworkManager manager;
        bool host;
        float deadline;
        int acknowledged, incomingPhase;
        bool finished;
        readonly List<Snapshot> incoming = new();
        struct Snapshot { public ulong id; public uint prefab; public Vector3 position; public Quaternion rotation; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (!Environment.GetCommandLineArgs().Contains("-spawnCheck")) return;
            var go = new GameObject("Standalone spawn checks");
            DontDestroyOnLoad(go);
            go.AddComponent<SpawnRuntimeChecks>();
        }

        void Update()
        {
            if (deadline != 0 && Time.realtimeSinceStartup > deadline)
                Fail("timeout; host=" + host + ", acknowledged=" + acknowledged + ", incoming=" + incomingPhase);
        }

        IEnumerator Start()
        {
            var args = Environment.GetCommandLineArgs();
            host = args.Contains("-spawnHost");
            bool parentHost = args.Contains("-parentHost");
            deadline = Time.realtimeSinceStartup + 180;
            manager = NetworkManager.Singleton;
            manager.GetComponent<UnityTransport>().SetConnectionData("127.0.0.1", parentHost ? (ushort)18064 : (ushort)18065, "127.0.0.1");
            Check(host ? manager.StartHost() : manager.StartClient(), "loopback transport started");
            manager.CustomMessagingManager.RegisterNamedMessageHandler("spawn-snapshot", ReceiveSnapshot);
            manager.CustomMessagingManager.RegisterNamedMessageHandler("spawn-ack", (sender, reader) =>
            {
                Check(host && manager.ConnectedClients.ContainsKey(sender), "ack from connected client");
                reader.ReadValueSafe(out int phase); acknowledged = phase;
            });
            yield return new WaitUntil(() => PartyRoleCoordinator.Instance && PartyRoleCoordinator.Instance.IsSpawned);
            var roles = PartyRoleCoordinator.Instance;
            roles.ClaimRole(host == parentHost ? PartyRole.Parent : PartyRole.Baby);
            yield return new WaitUntil(() => roles.HasBothRoles);
            if (host)
            {
                roles.SetRolesLocked(true);
                manager.SceneManager.LoadScene("Main", LoadSceneMode.Single);
            }
            yield return new WaitUntil(() => EnemyPuzzle.Active && FindFirstObjectByType<CharacterAssigner>().HasAssignedPair());
            spawner = FindFirstObjectByType<PickupableItemSpawner>();
            if (!host)
            {
                while (!finished)
                {
                    if (incomingPhase > acknowledged)
                    {
                        yield return new WaitForSeconds(.7f);
                        CheckPeerSnapshot();
                        acknowledged = incomingPhase;
                        Ack(acknowledged);
                        if (acknowledged == 4)
                        {
                            yield return PickupChecks();
                            Ack(40); // Finish observing the last throw before the host clears its object.
                        }
                    }
                    yield return null;
                }
            }
            else
            {
                foreach (var enemy in FindObjectsByType<EnemyBrain>(FindObjectsSortMode.None)) enemy.SuspendAI();
                foreach (var attack in FindObjectsByType<EnemyContactAttack>(FindObjectsSortMode.None)) attack.enabled = false;
                yield return WaitGeneration();
                Check(Items().Length == 24, "original Main Weighted Random generates 24");
                CheckLayout();
                yield return VerifyPeer(1);

                SetMode(0);
                spawner.Regenerate(); yield return WaitGeneration();
                Check(Items().Length == 18 && Entries().Cast<object>().All(e => (int)Get(e, "spawned") == 2), "legacy Fixed Counts: two of each GS prefab");
                CheckLayout(); yield return VerifyPeer(2);

                var entries = Entries();
                for (int i = 0; i < entries.Count; i++)
                {
                    Set(entries[i], "generationMode", Enum.ToObject(Get(entries[i], "generationMode").GetType(), i < 2 ? 0 : 1));
                    Set(entries[i], "fixedCount", i == 0 ? 5 : i == 1 ? 3 : 0);
                    Set(entries[i], "weight", i == 2 ? 70f : i == 3 ? 30f : 0f);
                }
                SetMode(2); Set(spawner, "totalSpawnCount", 20);
                spawner.Regenerate(); yield return WaitGeneration();
                CheckStats(8, 12, 8, 12);
                Check((int)Get(entries[0], "spawned") == 5 && (int)Get(entries[1], "spawned") == 3 &&
                      entries.Cast<object>().Skip(4).All(e => (int)Get(e, "spawned") == 0), "Mixed exact fixed quantities and zero-weight exclusion");
                CheckLayout(); yield return VerifyPeer(3);
                var layout = Items().Select(p => (p.name, p.transform.position, p.transform.rotation)).ToArray();
                var oldIds = Items().Select(p => p.NetworkObjectId).ToArray();
                spawner.Regenerate(); yield return WaitGeneration();
                CheckStats(8, 12, 8, 12);
                var regenerated = Items();
                Check(regenerated.Length == layout.Length && regenerated.Select((p, i) => p.name == layout[i].name &&
                    Vector3.Distance(p.transform.position, layout[i].position) < .03f && Quaternion.Angle(p.transform.rotation, layout[i].rotation) < 2).All(v => v),
                    "same seed reproduces prefab order and physical layout");
                Check(!regenerated.Any(p => oldIds.Contains(p.NetworkObjectId)), "regeneration removed old network objects");
                yield return VerifyPeer(4);
                yield return PickupChecks();
                yield return new WaitUntil(() => acknowledged == 40);

                Set(spawner, "totalSpawnCount", 7);
                spawner.Regenerate(); yield return null;
                Check(Items().Length == 20, "invalid fixed total preserves existing items");
                Set(spawner, "totalSpawnCount", 20);
                Set(entries[2], "weight", 0f); Set(entries[3], "weight", 0f);
                spawner.Regenerate(); yield return null;
                Check(Items().Length == 20, "missing weighted pool preserves existing items");
                Set(entries[2], "weight", 70f); Set(entries[3], "weight", 30f);

                // Turn off authored markers: all requests fail safely, weighted budget stays 12.
                foreach (var region in FindObjectsByType<ShelfSpawnSurface>(FindObjectsSortMode.None)) region.enabled = false;
                spawner.Regenerate(); yield return WaitGeneration();
                CheckStats(8, 12, 0, 0);
                Check(Items().Length == 0, "insufficient shelf space never forces invalid placements");
                yield return VerifyPeer(5);
                using (var writer = new FastBufferWriter(4, Allocator.Temp))
                {
                    writer.WriteValueSafe(-1);
                    manager.CustomMessagingManager.SendNamedMessage("spawn-snapshot", Remote(), writer, NetworkDelivery.ReliableSequenced);
                }
                yield return new WaitUntil(() => acknowledged == 6);
            }
            Debug.Log("SPAWN RUNTIME CHECKS PASSED: " + (host ? "host" : "client") + ", parentHost=" + parentHost);
            if (!host) { Ack(6); yield return new WaitForSeconds(.5f); }
            manager.Shutdown();
            yield return new WaitForSeconds(.3f);
            Application.Quit(0);
        }

        IEnumerator WaitGeneration()
        {
            yield return null;
            yield return new WaitUntil(() => !(bool)Get(spawner, "busy"));
            yield return new WaitForSeconds(.8f);
        }

        IEnumerator PickupChecks()
        {
            var director = EnemyPuzzle.Active;
            var local = FindObjectsByType<PickupInteractor>(FindObjectsSortMode.None).Single(p => p.IsOwner);
            // Use the owner's real RPCs: synthetic keyboard events are focus-dependent in batch players.
            // Server distance, aim, ownership, placement and release validation still run normally.
            for (int i = 0; i < 2; i++)
            {
                if (director.escape.parent == local)
                {
                    var carry = local.GetComponent<Howard.Player.BabyCarry>();
                    carry.GetType().GetMethod("CycleRpc", Fields).Invoke(carry, new object[] { default(RpcParams) });
                }
                yield return new WaitForSeconds(.9f);
            }
            for (int role = 0; role < 2; role++)
            {
                var actor = role == 0 ? director.escape.parent : director.escape.baby;
                var prop = Items().Where(p => p.Available && p.transform.position.y > .45f && p.transform.position.y < 2)
                    .OrderByDescending(p => p.transform.position.x).First();
                var rig = director.escape.parent;
                if (rig.IsOwner)
                {
                    rig.GetComponent<CharacterMovement>().enabled = false;
                    rig.GetComponent<CharacterController>().enabled = false;
                    var position = prop.transform.position + Vector3.right * 2.05f;
                    position.y = 1.08f;
                    var rotation = Quaternion.Euler(0, -90, 0);
                    rig.transform.SetPositionAndRotation(position, rotation);
                    rig.GetComponent<NetworkTransform>().Teleport(position, rotation, rig.transform.localScale);
                }
                yield return new WaitForSeconds(1);
                if (actor == local)
                {
                    Check(local.LocalTarget == prop, actor.name + " selects a generated Mixed item");
                    var eye = (Transform)Get(local, "eye");
                    var angles = eye.localEulerAngles;
                    local.PickupRpc(prop.NetworkObject, new Vector2(Mathf.DeltaAngle(0, angles.y), Mathf.DeltaAngle(0, angles.x)));
                    yield return new WaitUntil(() => prop.HeldBy(local));
                    Check(true, actor.name + " picked up a generated Mixed item");
                    if (host) CheckHeldRegeneration();
                    yield return new WaitForSeconds(.6f);
                    local.ThrowRpc(local.ViewCamera.transform.forward);
                    yield return new WaitUntil(() => !prop.IsHeld);
                }
                else
                {
                    yield return new WaitUntil(() => prop.IsHeld);
                    if (host) CheckHeldRegeneration();
                    yield return new WaitUntil(() => !prop.IsHeld);
                }
                yield return new WaitForSeconds(1);
                Check(prop && prop.Available, actor.name + " threw the Mixed item and both peers observed release");
            }
        }

        void CheckHeldRegeneration()
        {
            var ids = Items().Select(p => p.NetworkObjectId).ToArray();
            spawner.Regenerate();
            Check(ids.SequenceEqual(Items().Select(p => p.NetworkObjectId)), "regeneration refuses to delete a held item");
        }

        PickupItem[] Items() => PickupItem.SpawnedItems.Where(p => p && p.IsSpawned && p.name.StartsWith("GS_", StringComparison.Ordinal))
            .OrderBy(p => p.NetworkObjectId).ToArray();
        IList Entries() => (IList)Get(spawner, "prefabEntries");
        void SetMode(int value) => Set(spawner, "spawnMode", Enum.ToObject(Get(spawner, "spawnMode").GetType(), value));
        void CheckStats(long fixedCount, long weightedCount, int fixedSuccess, int weightedSuccess)
        {
            var stats = Get(spawner, "lastGeneration");
            Check((long)Get(stats, "requestedFixed") == fixedCount && (long)Get(stats, "requestedWeighted") == weightedCount &&
                  (int)Get(stats, "spawnedFixed") == fixedSuccess && (int)Get(stats, "spawnedWeighted") == weightedSuccess &&
                  (long)Get(stats, "failedFixed") == fixedCount - fixedSuccess && (long)Get(stats, "failedWeighted") == weightedCount - weightedSuccess &&
                  (int)Get(stats, "actualTotal") == fixedSuccess + weightedSuccess, "requested, successful, failed and actual generation statistics");
        }
        void CheckLayout()
        {
            var regions = FindObjectsByType<ShelfSpawnSurface>(FindObjectsSortMode.None);
            var levels = new HashSet<int>();
            foreach (var item in Items())
            {
                var box = item.GetComponent<BoxCollider>();
                Check(box && item.OwnerClientId == NetworkManager.ServerClientId, "server-owned GS box pickup");
                Vector3 bottom = box.bounds.center - Vector3.up * box.bounds.extents.y;
                var region = regions.FirstOrDefault(r =>
                {
                    Vector3 local = r.transform.InverseTransformPoint(bottom);
                    return Mathf.Abs(local.y) < .012f && Mathf.Abs(local.x) < r.size.x / 2 && Mathf.Abs(local.z) < r.size.y / 2 &&
                        r.support.Raycast(new Ray(bottom + Vector3.up * .015f, Vector3.down), out _, .03f);
                });
                Check(region, "item rests on an authored shelf level");
                levels.Add(region.level);
                foreach (var hit in Physics.OverlapBox(box.bounds.center, box.size * .49f, box.transform.rotation, ~0, QueryTriggerInteraction.Ignore))
                    Check(hit == box, "generated collider does not penetrate other geometry");
            }
            Check(levels.Count > 1, "multiple shelf elevations remain supported");
        }

        IEnumerator VerifyPeer(int phase)
        {
            var items = Items();
            using (var writer = new FastBufferWriter(4096, Allocator.Temp))
            {
                writer.WriteValueSafe(phase); writer.WriteValueSafe(items.Length);
                foreach (var item in items)
                {
                    writer.WriteValueSafe(item.NetworkObjectId); writer.WriteValueSafe(item.NetworkObject.PrefabIdHash);
                    writer.WriteValueSafe(item.transform.position); writer.WriteValueSafe(item.transform.rotation);
                }
                manager.CustomMessagingManager.SendNamedMessage("spawn-snapshot", Remote(), writer, NetworkDelivery.ReliableSequenced);
            }
            yield return new WaitUntil(() => acknowledged == phase);
        }
        ulong Remote() => manager.ConnectedClientsIds.Single(id => id != NetworkManager.ServerClientId);
        void ReceiveSnapshot(ulong sender, FastBufferReader reader)
        {
            Check(!host && sender == NetworkManager.ServerClientId, "snapshot from server");
            reader.ReadValueSafe(out int phase);
            if (phase == -1) { finished = true; return; }
            incomingPhase = phase;
            reader.ReadValueSafe(out int count); incoming.Clear();
            for (int i = 0; i < count; i++)
            {
                Snapshot value;
                reader.ReadValueSafe(out value.id); reader.ReadValueSafe(out value.prefab);
                reader.ReadValueSafe(out value.position); reader.ReadValueSafe(out value.rotation);
                incoming.Add(value);
            }
        }
        void CheckPeerSnapshot()
        {
            Check(Items().Length == incoming.Count, "peer has exact count with no duplicate items, phase " + incomingPhase);
            foreach (var item in incoming)
            {
                Check(manager.SpawnManager.SpawnedObjects.TryGetValue(item.id, out var networkObject), "same spawned network identity");
                Check(networkObject.PrefabIdHash == item.prefab && Vector3.Distance(networkObject.transform.position, item.position) < .05f &&
                      Quaternion.Angle(networkObject.transform.rotation, item.rotation) < 3, "same prefab, position and rotation on both peers");
            }
        }
        void Ack(int phase)
        {
            using var writer = new FastBufferWriter(4, Allocator.Temp);
            writer.WriteValueSafe(phase);
            manager.CustomMessagingManager.SendNamedMessage("spawn-ack", NetworkManager.ServerClientId, writer, NetworkDelivery.ReliableSequenced);
        }
        static object Get(object target, string field) => target.GetType().GetField(field, Fields).GetValue(target);
        static void Set(object target, string field, object value) => target.GetType().GetField(field, Fields).SetValue(target, value);
        static void Check(bool valid, string description)
        {
            if (!valid) Fail(description);
            Debug.Log("Spawn runtime PASS: " + description);
        }
        static void Fail(string description)
        {
            Debug.LogError("SPAWN RUNTIME CHECK FAILED: " + description);
            Application.Quit(3);
            throw new InvalidOperationException(description);
        }
    }
}
#endif
