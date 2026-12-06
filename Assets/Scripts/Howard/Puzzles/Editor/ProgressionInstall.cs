using System.Linq;
using Howard.Audio;
using Howard.Interaction;
using Howard.Progression;
using TMPro;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.UI;

namespace Howard.Puzzles.Editor
{
    internal static class ProgressionInstall
    {
        const string Folder = "Assets/Prefabs/EnemyPuzzles/";
        static AudioMixer mixer;
        [MenuItem("Tools/Howard/Install Level Progression")]
        static void Install()
        {
            var scene = EditorSceneManager.OpenScene("Assets/Scenes/Main.unity");
            var d = Object.FindFirstObjectByType<EnemyPuzzle>();
            mixer = AssetDatabase.LoadAssetAtPath<AudioMixer>("Assets/Audio/Gameplay.mixer");
            if (d.escape)
            {
                foreach (var name in new[]{"MotherFragment","FinishingItem"})
                    SaveIdentity(AssetDatabase.LoadAssetAtPath<GameObject>(Folder+name+".prefab"));
                if (!d.escape.parent.GetComponent<WorldAudioEmitter>())
                {
                    Emitter(d.escape.parent.gameObject);
                    EditorSceneManager.MarkSceneDirty(scene);
                    EditorSceneManager.SaveScene(scene);
                }
                return;
            }
            var escape = d.gameObject.AddComponent<EscapeProgress>();
            d.escape = escape;
            d.gameObject.AddComponent<Howard.Audio.AudioManager>().mixer = mixer;
            var finisher = Item("FinishingItem",PuzzleKind.Finisher,new(.3f,.3f,.3f),"Finishing Item", new(.15f,.6f,.65f));
            var fragment = Item("MotherFragment",PuzzleKind.Fragment,new(.25f,.38f,.18f),"Mother's Fragment",new(1,.65f,.14f));
            var tool = (GameObject)PrefabUtility.InstantiatePrefab(finisher,d.transform);
            tool.transform.position = new(-2,.3f,-5);
            PrefabUtility.RecordPrefabInstancePropertyModifications(tool.transform);
            foreach (var enemy in new[]{d.hand,d.ear})
            {
                var sequence = enemy.gameObject.AddComponent<EnemySequence>();
                sequence.fragmentPrefab = fragment.GetComponent<NetworkObject>();
                sequence.visual = enemy.GetComponentInChildren<SpriteRenderer>().transform;
                sequence.animator = sequence.visual.GetComponent<Animator>();
                sequence.emitter = Emitter(enemy.gameObject);
            }
            var target = d.ear.gameObject.AddComponent<CapsuleCollider>();
            target.isTrigger = true;
            target.height = 7.4f; target.center = Vector3.up*3.7f; target.radius = 1;
            foreach (var station in Object.FindObjectsByType<PuzzleStation>(FindObjectsSortMode.None))
            {
                station.speaker = Source(station.gameObject,station.kind == StationKind.Book ? "SFX":"Music");
                PrefabUtility.RecordPrefabInstancePropertyModifications(station);
            }
            var exit = new GameObject("Escape Exit");
            exit.transform.position = new(-5,0,-7);
            var door = GameObject.CreatePrimitive(PrimitiveType.Cube);
            door.name = "Exit Door";
            door.transform.SetParent(exit.transform,false);
            door.transform.localPosition = new(0,1.4f,0);
            door.transform.localScale = new(2.4f,2.8f,.2f);
            door.AddComponent<NetworkObject>();
            var interact = door.AddComponent<PuzzleStation>();
            interact.kind = StationKind.Exit;
            interact.renderers = door.GetComponents<MeshRenderer>();
            escape.door = door.transform;
            escape.zone = exit.AddComponent<BoxCollider>();
            escape.zone.isTrigger=true; escape.zone.size=new(4,5,4); escape.zone.center=Vector3.up*2;
            escape.exitAudio = Emitter(exit);
            var sounds = new GameObject("Positional Item Sounds");
            sounds.transform.SetParent(d.transform,false);
            escape.itemSounds = Emitter(sounds);
            escape.assigner = Object.FindFirstObjectByType<CharacterAssigner>();
            var actors = Object.FindObjectsByType<PickupInteractor>(FindObjectsSortMode.None);
            escape.parent = actors.Single(p=>p.GetComponent<Howard.Player.BabyCarry>());
            escape.baby = actors.Single(p=>p!=escape.parent);
            Emitter(escape.parent.gameObject);
            var canvas = Object.FindFirstObjectByType<PickupPrompt>().GetComponentInParent<Canvas>().transform;
            escape.progressText = Label(canvas,"Fragment Progress","0/2 Fragments Collected",new(.5f,.94f));
            escape.statusText = Label(canvas,"Exit Status","",new(.5f,.88f));
            var panel = new GameObject("Victory Panel",typeof(RectTransform),typeof(Image));
            panel.transform.SetParent(canvas,false);
            var rect = (RectTransform)panel.transform;
            rect.sizeDelta=new(550,115);
            panel.GetComponent<Image>().color=new(.06f,.04f,.09f,.94f);
            Label(rect,"Completion Message","You escaped together",new(.5f,.5f));
            escape.victoryPanel = panel;
            panel.SetActive(false);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
        }

        static TMP_Text Label(Transform parent,string name,string text,Vector2 anchor)
        {
            var go = new GameObject(name,typeof(RectTransform),typeof(TextMeshProUGUI));
            go.transform.SetParent(parent,false);
            var rect=(RectTransform)go.transform;
            rect.anchorMin=rect.anchorMax=anchor; rect.sizeDelta=new(620,52);
            var label=go.GetComponent<TextMeshProUGUI>();
            label.text=text; label.fontSize=24; label.raycastTarget=false; label.alignment=TextAlignmentOptions.Center;
            return label;
        }
        static AudioSource Source(GameObject go,string group)
        {
            var source=go.AddComponent<AudioSource>();
            source.playOnAwake=false; source.spatialBlend=1; source.minDistance=2; source.maxDistance=24;
            source.outputAudioMixerGroup=mixer.FindMatchingGroups(group).Single(g=>g.name==group);
            return source;
        }
        static WorldAudioEmitter Emitter(GameObject go)
        {
            Source(go,"SFX");
            return go.AddComponent<WorldAudioEmitter>();
        }
        static void SaveIdentity(GameObject prefab)
        {
            // A copied NetworkObject may still serialize the source prefab's hash until the first save.
            PrefabUtility.SavePrefabAsset(prefab);
        }
        static GameObject Item(string name,PuzzleKind kind,Vector3 scale,string label,Color color)
        {
            var root=PrefabUtility.LoadPrefabContents(Folder+"Paper.prefab");
            root.name=name; root.transform.localScale=scale;
            root.GetComponent<PuzzleItem>().kind=kind;
            if(kind==PuzzleKind.Fragment) root.GetComponent<Rigidbody>().constraints=RigidbodyConstraints.FreezeAll;
            var so=new SerializedObject(root.GetComponent<PickupItem>());
            so.FindProperty("displayName").stringValue=label;
            so.ApplyModifiedPropertiesWithoutUndo();
            var material=new Material(Shader.Find("Universal Render Pipeline/Lit"));
            material.color=color;
            AssetDatabase.CreateAsset(material,Folder+name+".mat");
            root.GetComponentInChildren<MeshRenderer>().sharedMaterial=material;
            var prefab=PrefabUtility.SaveAsPrefabAsset(root,Folder+name+".prefab");
            PrefabUtility.UnloadPrefabContents(root);
            SaveIdentity(prefab);
            var list=AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>("Assets/DefaultNetworkPrefabs.asset");
            if(!list.Contains(prefab)) list.Add(new NetworkPrefab{Prefab=prefab});
            EditorUtility.SetDirty(list); AssetDatabase.SaveAssetIfDirty(list);
            return prefab;
        }
    }
}
