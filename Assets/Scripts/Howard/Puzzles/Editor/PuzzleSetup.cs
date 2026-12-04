using System.Linq;
using Howard.Interaction;
using TMPro;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Howard.Puzzles.Editor
{
    internal static class PuzzleSetup
    {
        const string Folder = "Assets/Prefabs/Howard/EnemyPuzzles";
        static NetworkPrefabsList registry;
        static Transform group;

        [MenuItem("Tools/Howard/Install Enemy Puzzle Test Area")]
        static void Install()
        {
            var scene = SceneManager.GetActiveScene();
            if (scene.path != "Assets/Scenes/Main.unity") return;
            var existing = GameObject.Find("EnemyMechanics_TestArea");
            if (existing && existing.transform.childCount > 0) return;
            System.IO.Directory.CreateDirectory(Folder);
            AssetDatabase.Refresh();
            registry = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>("Assets/DefaultNetworkPrefabs.asset");
            var root = existing ? existing : new GameObject("EnemyMechanics_TestArea");
            if (!root.GetComponent<NetworkObject>()) root.AddComponent<NetworkObject>();
            var director = root.GetComponent<EnemyPuzzle>() ?? root.AddComponent<EnemyPuzzle>();
            var enemies = Object.FindObjectsByType<EnemyBrain>(FindObjectsSortMode.None);
            director.hand = enemies.Single(e => PrefabUtility.GetCorrespondingObjectFromSource(e).gameObject.name == "HandEnemy");
            director.ear = enemies.Single(e => e.GetComponent<HearingRule>());
            var hit = director.hand.gameObject.AddComponent<CapsuleCollider>();
            hit.isTrigger = true;
            hit.height = 7.4f; hit.radius = 1; hit.center = Vector3.up * 3.7f;
            group = root.transform;
            Item("Paper", PrimitiveType.Cube, Color.white, new(.3f,.035f,.42f), PuzzleKind.Paper, -3,-3);
            Item("Pen", PrimitiveType.Cylinder, Color.black, new(.045f,.16f,.045f), PuzzleKind.Pen, -2,-3);
            Item("MagicCircle", PrimitiveType.Cube, new(.65f,.12f,.8f), new(.3f,.035f,.42f), PuzzleKind.Circle,-1,-3);
            Station("RitualBook", StationKind.Book, new(.32f,.07f,.45f), new(.35f,.065f,.04f), -3,-4);
            Station("CD_Player", StationKind.Tester, new(.85f,.6f,.65f), Color.gray, 0,-5);
            Station("BroadcastingStation", StationKind.Broadcast, new(1.2f,.9f,.7f), new(.16f,.18f,.2f), 3,-6);
            Color[] colors = { Color.red, Color.blue, Color.green, Color.yellow, new(.5f,.1f,.75f) };
            director.discs = new PuzzleItem[colors.Length];
            for (int i=0;i<colors.Length;i++)
                director.discs[i] = Item($"CD_{i+1:00}", PrimitiveType.Cylinder, colors[i], new(.29f,.022f,.29f),
                    PuzzleKind.Disc, i*.65f,-3,i+1);
            EditorUtility.SetDirty(registry);
            AssetDatabase.SaveAssetIfDirty(registry);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Wire();
            Debug.Log("Installed EnemyMechanics_TestArea");
        }

        [MenuItem("Tools/Howard/Wire Enemy Puzzle References")]
        static void Wire()
        {
            var d = Object.FindFirstObjectByType<EnemyPuzzle>();
            if (!d || Application.isPlaying) return;
            var items = d.GetComponentsInChildren<PuzzleItem>();
            d.paper = items.Single(i => i.kind == PuzzleKind.Paper);
            d.pen = items.Single(i => i.kind == PuzzleKind.Pen);
            d.practiceCircle = items.Single(i => i.kind == PuzzleKind.Circle);
            d.circlePrefab = PrefabUtility.GetCorrespondingObjectFromSource(d.practiceCircle).GetComponent<NetworkObject>();
            d.book = d.GetComponentsInChildren<PuzzleStation>().Single(s => s.kind == StationKind.Book);
            d.discColors = d.discs.Select(i => i.GetComponentInChildren<MeshRenderer>().sharedMaterial.GetColor("_BaseColor")).ToArray();
            foreach (var obj in items.Select(i=>i.gameObject).Append(d.hand.gameObject).Append(d.ear.gameObject))
                if (!obj.GetComponent<PuzzleVanish>()) obj.AddComponent<PuzzleVanish>();
            var prompt = Object.FindFirstObjectByType<PickupPrompt>();
            var so = new SerializedObject(prompt);
            var label = prompt.GetComponentsInChildren<TMP_Text>(true).Single(t => t.name=="ActionLabel");
            so.FindProperty("actionLabel").objectReferenceValue = label;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(d);
            EditorSceneManager.MarkSceneDirty(d.gameObject.scene);
            EditorSceneManager.SaveScene(d.gameObject.scene);
        }

        static Material Material(string name, Color color)
        {
            var mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            mat.SetColor("_BaseColor", color);
            AssetDatabase.CreateAsset(mat, $"{Folder}/{name}.mat");
            return mat;
        }

        static PuzzleItem Item(string name, PrimitiveType type, Color color, Vector3 scale, PuzzleKind kind, float x, float z, int id = 0)
        {
            var root = new GameObject(name);
            root.transform.localScale = scale;
            var body = root.AddComponent<Rigidbody>();
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            var shape = root.AddComponent<BoxCollider>();
            if (type == PrimitiveType.Cylinder) shape.size = new(1,2,1);
            root.AddComponent<NetworkObject>();
            root.AddComponent<Unity.Netcode.Components.NetworkTransform>();
            var pickup = root.AddComponent<PickupItem>();
            var visual = GameObject.CreatePrimitive(type);
            visual.name = "Visual";
            Object.DestroyImmediate(visual.GetComponent<Collider>());
            visual.transform.SetParent(root.transform,false);
            visual.GetComponent<MeshRenderer>().sharedMaterial = Material(name,color);
            var so = new SerializedObject(pickup);
            so.FindProperty("visual").objectReferenceValue = visual.transform;
            so.FindProperty("displayName").stringValue = name.Replace('_',' ');
            so.ApplyModifiedPropertiesWithoutUndo();
            var item = root.AddComponent<PuzzleItem>();
            item.kind = kind; item.discId = id;
            return Place(root,x,.3f,z).GetComponent<PuzzleItem>();
        }

        static void Station(string name, StationKind kind, Vector3 scale, Color color, float x, float z)
        {
            var root = GameObject.CreatePrimitive(PrimitiveType.Cube);
            root.name = name;
            root.transform.localScale = scale;
            root.AddComponent<NetworkObject>();
            var station = root.AddComponent<PuzzleStation>();
            station.kind = kind;
            station.renderers = new[]{root.GetComponent<MeshRenderer>()};
            station.renderers[0].sharedMaterial = Material(name,color);
            station.slot = new GameObject(kind == StationKind.Book ? "CraftOutput" : "CD Slot").transform;
            station.slot.SetParent(root.transform,false);
            station.slot.localPosition = new(0,.5f+.09f/scale.y,0);
            Place(root,x,scale.y*.5f,z);
        }

        static GameObject Place(GameObject root, float x,float y,float z)
        {
            var prefab = PrefabUtility.SaveAsPrefabAsset(root,$"{Folder}/{root.name}.prefab");
            Object.DestroyImmediate(root);
            if (!registry.Contains(prefab)) registry.Add(new NetworkPrefab { Prefab = prefab });
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab,group);
            instance.transform.position = new(x,y,z);
            PrefabUtility.RecordPrefabInstancePropertyModifications(instance.transform);
            return instance;
        }
    }
}
