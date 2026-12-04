#if HOWARD_PUZZLE_CHECKS
using System;
using System.Collections;
using System.Linq;
using Howard.Interaction;
using Unity.Netcode;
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
            var tester = FindObjectsByType<PuzzleStation>(FindObjectsSortMode.None).Single(s=>s.kind==StationKind.Tester);
            var broadcast = FindObjectsByType<PuzzleStation>(FindObjectsSortMode.None).Single(s=>s.kind==StationKind.Broadcast);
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
                yield return new WaitUntil(()=>!d.hand.gameObject.activeSelf);
                Check(!d.hand.IsSpawned,"client sees defeated Hand");
                yield return new WaitUntil(()=>broadcast.Prompt=="Broadcast Complete" && !d.ear.gameObject.activeSelf);
                Check(!d.ear.IsSpawned,"client sees completed broadcast and defeated Ear");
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
                var correct = d.discs.Single(i=>d.Correct(i));
                tester.duration = broadcast.duration = .2f;
                foreach (var disc in new[]{d.discs.First(i=>i!=correct),correct})
                {
                    var item = disc.GetComponent<PickupItem>();
                    Check(parent.TakeItem(item),"disc pickup");
                    tester.Use(parent);
                    tester.Use(parent);
                    Check(tester.Prompt=="Testing CD…","no result before test finishes");
                    yield return new WaitForSeconds(.4f);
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
                Check(!d.ear.IsSpawned && !d.ear.gameObject.activeSelf,"broadcast defeated Ear");
                yield return new WaitUntil(()=>nm.ConnectedClientsIds.Count==1);
                yield return new WaitForSeconds(.65f);
                Check(pen.IsSpawned && !pen.IsHeld,"reusable material released after disconnect");
            }
            Debug.Log("NETWORK PUZZLE CHECKS COMPLETE " + (host ? "host" : "client"));
            nm.Shutdown();
            yield return new WaitForSeconds(.4f);
            Application.Quit(0);
        }

        static IEnumerator OwnerThrow(PickupInteractor owner, PickupItem circle)
        {
            yield return new WaitForSeconds(.35f);
            Check(owner.LocalTarget == circle, "pickup detection selects the crafted circle");
            var keyboard = Keyboard.current ?? InputSystem.AddDevice<Keyboard>();
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.F));
            yield return null;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            yield return new WaitUntil(()=>circle.HeldBy(owner));
            Check(true,"F acquired the targeted crafted circle");
            var mouse = Mouse.current ?? InputSystem.AddDevice<Mouse>();
            InputSystem.QueueStateEvent(mouse, new MouseState().WithButton(MouseButton.Left));
            yield return null;
            InputSystem.QueueStateEvent(mouse, new MouseState());
            yield return new WaitUntil(()=>!circle.IsHeld);
            Check(true,"left click released the crafted circle");
        }

        static void Check(bool value,string check)
        {
            if (!value) { Debug.LogError("Puzzle FAILED: "+check); Application.Quit(3); throw new InvalidOperationException(check); }
            Debug.Log("Puzzle PASS: "+check);
        }
    }
}
#endif
