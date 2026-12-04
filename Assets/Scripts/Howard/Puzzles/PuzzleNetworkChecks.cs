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

namespace Howard.Puzzles
{
    // Compiled exclusively into the dedicated loopback check player.
    public class PuzzleNetworkChecks : MonoBehaviour
    {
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
            var mix = FindFirstObjectByType<Howard.Audio.AudioManager>().mixer;
            foreach (var group in new[]{"Master","Music","SFX","Ambient","Voice"})
            {
                Check(mix.GetFloat(group,out float previous) && mix.SetFloat(group,-9) &&
                    mix.GetFloat(group,out float actual) && Mathf.Abs(actual+9)<.01f,"mixer volume "+group);
                mix.SetFloat(group,previous);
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
                yield return new WaitUntil(()=>broadcast.speaker.clip == broadcast.lullabyClip);
                Check(broadcast.speaker.spatialBlend==1,"client resolves the correct broadcast track on its spatial source");
                yield return new WaitUntil(()=>earSequence.Phase==EnemyPhase.Sleeping);
                Check(d.ear.IsSpawned,"client sees sleeping Ear");
                yield return new WaitUntil(()=>broadcast.Prompt=="Broadcast Complete" && !d.ear.gameObject.activeSelf);
                Check(!d.ear.IsSpawned,"client sees finished Ear");
                yield return new WaitUntil(()=>d.escape.Complete.Value);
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
                d.ear.Agent.isStopped=true;
                yield return Shoot(parent,tool,d.ear);
                Check(earSequence.Phase==EnemyPhase.Alive,"finishing item cannot defeat awake Ear");
                var correct = d.discs.Single(i=>d.Correct(i));
                tester.duration = broadcast.duration = .2f;
                foreach (var disc in new[]{d.discs.First(i=>i!=correct),correct})
                {
                    var item = disc.GetComponent<PickupItem>();
                    Check(parent.TakeItem(item),"disc pickup");
                    tester.Use(parent);
                    tester.Use(parent);
                    Check(tester.Prompt=="Testing CD…","no result before test finishes");
                    yield return new WaitForSeconds(.08f);
                    var expected = disc==correct ? tester.lullabyClip : d.Alternate(disc) ? tester.alternateTrack : disc.music;
                    Check(expected && tester.speaker.clip==expected && tester.speaker.spatialBlend==1,"selected track assigned to spatial tester");
                    yield return new WaitForSeconds(.32f);
                    Check(tester.Prompt.StartsWith(disc==correct ? "Lullaby Detected" : "Not a Lullaby"),"identification result");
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
                // Move the test volume to the assigned pair; production checks both character positions.
                var size=d.escape.zone.size;
                var center=d.escape.zone.center;
                d.escape.zone.transform.position=parent.transform.position;
                d.escape.zone.center=Vector3.zero;
                d.escape.zone.size=Vector3.one*.1f;
                Physics.SyncTransforms();
                yield return new WaitForSeconds(.12f);
                Check(!d.escape.Complete.Value,"one character inside an unlocked exit cannot escape alone");
                d.escape.zone.size=size;
                d.escape.zone.center=center;
                Physics.SyncTransforms();
                yield return new WaitUntil(()=>d.escape.Complete.Value);
                Check(true,"both assigned players inside completes escape");
                yield return FloorCheck(d,local,host);
                yield return new WaitUntil(()=>nm.ConnectedClientsIds.Count==1);
                yield return new WaitForSeconds(.65f);
                Check(pen.IsSpawned && !pen.IsHeld,"reusable material released after disconnect");
            }
            Check(d.hand.GetComponent<EnemySequence>().angryStarts > 0, "Hand aggression played on this peer");
            Check(tester.insertSounds == 2 && broadcast.insertSounds == 2,
                "one spatial SFX per successful CD insertion on this peer");
            Debug.Log("NETWORK PUZZLE CHECKS COMPLETE " + (host ? "host" : "client"));
            nm.Shutdown();
            yield return new WaitForSeconds(.4f);
            Application.Quit(0);
        }

        static IEnumerator Shoot(PickupInteractor player, PickupItem item, EnemyBrain enemy)
        {
            Check(player.TakeItem(item),"pickup finishing test projectile");
            Vector3 point = enemy.transform.position + Vector3.up*2 - Vector3.forward*2.2f;
            Check(item.TryPlaceForRelease(point,new Pose(point+Vector3.forward*.3f,Quaternion.identity)),"clear physical release near Ear");
            item.Release(Vector3.forward*7,0,true);
            player.Forget(item);
            yield return new WaitForSeconds(.5f);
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
                    mark.transform.position = new Vector3(start.x + (mark.wet ? 4.5f : 1.8f), 0, start.z);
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
            var special=FindFirstObjectByType<Howard.Audio.PickupAudioOverride>();
            var duck=special.GetComponent<PickupItem>();
            Check(duck.DisplayName=="Rubber Duck" && special.pickupSfx==special.impactSfx && !special.emitImpactNoise,
                "Duck identification and communication-only settings");
            Check(Howard.Spawning.SpawnPlacementValidator.Measure(duck.gameObject) != null, "random shelf spawner accepts Duck colliders");
            bool parent=local.GetComponent<Howard.Player.BabyCarry>();
            // Raise Baby facing forward to give the camera a clear launch corridor.
            for (int i=0;i<2;i++)
            {
                if (parent) yield return CycleCarry();
                yield return new WaitForSeconds(.9f);
            }
            var baby=d.escape.baby;
            if(host)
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
            yield return new WaitUntil(()=>special.impacts==1);
            Check(special.pickups==1 && special.impactPoint.y<.4f,"one Duck pickup and one spatial ground squeak on this peer");
            yield return new WaitForSeconds(.75f);
            Check(duck.Available && special.impacts==1,"landed Duck reusable without repeated impact audio");
            if (parent) yield return CycleCarry();
            yield return new WaitForSeconds(1);
        }
        static IEnumerator CycleCarry()
        {
            var keyboard=Keyboard.current ?? InputSystem.AddDevice<Keyboard>();
            InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.C));
            yield return null;
            InputSystem.QueueStateEvent(keyboard,new KeyboardState());
        }

        static IEnumerator OwnerThrow(PickupInteractor owner, PickupItem circle)
        {
            yield return new WaitForSeconds(.35f);
            Check(owner.LocalTarget == circle, "pickup detection selects "+circle.DisplayName);
            var labels = FindObjectsByType<TMPro.TMP_Text>(FindObjectsSortMode.None);
            Check(labels.Any(t => t.text == "[F] Pick Up") && labels.Any(t => t.text == circle.DisplayName) &&
                circle.OutlineRenderers.Any(r => r && r.enabled), "visible pickup prompt and highlight meshes for "+circle.DisplayName);
            var keyboard = Keyboard.current ?? InputSystem.AddDevice<Keyboard>();
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.F));
            yield return null;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            yield return new WaitUntil(()=>circle.HeldBy(owner));
            Check(true,"F acquired "+circle.DisplayName);
            var mouse = Mouse.current ?? InputSystem.AddDevice<Mouse>();
            InputSystem.QueueStateEvent(mouse, new MouseState().WithButton(MouseButton.Left));
            yield return null;
            InputSystem.QueueStateEvent(mouse, new MouseState());
            yield return new WaitUntil(()=>!circle.IsHeld);
            Check(true,"left click released "+circle.DisplayName);
        }

        static void Check(bool value,string check)
        {
            if (!value) { Debug.LogError("Puzzle FAILED: "+check); Application.Quit(3); throw new InvalidOperationException(check); }
            Debug.Log("Puzzle PASS: "+check);
        }
    }
}
#endif
