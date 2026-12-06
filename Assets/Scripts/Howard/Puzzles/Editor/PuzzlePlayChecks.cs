using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Howard.Interaction;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Howard.Puzzles.Editor
{
    internal static class PuzzlePlayChecks
    {
        static object Invoke(object target, string method, params object[] args) =>
            target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target,args);
        static void Expect(bool result, string test)
        {
            if (!result) throw new Exception("Puzzle check FAILED: " + test);
            Debug.Log("Puzzle check PASS: " + test);
        }

        [MenuItem("Tools/Howard/Check Direct Defeats (Play Mode)")]
        static void Run()
        {
            if (!Application.isPlaying || NetworkManager.Singleton) throw new InvalidOperationException("Start Main in Play Mode without a network session.");
            var host = new GameObject("Puzzle test host");
            var transport = host.AddComponent<UnityTransport>();
            transport.SetConnectionData("127.0.0.1",17962,"127.0.0.1");
            var manager = host.AddComponent<NetworkManager>();
            manager.NetworkConfig = new NetworkConfig { NetworkTransport = transport };
            manager.NetworkConfig.Prefabs.NetworkPrefabsLists.Add(AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>("Assets/DefaultNetworkPrefabs.asset"));
            Expect(manager.StartHost(),"loopback host started");
            manager.StartCoroutine(Check());
        }

        static IEnumerator Check()
        {
            yield return new WaitForSeconds(.4f);
            var d = EnemyPuzzle.Active;
            Expect(d && d.hand.IsSpawned && d.ear.IsSpawned,"actual scene enemies spawned");
            var player = Object.FindObjectsByType<PickupInteractor>(FindObjectsSortMode.None).First();
            var station = Object.FindObjectsByType<PuzzleStation>(FindObjectsSortMode.None).Single(s=>s.kind == StationKind.Broadcast);
            var correct = d.discs.Single(i=>(bool)Invoke(d,"Correct",i));
            foreach (var disc in new[]{d.discs.First(i=>i!=correct), correct})
            {
                Expect((bool)Invoke(player,"TakeItem",disc.GetComponent<PickupItem>()),"pickup " + disc.name);
                Invoke(station,"Use",player);
                Expect(station.Prompt == "Broadcast CD","inserted CD");
                station.duration = .15f;
                Invoke(station,"Use",player);
                Expect(d.ear && d.ear.IsSpawned,"ear survives during broadcast");
                yield return new WaitForSeconds(.4f);
                if (disc != correct)
                {
                    Expect(d.ear && d.ear.IsSpawned && station.Prompt.StartsWith("Incorrect"),"incorrect broadcast preserves ear");
                    Invoke(station,"Use",player);
                    Invoke(player,"Release",Vector3.zero,false);
                }
            }
            Expect(d.ear.IsSpawned && d.ear.GetComponent<Howard.Progression.EnemySequence>().Phase == Howard.Progression.EnemyPhase.Sleeping,"correct broadcast sleeps ear");
            var hand = d.hand;
            hand.Agent.isStopped = true;
            var items = Object.FindObjectsByType<PuzzleItem>(FindObjectsSortMode.None);
            foreach (var kind in new[]{PuzzleKind.Pen,PuzzleKind.Circle})
            {
                var item = items.First(i=>i.kind == kind).GetComponent<PickupItem>();
                Expect((bool)Invoke(player,"TakeItem",item),"pickup " + kind);
                var point = hand.transform.position + Vector3.up * 2;
                var body = item.GetComponent<Rigidbody>();
                body.position = point;
                Physics.SyncTransforms();
                Expect(hand.IsSpawned && !item.InFlight && !item.GetComponent<Collider>().enabled,"held item has no impact");
                var origin = point - Vector3.forward*2.2f;
                Expect((bool)Invoke(item,"TryPlaceForRelease",origin,new Pose(origin+Vector3.forward*.3f,Quaternion.identity)),"clear release");
                Invoke(player,"Release",Vector3.forward*7,true);
                yield return new WaitForSeconds(.5f);
                if (kind == PuzzleKind.Pen) Expect(hand && hand.IsSpawned,"ordinary projectile preserves Hand");
            }
            yield return new WaitForSeconds(hand.GetComponent<Howard.Progression.EnemySequence>().duration);
            Expect(!hand || !hand.IsSpawned,"thrown MagicCircle completes Hand death sequence");
            Debug.Log("DIRECT PUZZLE CHECKS COMPLETE");
        }
    }
}
