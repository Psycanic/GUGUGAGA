#if HOWARD_PUZZLE_CHECKS
using System;
using System.Collections;
using System.Linq;
using Howard.Interaction;
using Howard.Progression;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.AI;

namespace Howard.Puzzles
{
    // Compiled exclusively into the dedicated loopback check player.
    public class PuzzleNetworkChecks : MonoBehaviour
    {
        int housePeerPhase;
        bool host;
        float deadline;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            var args = Environment.GetCommandLineArgs();
            if (!args.Contains("-puzzleHost") && !args.Contains("-puzzleClient")) return;
            var go = new GameObject("Puzzle integration checks");
            DontDestroyOnLoad(go);
            go.AddComponent<PuzzleNetworkChecks>();
        }

        void Update()
        {
            if (deadline != 0 && Time.realtimeSinceStartup > deadline)
            {
                Debug.LogError("PUZZLE CHECK TIMEOUT");
                Application.Quit(2);
            }
        }

        IEnumerator Start()
        {
            var args = Environment.GetCommandLineArgs();
            host = args.Contains("-puzzleHost");
            bool parentHost = args.Contains("-parentHost");
            deadline = Time.realtimeSinceStartup + 70;
            var nm = NetworkManager.Singleton;
            var transport = nm.GetComponent<UnityTransport>();
            transport.SetConnectionData("127.0.0.1", parentHost ? (ushort)17964 : (ushort)17965, "127.0.0.1");
            Check(host ? nm.StartHost() : nm.StartClient(),"transport started");
            yield return new WaitUntil(()=>PartyRoleCoordinator.Instance && PartyRoleCoordinator.Instance.IsSpawned);
            var roles = PartyRoleCoordinator.Instance;
            roles.ClaimRole(host == parentHost ? PartyRole.Parent : PartyRole.Baby);
            yield return new WaitUntil(()=>roles.HasBothRoles);
            if (host)
            {
                roles.SetRolesLocked(true);
                nm.SceneManager.LoadScene("Main",LoadSceneMode.Single);
            }
            yield return new WaitUntil(()=>EnemyPuzzle.Active && FindFirstObjectByType<CharacterAssigner>().HasAssignedPair());
            var d = EnemyPuzzle.Active;
            d.debugLogging = true;
            var local = FindObjectsByType<PickupInteractor>(FindObjectsSortMode.None).Single(p=>p.IsOwner);
            Debug.Log("Assigned local role: "+local.name);
            yield return new WaitForSeconds(.25f);
            Check(FindObjectsByType<AudioListener>(FindObjectsSortMode.None).Count(l=>l.enabled)==1,"one local listener");
            if (args.Contains("-house"))
            {
                nm.CustomMessagingManager.RegisterNamedMessageHandler("house-check-phase", (_, reader) =>
                {
                    reader.ReadValueSafe(out housePeerPhase);
                });
                yield return HouseChecks(d, local);
                yield return MeetPeer(4);
                nm.CustomMessagingManager.UnregisterNamedMessageHandler("house-check-phase");
                Debug.Log("HOUSE CHECKS COMPLETE " + local.name);
                if (host) yield return new WaitUntil(() => nm.ConnectedClientsIds.Count == 1);
                else yield return new WaitForSeconds(.5f);
                nm.Shutdown();
                yield return new WaitForSeconds(.4f);
                Application.Quit(0);
                yield break;
            }
            if (args.Contains("-cdAudio"))
            {
                deadline = Time.realtimeSinceStartup + 140;
                // Fix the Ear in a clear projectile lane for the post-broadcast finishing check.
                if (host)
                {
                    Check(NavMesh.SamplePosition(new Vector3(10, 0, -5), out var lane, 2, NavMesh.AllAreas) &&
                        d.ear.Agent.Warp(lane.position), "open CD regression firing lane");
                    d.ear.Agent.isStopped = true;
                }
                yield return DiscAudioChecks.Run(d, local);
                if (host)
                {
                    yield return new WaitForSeconds(.5f);
                    var finisher = FindObjectsByType<PuzzleItem>().Single(i => i.kind == PuzzleKind.Finisher);
                    yield return Shoot(d.escape.parent, finisher.GetComponent<PickupItem>(), d.ear);
                }
                yield return new WaitUntil(() => d.ear.GetComponent<EnemySequence>().Phase == EnemyPhase.Dying);
                yield return new WaitUntil(() => !d.ear.IsSpawned);
                yield return new WaitUntil(() => FindObjectsByType<PuzzleItem>().Any(i => i.kind == PuzzleKind.Fragment));
                Check(d.hand.IsSpawned, "finishing the sleeping Ear drops its fragment");
                Debug.Log("CD AUDIO CHECKS COMPLETE " + local.name);
                if (!host) yield return new WaitForSeconds(1);
                else yield return new WaitUntil(() => nm.ConnectedClientsIds.Count == 1);
                nm.Shutdown();
                yield return new WaitForSeconds(.4f);
                Application.Quit(0);
                yield break;
            }
            CheckImportedArt(d, local);
            if (host && !args.Contains("-gsShelf")) yield return StoreCollisionChecks(d);
            var mix = FindFirstObjectByType<Howard.Audio.AudioManager>().mixer;
            foreach (var group in new[]{"Master","Music","SFX","Ambient","Voice"})
            {
                Check(mix.GetFloat(group,out float previous) && mix.SetFloat(group,-9) &&
                    mix.GetFloat(group,out float actual) && Mathf.Abs(actual+9)<.01f,"mixer volume "+group);
                mix.SetFloat(group,previous);
            }
            if (args.Contains("-gsShelf"))
            {
                yield return ShelfChecks(local, d, parentHost);
                Debug.Log("NETWORK SHELF CHECKS COMPLETE " + (host ? "host" : "client"));
                if (!host) yield return new WaitForSeconds(1);
                else yield return new WaitUntil(() => nm.ConnectedClientsIds.Count == 1);
                nm.Shutdown();
                yield return new WaitForSeconds(.4f);
                Application.Quit(0);
                yield break;
            }
            var earSequence = d.ear.GetComponent<EnemySequence>();
            var tester = FindObjectsByType<PuzzleStation>(FindObjectsSortMode.None).Single(s=>s.kind==StationKind.Tester);
            var broadcast = FindObjectsByType<PuzzleStation>(FindObjectsSortMode.None).Single(s=>s.kind==StationKind.Broadcast);
            Check(d.book.ritualClip && d.book.ritualClip.name=="DrawTalisman","authored drawing clip");
            if (host) SoundBus.Emit(d.ear.transform.position, 4, .5f, SoundBus.NoiseType.Footstep);
            yield return new WaitUntil(() => earSequence.warningStarts > 0);
            Check(earSequence.warningStarts == 1, "one Hear No Evil warning on investigation");
            yield return DuckCheck(local,host,d);
            var remote = FindObjectsByType<PickupInteractor>(FindObjectsSortMode.None).Single(p=>p.OwnerClientId != NetworkManager.ServerClientId);
            yield return new WaitForSeconds(1);
            var aim = new Vector2(0, 32);
            var direction = remote.transform.rotation * Quaternion.Euler(aim.y, aim.x, 0) * Vector3.forward;
            d.book.transform.position = remote.ViewCamera.transform.position + direction * 1.75f;
            Physics.SyncTransforms();
            if (!host)
            {
                while (!d.Knowledge.Value)
                {
                    local.UseRpc(d.book.NetworkObject, d.book.Revision, aim);
                    yield return new WaitForSeconds(.15f);
                }
                Check(true,"client received ritual knowledge");
                yield return new WaitUntil(()=>!d.paper.gameObject.activeSelf);
                yield return new WaitUntil(()=>FindObjectsByType<PuzzleItem>(FindObjectsSortMode.None).Count(i=>i.kind==PuzzleKind.Circle)==2);
                Check(nm.IsConnectedClient,"client sees consumed paper and crafted circle");
                if (!parentHost)
                {
                    var made = FindObjectsByType<PuzzleItem>(FindObjectsSortMode.None).Single(i=>i.kind==PuzzleKind.Circle && i!=d.practiceCircle);
                    yield return OwnerThrow(local,made.GetComponent<PickupItem>());
                }
                yield return new WaitUntil(()=>d.hand.GetComponent<EnemySequence>().Phase==EnemyPhase.Dying);
                Check(d.hand.IsSpawned,"client sees Hand dying before removal");
                yield return new WaitForSeconds(.18f);
                Check(d.hand.GetComponentInChildren<Animator>().GetCurrentAnimatorStateInfo(0).IsName("Base Layer.HandEnemyDeath"),"Hand recorded death state");
                yield return new WaitUntil(()=>!d.hand.gameObject.activeSelf);
                Check(!d.hand.IsSpawned,"client sees defeated Hand");
                yield return new WaitUntil(()=>broadcast.speaker.clip && broadcast.speaker.clip == d.ClipAt(Array.FindIndex(d.discs, d.Correct)));
                Check(broadcast.speaker.spatialBlend==1,"client resolves the correct broadcast track on its spatial source");
                yield return new WaitUntil(()=>earSequence.Phase==EnemyPhase.Sleeping);
                Check(d.ear.IsSpawned,"client sees sleeping Ear");
                yield return new WaitUntil(()=>broadcast.Prompt=="Broadcast Complete" && !d.ear.gameObject.activeSelf);
                Check(!d.ear.IsSpawned,"client sees finished Ear");
                yield return new WaitUntil(()=>d.escape.Unlocked);
                yield return WalkToExit(d,local);
                Check(d.escape.Collected.Value==2,"client sees shared escape progress");
                yield return FloorCheck(d,local,host);
            }
            else
            {
                Check(!d.CanCraft(local),"new session begins with crafting locked");
                for (int attempt = 0; !d.Knowledge.Value; attempt++)
                {
                    var origin = remote.ViewCamera.transform.position;
                    var forward = remote.transform.rotation * Quaternion.Euler(aim.y,aim.x,0) * Vector3.forward;
                    d.book.transform.position = origin + forward * 1.75f;
                    Physics.SyncTransforms();
                    if (attempt == 10)
                        Debug.Log("Check sight line: "+string.Join(", ",Physics.RaycastAll(origin,forward,3).Select(h=>h.collider.name)));
                    yield return new WaitForSeconds(.08f);
                }
                Check(true,"remote owner read book through validated RPC");
                var paper = d.paper.GetComponent<PickupItem>();
                var pen = d.pen.GetComponent<PickupItem>();
                var players = FindObjectsByType<PickupInteractor>(FindObjectsSortMode.None);
                var parent = players.Single(p=>p.GetComponent<Howard.Player.BabyCarry>());
                var baby = players.Single(p=>p!=parent);
                // Bring the book to the assigned pair for deterministic checks without simulating locomotion.
                var at = parent.transform.position + parent.transform.forward * 2f;
                d.book.transform.position = new Vector3(at.x, .04f, at.z);
                Physics.SyncTransforms();
                
                Check(d.NextStep(parent)==RitualStep.NeedPaper,"out-of-range paper rejected");
                d.pen.transform.position = parent.transform.position+Vector3.right*8;
                Check(parent.TakeItem(paper) && !d.CanCraft(parent),"missing pen rejects craft");
                d.pen.transform.position = d.book.transform.position+Vector3.right*.6f;
                Check(d.CanCraft(parent),"held paper and nearby loose pen qualify");
                Check(baby.TakeItem(pen),"Baby picks up pen");
                yield return null;
                Check(d.CanCraft(parent),"held paper and teammate's pen qualify");
                if (parentHost)
                {
                    d.book.duration = .7f;
                    d.book.Use(parent);
                    yield return new WaitForSeconds(.15f);
                    Check(d.book.speaker.clip==d.book.ritualClip && paper.IsSpawned,"ritual starts at the book before consumption");
                    pen.Release(Vector3.zero,0);
                    baby.Forget(pen);
                    pen.GetComponent<Rigidbody>().position = parent.transform.position+Vector3.right*7;
                    yield return new WaitForSeconds(.15f);
                    Check(!d.book.speaker.isPlaying && paper.IsSpawned,"removing a material cancels ritual playback");
                    Check(baby.TakeItem(pen),"recover material after cancellation");
                }
                d.book.duration = .2f;
                d.book.Use(parent);
                d.book.Use(baby);
                yield return new WaitForSeconds(.5f);
                Debug.Log($"After craft: paper={paper.IsSpawned}, penHeld={pen.IsHeld}, parentHeld={parent.Held}, babyHeld={baby.Held}, book={d.book.Label(parent)}, station={d.book.Revision}");
                Check(!paper.IsSpawned && pen.IsHeld && baby.Held==pen && !parent.Held,"only paper consumed");
                var circles = FindObjectsByType<PuzzleItem>(FindObjectsSortMode.None).Where(i=>i.kind==PuzzleKind.Circle).ToArray();
                Check(circles.Length==2,"simultaneous craft produces one circle");
                var made = circles.Single(i=>i!=d.practiceCircle).GetComponent<PickupItem>();
                var handPoint = parent.transform.position + parent.transform.forward * 3.2f;
                Check(UnityEngine.AI.NavMesh.SamplePosition(handPoint,out var hit,3,UnityEngine.AI.NavMesh.AllAreas),"navigable Hand test position");
                d.hand.Agent.Warp(hit.position);
                d.hand.Agent.isStopped = true;
                var sprite = d.hand.GetComponentInChildren<SpriteRenderer>();
                var trigger = d.hand.GetComponent<CapsuleCollider>();
                Physics.SyncTransforms();
                Check(trigger.bounds.Contains(sprite.transform.position), "Hand artwork is centered inside the physical target");
                if (parentHost) yield return OwnerThrow(parent,made);
                yield return new WaitUntil(()=>!d.hand.IsSpawned);
                Check(!d.hand.gameObject.activeSelf,"crafted projectile defeated Hand");
                var tool = FindObjectsByType<PuzzleItem>(FindObjectsSortMode.None).Single(i=>i.kind==PuzzleKind.Finisher).GetComponent<PickupItem>();
                // Put the Ear in an open firing lane, away from wandering shelf aisles.
                // Both accepted and rejected projectiles still have to hit its live collider.
                Check(UnityEngine.AI.NavMesh.SamplePosition(new Vector3(10, 0, -5), out var earLane, 2,
                    UnityEngine.AI.NavMesh.AllAreas) && d.ear.Agent.Warp(earLane.position), "open Ear test lane");
                d.ear.Agent.isStopped=true;
                yield return Shoot(parent,tool,d.ear);
                Check(earSequence.Phase==EnemyPhase.Alive,"finishing item cannot defeat awake Ear");
                var correct = d.discs.Single(i=>d.Correct(i));
                tester.duration = broadcast.duration = .2f;
                foreach (var disc in d.discs.Where(i => i != correct).Append(correct))
                {
                    var item = disc.GetComponent<PickupItem>();
                    Check(parent.TakeItem(item),"disc pickup");
                    tester.Use(parent);
                    tester.Use(parent);
                    Check(tester.Prompt=="Testing CD…","no result before test finishes");
                    yield return new WaitForSeconds(.08f);
                    var expected = d.ClipAt(Array.IndexOf(d.discs, disc));
                    Check(expected && tester.speaker.clip==expected && tester.speaker.spatialBlend==1,"selected track assigned to spatial tester");
                    yield return new WaitForSeconds(.32f);
                    Check(tester.Prompt == "Test Complete · Retrieve CD","finished test offers retrieval without revealing the answer");
                    tester.Use(parent);
                    Check(parent.Held==item,"retrieved original CD");
                    broadcast.Use(parent);
                    broadcast.Use(parent);
                    yield return new WaitForSeconds(.4f);
                    if(disc!=correct)
                    {
                        Check(d.ear.IsSpawned,"incorrect broadcast harmless");
                        broadcast.Use(parent);
                        item.Release(Vector3.zero,0);
                        parent.Forget(item);
                    }
                }
                Check(d.ear.IsSpawned && earSequence.Phase==EnemyPhase.Sleeping && !d.ear.Agent.enabled,"broadcast sleeps Ear and stops AI");
                var wrong = d.practiceCircle.GetComponent<PickupItem>();
                yield return Shoot(parent,wrong,d.ear);
                Check(earSequence.Phase==EnemyPhase.Sleeping,"ordinary finishing hit rejected");
                yield return Shoot(parent,tool,d.ear);
                Check(d.ear.IsSpawned && earSequence.Phase==EnemyPhase.Dying,"legitimate finishing throw starts death");
                Check(earSequence.animator.GetCurrentAnimatorStateInfo(0).IsName(earSequence.deathState),"Ear recorded death state");
                yield return new WaitUntil(()=>!d.ear.IsSpawned);
                var fragments = FindObjectsByType<PuzzleItem>(FindObjectsSortMode.None).Where(i=>i.kind==PuzzleKind.Fragment).ToArray();
                Check(fragments.Length==2 && !d.escape.Unlocked,"one world fragment per enemy, exit locked");
                Check(parent.TakeItem(fragments[0].GetComponent<PickupItem>()) && !parent.Held && !d.escape.Unlocked,"fragment shared without being held");
                pen.Release(Vector3.zero,0);
                baby.Forget(pen);
                Check(baby.TakeItem(fragments[1].GetComponent<PickupItem>()) && d.escape.Unlocked && !d.escape.Complete.Value,"second player unlocks shared exit");
                Check(baby.TakeItem(pen),"pen remains reusable");
                yield return WalkToExit(d,local);
                Check(true,"both assigned players inside completes escape");
                yield return FloorCheck(d,local,host);
                yield return new WaitUntil(()=>nm.ConnectedClientsIds.Count==1);
                yield return new WaitForSeconds(.65f);
                Check(pen.IsSpawned && !pen.IsHeld,"reusable material released after disconnect");
            }
            Check(d.hand.GetComponent<EnemySequence>().angryStarts > 0, "Hand aggression played on this peer");
            Check(tester.insertSounds == d.discs.Length && broadcast.insertSounds == d.discs.Length,
                "one spatial SFX per successful CD insertion on this peer");
            Debug.Log("NETWORK PUZZLE CHECKS COMPLETE " + (host ? "host" : "client"));
            nm.Shutdown();
            yield return new WaitForSeconds(.4f);
            Application.Quit(0);
        }

        static void CheckImportedArt(EnemyPuzzle d, PickupInteractor local)
        {
            foreach (var actor in new[] { d.escape.parent, d.escape.baby })
            {
                bool parent = actor == d.escape.parent;
                var body = actor.transform.Find(parent ? "Mesh/Dad_body" : "Mesh/baby");
                var renderer = body.GetComponent<MeshRenderer>();
                Check(renderer.enabled == (local != actor) && renderer.sharedMaterials.All(m => m && m.shader) &&
                    actor.ViewCamera.isActiveAndEnabled == (actor == local), actor.name + " body and camera ownership");
            }
            Check(d.discs.Length == 5 && d.discs.Select(disc =>
                disc.GetComponentInChildren<MeshFilter>().sharedMesh).Distinct().Count() == 5, "five distinct imported disc meshes");
            foreach (var station in FindObjectsByType<PuzzleStation>(FindObjectsSortMode.None)
                .Where(s => s.kind == StationKind.Tester || s.kind == StationKind.Broadcast))
            {
                var surface = station.GetComponentInChildren<MeshCollider>();
                var slot = station.slot;
                foreach (var axis in new[] { Vector3.zero, slot.right, -slot.right, slot.forward, -slot.forward })
                {
                    var ray = new Ray(slot.position + axis * .105f + slot.up * .025f, -slot.up);
                    Check(surface.Raycast(ray, out var hit, .05f) && Mathf.Abs(hit.distance - .0301f) < .015f,
                        station.name + " supports inserted CD");
                }
            }
        }

        static IEnumerator StoreCollisionChecks(EnemyPuzzle d)
        {
            var store = GameObject.Find("scene_static").transform;
            var startPoint = d.escape.parent.transform.position;
            Check(NavMesh.SamplePosition(startPoint, out var spawn, 2f, NavMesh.AllAreas), "navigation at Parent spawn");
            var route = new NavMeshPath();
            foreach (var station in FindObjectsByType<PuzzleStation>(FindObjectsSortMode.None))
            {
                var point = station.kind == StationKind.Exit ? d.escape.zone.bounds.center : station.transform.position;
                Check(NavMesh.SamplePosition(point, out var destination, 3f, NavMesh.AllAreas) &&
                    NavMesh.CalculatePath(spawn.position, destination.position, NavMesh.AllAreas, route) &&
                    route.status == NavMeshPathStatus.PathComplete, "reachable authored station " + station.name);
            }
            var template = d.escape.parent.GetComponent<CharacterController>();
            var probe = new GameObject("Store collision check");
            var controller = probe.AddComponent<CharacterController>();
            controller.height = template.height;
            controller.radius = template.radius;
            var cooler = store.Find("Diorama_GS_Int_DrinkCooler_Lit_3.002").GetComponent<BoxCollider>();
            var b = cooler.bounds;
            probe.transform.position = new Vector3(b.center.x, b.center.y + .1f, b.max.z + controller.radius + .35f);
            Physics.SyncTransforms();
            var contact = controller.Move(Vector3.back * 1.65f);
            Check((contact & CollisionFlags.Sides) != 0 && probe.transform.position.z >= b.max.z,
                "Parent-sized controller blocked by the cooler");
            var shell = store.Find("horn.002").GetComponent<MeshCollider>();
            var wallRay = new Ray(new Vector3(-20f, 1.15f, 23), Vector3.right);
            Check(shell.Raycast(wallRay, out var wallHit, 50) && Mathf.Abs(wallHit.normal.y) < .15f,
                "solid wall in the combined store mesh");
            probe.transform.position = wallHit.point + wallHit.normal * (controller.radius + .45f);
            Physics.SyncTransforms();
            contact = controller.Move(-wallHit.normal * 1.65f);
            Check((contact & CollisionFlags.Sides) != 0 &&
                Vector3.Dot(probe.transform.position-wallHit.point, wallHit.normal) > .05f,
                "Parent-sized controller blocked by the imported wall");
            var perimeter = GameObject.Find("Wall").GetComponent<Collider>();
            var wall = perimeter.bounds;
            var normal = perimeter.transform.up;
            var reach = Mathf.Abs(Vector3.Dot(normal, wall.extents));
            probe.transform.position = wall.center + normal * (reach + controller.radius + .4f);
            Physics.SyncTransforms();
            contact = controller.Move(-normal * 1.65f);
            Check((contact & CollisionFlags.Sides) != 0 && Vector3.Dot(probe.transform.position-wall.center,normal) >= reach,
                "Parent-sized controller blocked by the perimeter wall");
            probe.transform.position = new Vector3(14, 1.6f, 14);
            Physics.SyncTransforms();
            Check((controller.Move(Vector3.down * 2) & CollisionFlags.Below) != 0, "floor supports Parent-sized controller");
            Destroy(probe);
            var table = store.Find("TABLE.001").GetComponent<MeshCollider>();
            var drop = table.bounds.center + Vector3.up;
            Check(table.Raycast(new Ray(drop, Vector3.down), out var top, 2), "tabletop is solid from above");
            var weight = new GameObject("Table rest check");
            weight.transform.position = top.point + Vector3.up * .27f;
            weight.AddComponent<BoxCollider>().size = Vector3.one * .08f;
            weight.AddComponent<Rigidbody>();
            var ball = new GameObject("Wall impact check");
            var start = wall.center + normal * (reach + .65f);
            ball.transform.position = start;
            ball.AddComponent<SphereCollider>().radius = .05f;
            var ballBody = ball.AddComponent<Rigidbody>();
            ballBody.useGravity = false;
            ballBody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            ballBody.linearVelocity = -normal * 9;
            var shelf = FindObjectsByType<Howard.Spawning.ShelfSpawnSurface>(FindObjectsSortMode.None)
                .First(r => !Physics.CheckSphere(r.transform.position + Vector3.up * .08f, .06f,
                    ~0, QueryTriggerInteraction.Ignore));
            var shelfBall = new GameObject("Shelf impact check");
            shelfBall.transform.position = shelf.transform.position + Vector3.up * .12f;
            shelfBall.AddComponent<SphereCollider>().radius = .025f;
            var shelfBody = shelfBall.AddComponent<Rigidbody>();
            shelfBody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            shelfBody.linearVelocity = Vector3.down * 7;
            var before = d.hand.transform.position;
            yield return new WaitForSeconds(.75f);
            Check(Mathf.Abs(weight.transform.position.y - top.point.y - .04f) < .02f, "loose Rigidbody rests on table");
            Destroy(weight);
            float separation = Vector3.Dot(ball.transform.position - wall.center, normal) - reach;
            Check(separation > -.01f && separation < .15f, "fast projectile physically stopped by wall");
            Destroy(ball);
            Check(Mathf.Abs(shelfBall.transform.position.y - shelf.transform.position.y - .025f) < .012f,
                "fast projectile stopped and rested on imported shelf board");
            Destroy(shelfBall);
            Check(d.hand.Agent.isOnNavMesh && d.ear.Agent.isOnNavMesh &&
                (Vector3.Distance(d.hand.transform.position, before) > .04f || d.ear.Agent.velocity.sqrMagnitude > .002f),
                "enemies initialized on baked navigation and moved");
        }

        static IEnumerator Shoot(PickupInteractor player, PickupItem item, EnemyBrain enemy)
        {
            Physics.SyncTransforms();
            float radius = item.GetComponent<Collider>().bounds.extents.magnitude + .02f;
            Check(player.TakeItem(item),"pickup finishing test projectile");
            // A ray can clear the aisle while a wide finisher clips its side.
            // Start outside the real target and check the full projectile corridor.
            var targetBounds = enemy.GetComponent<CapsuleCollider>().bounds;
            Vector3 target = targetBounds.center;
            Vector3 direction = Vector3.zero;
            for (int i = 0; i < 12; i++)
            {
                var forward = Quaternion.Euler(0, i * 30, 0) * Vector3.forward;
                var start = target - forward * (Mathf.Max(targetBounds.extents.x, targetBounds.extents.z) + radius + .8f);
                if (Physics.CheckCapsule(start, target, radius, ~0, QueryTriggerInteraction.Ignore)) continue;
                if (!item.TryPlaceForRelease(start, new Pose(start + forward * .3f, Quaternion.LookRotation(forward)))) continue;
                direction = forward;
                break;
            }
            Check(direction != Vector3.zero, "clear physical release near Ear");
            item.Release(direction * 7,0,true);
            player.Forget(item);
            yield return new WaitForSeconds(.5f);
        }

        static PickupItem[] ShelfItems() => FindObjectsByType<PickupItem>(FindObjectsSortMode.None)
            .Where(p => p.IsSpawned && p.name.StartsWith("GS_", StringComparison.Ordinal))
            .OrderBy(p => p.NetworkObjectId).ToArray();

        IEnumerator ShelfChecks(PickupInteractor local, EnemyPuzzle director, bool parentHost)
        {
            var spawner = FindFirstObjectByType<Howard.Spawning.PickupableItemSpawner>();
            var regions = FindObjectsByType<Howard.Spawning.ShelfSpawnSurface>(FindObjectsSortMode.None);
            yield return new WaitUntil(() => ShelfItems().Length == 24);
            yield return new WaitForSeconds(1);
            CheckShelfLayout(regions, 24);
            yield return ShelfPeerReady(spawner, 1);
            if (!parentHost)
            {
                if (host)
                {
                    // Inspector-equivalent Fixed Counts, two of each registered GS prefab.
                    var mode = spawner.GetType().GetField("spawnMode", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    mode.SetValue(spawner, Enum.ToObject(mode.FieldType, 0));
                    spawner.Regenerate();
                }
                yield return new WaitUntil(() => ShelfItems().Length == 18);
                yield return new WaitForSeconds(1);
                CheckShelfLayout(regions, 18);
                Check(ShelfItems().GroupBy(i => i.DisplayName).Count(g => g.Count() == 2) == 9,
                    "fixed count regenerated two of each GS prop");
            }

            // Both actors face the aisle in the raised forward pose.
            for (int i = 0; i < 2; i++)
            {
                if (director.escape.parent == local) yield return CycleCarry();
                yield return new WaitForSeconds(.9f);
            }
            // Approach two real spawned shelf items. The fixture positions the rig in the
            // aisle while real target selection, UI, input, throw and collision run normally.
            for (int role = 0; role < 2; role++)
            {
                var actor = role == 0 ? director.escape.parent : director.escape.baby;
                var prop = ShelfItems().Where(i => i.Available && i.transform.position.y > .45f &&
                    i.transform.position.y < 2).OrderByDescending(i => i.transform.position.x).First();
                var rig = director.escape.parent;
                if (rig.IsOwner)
                {
                    var t = rig.transform;
                    t.GetComponent<CharacterMovement>().enabled = false;
                    t.GetComponent<CharacterController>().enabled = false;
                    var rotation = Quaternion.Euler(0, -90, 0);
                    // Leave clearance for Baby and the held item in front of Parent.
                    var pos = prop.transform.position + Vector3.right * 2.05f;
                    pos.y = 1.08f;
                    t.SetPositionAndRotation(pos, rotation);
                    t.GetComponent<NetworkTransform>().Teleport(pos, rotation, t.localScale);
                }
                yield return new WaitForSeconds(.9f);
                if (actor == local)
                {
                    var target = local.LocalTarget;
                    Check(target && target.name.StartsWith("GS_"), actor.name+" selects a physical shelf prop");
                    yield return OwnerThrow(local, target, .4f);
                    yield return new WaitForSeconds(.8f);
                    Check(target.IsSpawned && target.Available, "thrown GS object becomes reusable");
                }
                else
                {
                    var signals = actor.GetComponent<PlayerSignals>();
                    yield return new WaitUntil(() => signals.IsHolding);
                    yield return new WaitUntil(() => !signals.IsHolding);
                    Check(true, "remote peer observed GS pickup and release");
                    yield return new WaitForSeconds(1);
                }
            }

            yield return ShelfPeerReady(spawner, 2);
            if (host)
            {
                foreach (var r in regions) r.enabled = false;
                regions[0].enabled = true;
                regions[0].capacity = 1;
                spawner.Regenerate();
                yield return new WaitUntil(() => !spawner.IsGenerating);
                Check(ShelfItems().Length <= 1, "disabled regions and exhausted capacity do not force placements");
            }
            yield return new WaitForSeconds(1);
        }

        IEnumerator ShelfPeerReady(Howard.Spawning.PickupableItemSpawner spawner, int phase)
        {
            if (host) yield return new WaitUntil(() => spawner.VerifiedPeerPhase >= phase);
            else spawner.ConfirmShelfCheckRpc(phase);
        }

        static void CheckShelfLayout(Howard.Spawning.ShelfSpawnSurface[] regions, int expected)
        {
            var items = ShelfItems();
            var levels = new System.Collections.Generic.HashSet<int>();
            foreach (var item in items)
            {
                var box = item.GetComponent<BoxCollider>();
                var center = box.bounds.center;
                var bottom = center - Vector3.up * box.bounds.extents.y;
                var region = regions.FirstOrDefault(r =>
                {
                    var p = r.transform.InverseTransformPoint(bottom);
                    return Mathf.Abs(p.y) < .008f && Mathf.Abs(p.x) < r.size.x/2 && Mathf.Abs(p.z) < r.size.y/2 &&
                        r.support.Raycast(new Ray(bottom + Vector3.up * .015f,Vector3.down), out _, .03f);
                });
                Check(region && item.OwnerClientId == NetworkManager.ServerClientId, "resting server-owned "+item.DisplayName);
                levels.Add(region.level);
                foreach (var hit in Physics.OverlapBox(center, box.size * .49f, item.transform.rotation, ~0, QueryTriggerInteraction.Ignore))
                    Check(hit == box, "GS collider interior is clear");
                Debug.Log($"GS layout {item.NetworkObjectId} {item.DisplayName} L{region.level} {center:F2}");
            }
            Check(items.Length == expected && levels.Count > 8, "multiple physical shelf elevations populated");
        }

        static IEnumerator WalkToExit(EnemyPuzzle d, PickupInteractor local)
        {
            // Walk both roles through the actual authored exit. Leave the
            // trigger, the door colliders and the completion rules in place.
            if (local == d.escape.parent)
            {
                var p = d.escape.zone.transform.position + Vector3.back * 1.95f + Vector3.up * 1.1f;
                local.transform.SetPositionAndRotation(p, Quaternion.identity);
                local.GetComponent<NetworkTransform>().Teleport(p, Quaternion.identity, local.transform.localScale);
                Physics.SyncTransforms();
                yield return new WaitForSeconds(.6f);
                var keyboard = Keyboard.current ?? InputSystem.AddDevice<Keyboard>();
                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.W));
                float deadline = Time.time + 6f;
                while (!d.escape.Complete.Value && Time.time < deadline) yield return null;
                var exit = d.escape;
                Check(exit.Complete.Value, $"walked into real exit: Parent {local.transform.position:F2}, " +
                    $"Baby {exit.baby.transform.position:F2}, lives {exit.Lives.Value}, zone {exit.zone.bounds}");
                InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            }
            else yield return new WaitUntil(() => d.escape.Complete.Value);
        }

        IEnumerator MeetPeer(int phase)
        {
            var manager = NetworkManager.Singleton;
            var peer = host ? manager.ConnectedClientsIds.Single(id => id != NetworkManager.ServerClientId) :
                NetworkManager.ServerClientId;
            using (var data = new FastBufferWriter(sizeof(int), Unity.Collections.Allocator.Temp))
            {
                data.WriteValueSafe(phase);
                manager.CustomMessagingManager.SendNamedMessage("house-check-phase", peer, data);
            }
            yield return new WaitUntil(() => housePeerPhase >= phase);
        }

        IEnumerator HouseChecks(EnemyPuzzle d, PickupInteractor local)
        {
            var parent = d.escape.parent;
            var baby = d.escape.baby.transform;
            var visual = baby.Find("Mesh/baby");
            var shell = GameObject.Find("horn.002").GetComponent<MeshCollider>();
            var ramp = GameObject.Find("Plane.011").GetComponent<MeshCollider>();
            var steps = parent.GetComponent<Howard.Audio.SurfaceFootsteps>();
            var keyboard = Keyboard.current ?? InputSystem.AddDevice<Keyboard>();
            bool driving = local == parent;
            var rest = visual.localPosition;
            void Place(Vector3 position, Quaternion rotation)
            {
                parent.transform.SetPositionAndRotation(position, rotation);
                parent.GetComponent<NetworkTransform>().Teleport(position, rotation, parent.transform.localScale);
                Physics.SyncTransforms();
            }
            if (host)
            {
                Check(d.hand.Agent.isOnNavMesh && d.ear.Agent.isOnNavMesh, "both authored enemy spawns on NavMesh");
                var route = new NavMeshPath();
                Check(NavMesh.CalculatePath(new Vector3(3,0,9), new Vector3(9,0,25), NavMesh.AllAreas, route) &&
                    route.status == NavMeshPathStatus.PathComplete, "walkable path from starting room into store");
                for (int i = 1; i < route.corners.Length; ++i)
                {
                    Vector3 from = route.corners[i - 1] + Vector3.up, delta = route.corners[i] + Vector3.up - from;
                    Check(!shell.Raycast(new Ray(from, delta.normalized), out _, delta.magnitude), "doorway route clears shell");
                }
            }
            if (driving) Place(new Vector3(13.55f, 1.08f, 23f), Quaternion.LookRotation(Vector3.right));
            yield return new WaitUntil(() => parent.transform.position.x > 13f);
            if (driving) InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.W));
            yield return new WaitForSeconds(.65f);
            if (driving) InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            Check(parent.transform.position.x < 14.2f && parent.transform.position.x > 13.7f, "walking into east wall is blocked");
            for (int i = 0; i < 3; ++i)
            {
                if (i > 0 && driving) yield return CycleCarry();
                yield return new WaitForSeconds(1.05f);
                Vector3 bodyCenter = baby.position + visual.position - visual.parent.TransformPoint(rest);
                Check(!Physics.OverlapSphere(bodyCenter, .292f, ~0, QueryTriggerInteraction.Ignore).Contains(shell),
                    "carried mesh clears east wall in pose " + i);
                Check(baby.localPosition.z < .65f, "replicated Baby and camera retract in pose " + i);
            }
            if (driving)
            {
                Place(new Vector3(13.6f,1.08f,23f), Quaternion.LookRotation(Vector3.back));
                InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.W));
            }
            yield return new WaitForSeconds(.35f);
            if (driving) InputSystem.QueueStateEvent(keyboard,new KeyboardState());
            yield return new WaitForSeconds(.8f);
            Check(baby.localPosition.z > .79f, "carry extends after turning and moving along wall");

            // Use the authored sloping mesh and normal movement on the owning Parent.
            Vector3 cast = new(-3.15f, 7, 27.6f);
            Check(ramp.Raycast(new Ray(cast, Vector3.down), out var start, 12), "Plane.011 upper face");
            int initial = steps.squeaks;
            if (host)
            {
                Check(NavMesh.SamplePosition(start.point + Vector3.right * 3f, out var nearRamp, 4f, NavMesh.AllAreas)
                    && d.ear.Agent.Warp(nearRamp.position), "Ear placed within hearing range of ramp");
            }
            if (driving) Place(start.point + Vector3.up * 1.14f, Quaternion.LookRotation(Vector3.back));
            yield return new WaitUntil(() => parent.transform.position.x < -1);
            yield return new WaitForSeconds(.8f);
            yield return MeetPeer(1);
            if (driving) InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.W));
            bool noise = false, heard = false;
            var noiseTimes = new System.Collections.Generic.HashSet<float>();
            var material = ramp.GetComponent<Howard.Audio.FootstepSurface>();
            float until = Time.time + .55f;
            while (Time.time < until)
            {
                if (host)
                    foreach (var sound in SoundBus.GetLive())
                        if (sound.Type == SoundBus.NoiseType.Footstep &&
                            ramp.Raycast(new Ray(sound.Position + Vector3.up * .05f, Vector3.down), out var contact, .1f) &&
                            Vector3.Distance(sound.Position, contact.point) < .02f)
                        {
                            noise = Mathf.Approximately(sound.Radius, material.noiseRadius) &&
                                Mathf.Approximately(sound.Loudness, material.loudness);
                            noiseTimes.Add(sound.ExpiresAt);
                            heard |= d.ear.GetComponent<HearingRule>().Evaluate(out var stimulus) &&
                                Vector3.Distance(stimulus, sound.Position) < .02f;
                        }
                yield return null;
            }
            if (driving) InputSystem.QueueStateEvent(keyboard,new KeyboardState());
            yield return new WaitForSeconds(.65f);
            Check(steps.squeaks == initial + 1, "one network squeak on the authored ramp");
            if (host)
            {
                Check(noise && noiseTimes.Count == 1, "one server Footstep with ramp contact, radius and loudness");
                Check(heard, "Ear hearing rule detected the real ramp footstep");
            }
            yield return new WaitForSeconds(1.6f);
            Check(steps.squeaks == initial + 1 && !steps.source.isPlaying, "stationary Parent and carried Baby make no extra footsteps");

            yield return MeetPeer(2);
            Check(ramp.Raycast(new Ray(new Vector3(-3.3f, 7, 28.6f), Vector3.down), out var lower, 12), "lower ramp contact");
            if (driving) Place(lower.point + Vector3.up * 1.14f, Quaternion.identity);
            yield return new WaitUntil(() => parent.transform.position.z > 28.4f);
            yield return new WaitForSeconds(.4f);
            yield return MeetPeer(3);
            if (driving) InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.W));
            yield return new WaitUntil(() => parent.transform.position.z > (driving ? 30.5f : 30.05f));
            var foot = parent.transform.position - Vector3.up;
            Check(Physics.Raycast(foot + Vector3.up * .25f, Vector3.down, out var off, .65f, steps.groundLayers,
                    QueryTriggerInteraction.Ignore) && off.collider != ramp && !off.collider.GetComponent<Howard.Audio.FootstepSurface>(),
                "Parent walks off Plane.011 onto ordinary floor");
            if (driving) InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        }

        static IEnumerator FloorCheck(EnemyPuzzle d,PickupInteractor local,bool host)
        {
            var steps=d.escape.parent.GetComponent<Howard.Audio.SurfaceFootsteps>();
            var path=d.escape.parent.transform;
            // Clear test lane away from the props and exit moved by the puzzle checks.
            var start = new Vector3(14, 1.08f, 14);
            bool parent = local == d.escape.parent;
            if (parent)
            {
                path.GetComponent<CharacterMovement>().enabled = false;
                path.GetComponent<CharacterController>().enabled = false;
                path.SetPositionAndRotation(start, Quaternion.identity);
                path.GetComponent<NetworkTransform>().Teleport(start, Quaternion.identity, path.localScale);
            }
            if (host)
            {
                foreach (var mark in FindObjectsByType<Howard.Audio.FootstepSurface>(FindObjectsSortMode.None))
                    if (mark.GetComponent<Collider>().isTrigger) mark.transform.position = new Vector3(start.x + (mark.wet ? 4.5f : 1.8f), 0, start.z);
                Physics.SyncTransforms();
            }
            yield return new WaitForSeconds(.65f);
            // Drive the owning transform along a repeatable path. NGO replication,
            // ground contacts, surface selection, audio and SoundBus all run normally.
            bool heardFootstep = false;
            float began = Time.time;
            while (Time.time - began < 2.15f)
            {
                if (parent) path.position = start + Vector3.right * ((Time.time - began) * 3);
                if (host && SoundBus.GetLive().Any(sound => sound.Type == SoundBus.NoiseType.Footstep))
                    heardFootstep = true;
                yield return null;
            }
            yield return new WaitForSeconds(.45f);
            Debug.Log($"Surface walk from {start} to {path.position}");
            if (host) Check(heardFootstep, "squeaky floor emitted a live server Footstep noise");
            Check(steps.dryStarts>0 && steps.wetStarts>0 && steps.squeaks>0,
                $"movement played dry ({steps.dryStarts}), wet ({steps.wetStarts}) and squeaky ({steps.squeaks}) surfaces");
            float settleUntil = Time.time + 2;
            while (steps.source.isPlaying && Time.time < settleUntil) yield return null;
            Check(!steps.source.isPlaying, "footsteps stop after movement ends");
            // Allow the other peer to observe the final owner transform before disconnect/ownership transfer.
            if (!host) yield return new WaitForSeconds(2);
        }

        static IEnumerator DuckCheck(PickupInteractor local,bool host,EnemyPuzzle d)
        {
            var special = FindObjectsByType<Howard.Audio.PickupAudioOverride>().Single(a => a.GetComponent<NetworkObject>().IsSceneObject == true);
            var duck=special.GetComponent<PickupItem>();
            Check(duck.DisplayName=="Rubber Duck" && special.pickupSfx==special.impactSfx && !special.emitImpactNoise,
                "Duck identification and communication-only settings");
            Check(Howard.Spawning.SpawnPlacementValidator.Measure(duck.gameObject) != null, "random shelf spawner accepts Duck colliders");
            bool parent=local.GetComponent<Howard.Player.BabyCarry>();
            var baby=d.escape.baby;
            var markers = d.escape.parent.transform.Find("BabyHoldPosition");
            var first = markers.Find("Front Rear");
            Check(Vector3.Distance(baby.transform.position, first.position) < .08f, "Baby begins at front rear marker");
            CaptureCarryView(local, first.name);
            if (!parent)
            {
                var pivot = baby.transform.Find("CameraPivot");
                var before = pivot.localRotation;
                var bodyBefore = baby.transform.localRotation;
                var mouse = Mouse.current ?? InputSystem.AddDevice<Mouse>();
                InputSystem.QueueDeltaStateEvent(mouse.delta, new Vector2(36, 0));
                yield return null;
                yield return null;
                Check(Quaternion.Angle(before, pivot.localRotation) > 1f &&
                    Quaternion.Angle(bodyBefore, baby.transform.localRotation) < 1f, "Baby looks independently of carried body");
                InputSystem.QueueDeltaStateEvent(mouse.delta, new Vector2(-36, 0));
                yield return null;
            }
            yield return new WaitForSeconds(parent ? .4f : .3f);
            // Raise Baby facing forward to give the camera a clear launch corridor.
            for (int i=0;i<2;i++)
            {
                if (parent) yield return CycleCarry();
                var marker = markers.Find(i == 0 ? "Raised Rear" : "Raised Forward");
                yield return new WaitUntil(() => Vector3.Distance(baby.transform.position, marker.position) < .08f &&
                    Quaternion.Angle(baby.transform.rotation, marker.rotation) < 2f);
                Check(true, "Baby reaches " + marker.name);
                yield return new WaitForSeconds(.35f);
                CaptureCarryView(local, marker.name);
                yield return new WaitForSeconds(.2f);
            }
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                if (host)
                {
                    Vector3 point=baby.transform.position+baby.transform.forward*1.65f;
                    point.y=.24f;
                    duck.GetComponent<Rigidbody>().position=point;
                    duck.GetComponent<NetworkTransform>().Teleport(point,Quaternion.identity,duck.transform.localScale);
                }
                if (!parent)
                {
                    yield return new WaitUntil(()=>local.LocalTarget==duck);
                    yield return OwnerThrow(local,duck);
                }
                yield return new WaitUntil(()=>special.impacts==attempt);
                bool onEnvironment = Physics.OverlapSphere(special.impactPoint, .06f, ~0, QueryTriggerInteraction.Ignore)
                    .Any(c => !c.attachedRigidbody && !c.GetComponentInParent<PlayerSignals>());
                Check(special.pickups == attempt && onEnvironment, "spatial Duck pickup and impact on solid environment");
                yield return new WaitForSeconds(.75f);
                Check(duck.Available && special.impacts==attempt,"landed Duck reusable without repeated impact audio");
            }
            if (parent) yield return CycleCarry();
            yield return new WaitForSeconds(1);
        }
        static void CaptureCarryView(PickupInteractor local, string pose)
        {
            if (!Environment.GetCommandLineArgs().Contains("-carryViews")) return;
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"GUGUGAGA-{local.name}-{pose}.png");
            ScreenCapture.CaptureScreenshot(path);
        }

        static IEnumerator CycleCarry()
        {
            var keyboard=Keyboard.current ?? InputSystem.AddDevice<Keyboard>();
            InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.C));
            yield return null;
            InputSystem.QueueStateEvent(keyboard,new KeyboardState());
        }

        static IEnumerator OwnerThrow(PickupInteractor owner, PickupItem circle, float holdSeconds = 0)
        {
            yield return new WaitForSeconds(.35f);
            Check(owner.LocalTarget == circle, "pickup detection selects "+circle.DisplayName);
            var labels = FindObjectsByType<TMPro.TMP_Text>(FindObjectsSortMode.None);
            Check(labels.Any(t => t.text == "[Left Click] Pick Up") && labels.Any(t => t.text == circle.DisplayName) &&
                circle.OutlineRenderers.Any(r => r && r.enabled), "visible pickup prompt and highlight meshes for "+circle.DisplayName);
            var mouse = Mouse.current ?? InputSystem.AddDevice<Mouse>();
            InputSystem.QueueStateEvent(mouse, new MouseState().WithButton(MouseButton.Left));
            yield return null;
            InputSystem.QueueStateEvent(mouse, new MouseState());
            yield return new WaitUntil(()=>circle.HeldBy(owner));
            Check(true,"left click acquired "+circle.DisplayName);
            if (holdSeconds > 0) yield return new WaitForSeconds(holdSeconds);
            InputSystem.QueueStateEvent(mouse, new MouseState().WithButton(MouseButton.Right));
            yield return null;
            InputSystem.QueueStateEvent(mouse, new MouseState());
            yield return new WaitUntil(()=>!circle.IsHeld);
            Check(true,"right click released "+circle.DisplayName);
        }

        static void Check(bool value,string check)
        {
            if (!value) { Debug.LogError("Puzzle FAILED: "+check); Application.Quit(3); throw new InvalidOperationException(check); }
            Debug.Log("Puzzle PASS: "+check);
        }
    }
}
#endif
