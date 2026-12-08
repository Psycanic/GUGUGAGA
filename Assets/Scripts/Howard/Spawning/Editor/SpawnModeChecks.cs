using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Howard.Interaction;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Howard.Spawning.Editor
{
    // Runs against real GS prefab assets in a disposable preview scene; never saves Main.
    public static class SpawnModeChecks
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly Type SpawnerType = typeof(PickupableItemSpawner);
        static readonly Type EntryType = SpawnerType.GetNestedType("Entry", BindingFlags.NonPublic);
        static int checks;

        [InitializeOnLoadMethod]
        static void RunRequested()
        {
            const string request = "Temp/MixedSpawnChecks.request";
            if (File.Exists(request))
            {
                File.Delete(request);
                EditorApplication.delayCall += Run;
            }
            const string build = "Temp/MixedSpawnBuild.request";
            if (File.Exists(build))
            {
                File.Delete(build);
                EditorApplication.delayCall += BuildRuntimeChecks;
            }
        }

        [MenuItem("Tools/Howard/Build Spawn Mode Loopback Checks (Windows)")]
        public static void BuildRuntimeChecks()
        {
            var result = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { "Assets/Scenes/Lobby.unity", "Assets/Scenes/Main.unity" },
                locationPathName = "Builds/MixedSpawnChecks/GUGUGAGA.exe",
                target = BuildTarget.StandaloneWindows64,
                extraScriptingDefines = new[] { "HOWARD_SPAWN_CHECKS" },
                options = BuildOptions.Development
            });
            Directory.CreateDirectory("Logs");
            File.WriteAllText("Logs/MixedSpawnBuild.txt", $"{result.summary.result}: {result.summary.totalErrors} errors, {result.summary.outputPath}");
            if (result.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException("Spawn loopback check build failed.");
        }

        [MenuItem("Tools/Howard/Check Spawn Mode Configuration")]
        public static void Run()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            checks = 0;
            try
            {
                var go = new GameObject("Disposable spawn configuration checks");
                SceneManager.MoveGameObjectToScene(go, scene);
                var spawner = go.AddComponent<PickupableItemSpawner>();
                var prefabs = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs/Pickups/GS" })
                    .Select(AssetDatabase.GUIDToAssetPath).OrderBy(p => p, StringComparer.Ordinal)
                    .Select(p => AssetDatabase.LoadAssetAtPath<GameObject>(p).GetComponent<PickupItem>()).ToArray();
                Expect(prefabs.Length >= 5 && prefabs.All(p => p), "real GS pickup prefabs available");
                var mode = SpawnerType.GetNestedType("Mode", BindingFlags.NonPublic);
                Expect(Convert.ToInt32(Enum.Parse(mode, "FixedCounts")) == 0 &&
                       Convert.ToInt32(Enum.Parse(mode, "WeightedRandom")) == 1 &&
                       Convert.ToInt32(Enum.Parse(mode, "Mixed")) == 2, "serialized enum values preserved");

                var entries = (IList)Activator.CreateInstance(typeof(System.Collections.Generic.List<>).MakeGenericType(EntryType));
                // Intentionally interleave modes, and give fixed entries huge unused weights.
                entries.Add(Entry(prefabs[2], 1, 0, 70));
                entries.Add(Entry(prefabs[0], 0, 5, 10000));
                entries.Add(Entry(prefabs[4], 1, 0, 0));
                entries.Add(Entry(prefabs[1], 0, 3, 10000));
                entries.Add(Entry(prefabs[3], 1, 0, 30));
                Set(spawner, "prefabEntries", entries);
                Set(spawner, "totalSpawnCount", 20);
                SetMode(spawner, 2);
                Expect(Error(spawner, out long fixedTotal, out double weights) == null && fixedTotal == 8 && weights == 100,
                    "Mixed plan: total 20, fixed 8, weighted 12; fixed weights excluded");
                var sequence = Select(spawner, entries, 20, fixedTotal, weights, 42);
                Expect(sequence.Take(8).SequenceEqual(Enumerable.Repeat(1, 5).Concat(Enumerable.Repeat(3, 3))),
                    "all fixed requests processed first in authored order");
                Expect(sequence.Skip(8).All(i => i == 0 || i == 4), "weighted phase excludes fixed and zero-weight entries");
                Expect(Convert.ToInt32(Get(entries[1], "spawned")) == 0 && sequence.Skip(8).Count() == 12,
                    "zero successful fixed placements still request exactly 12 weighted items");
                Expect(sequence.SequenceEqual(Select(spawner, entries, 20, fixedTotal, weights, 42)), "same seed repeats selection sequence");
                var weighted = Select(spawner, entries, 10000, 0, weights, 7);
                double fraction = weighted.Count(i => i == 0) / 10000.0;
                Expect(fraction > .68 && fraction < .72 && weighted.All(i => i == 0 || i == 4), "70/30 relative weights over 10000 draws");

                Set(spawner, "totalSpawnCount", 7);
                Expect(Error(spawner, out _, out _).Contains("exceeds"), "fixed total above target rejected");
                Set(spawner, "totalSpawnCount", 8);
                Set(entries[0], "weight", 0f); Set(entries[4], "weight", 0f);
                Expect(Error(spawner, out _, out _) == null, "fixed-only Mixed plan allowed when no slots remain");
                Set(spawner, "totalSpawnCount", 20);
                Expect(Error(spawner, out _, out _).Contains("positive Weight"), "remaining slots without positive weighted pool rejected");
                Set(entries[0], "weight", 70f); Set(entries[4], "weight", 30f);
                Set(entries[1], "fixedCount", -1);
                Expect(Error(spawner, out _, out _).Contains("Fixed Count"), "negative count rejected");
                Set(entries[1], "fixedCount", 5);
                foreach (float invalid in new[] { -1f, float.NaN, float.PositiveInfinity })
                {
                    Set(entries[0], "weight", invalid);
                    Expect(Error(spawner, out _, out _).Contains("Weight"), "invalid weight rejected: " + invalid);
                }
                Set(entries[0], "weight", 70f);
                Set(entries[0], "prefab", null);
                Expect(Error(spawner, out _, out _).Contains("Entry 1"), "missing prefab identified by entry");
                Set(entries[0], "prefab", prefabs[2]);
                entries.Add(null);
                Expect(Error(spawner, out _, out _).Contains("Entry 6"), "null entry rejected");
                entries.RemoveAt(5);
                Set(entries[0], "generationMode", Enum.ToObject(Get(entries[0], "generationMode").GetType(), 99));
                Expect(Error(spawner, out _, out _).Contains("unknown"), "invalid entry enum rejected");
                Set(entries[0], "generationMode", Enum.ToObject(Get(entries[0], "generationMode").GetType(), 1));
                Set(spawner, "totalSpawnCount", -1);
                Expect(Error(spawner, out _, out _).Contains("Total Spawn Count"), "negative total rejected");

                SetMode(spawner, 0);
                var fixedSequence = Select(spawner, entries, 8, 8, 0, 42);
                Expect(fixedSequence.SequenceEqual(Enumerable.Repeat(1, 5).Concat(Enumerable.Repeat(3, 3))),
                    "legacy Fixed Counts ignores per-entry modes");
                SetMode(spawner, 1);
                var legacy = Select(spawner, entries, 100, 8, 20100, 42);
                var rng = new System.Random(42);
                var expected = Enumerable.Range(0, 100).Select(_ =>
                {
                    double roll = rng.NextDouble() * 20100;
                    foreach (int index in new[] { 0, 1, 3, 4 })
                    {
                        roll -= Convert.ToSingle(Get(entries[index], "weight"));
                        if (roll < 0) return index;
                    }
                    return 4;
                });
                Expect(legacy.SequenceEqual(expected), "legacy Weighted Random keeps original seeded selection and includes every positive entry");
                var geometry = SpawnerType.Assembly.GetType("Howard.Spawning.SpawnPlacementValidator");
                var measure = geometry.GetMethod("Measure", BindingFlags.Static | BindingFlags.NonPublic);
                foreach (var prefab in prefabs)
                    Expect(measure.Invoke(null, new object[] { prefab.gameObject }) != null, "existing placement validator accepts " + prefab.name);
                string result = $"SPAWN CONFIGURATION CHECKS PASSED: {checks}. No physics, networking or multiplayer runtime assertions were executed.";
                Directory.CreateDirectory("Logs");
                File.WriteAllText("Logs/MixedSpawnChecks.txt", result);
                Debug.Log(result);
            }
            catch (Exception exception)
            {
                Directory.CreateDirectory("Logs");
                File.WriteAllText("Logs/MixedSpawnChecks.txt", "FAILED: " + exception);
                Debug.LogException(exception);
                throw;
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        static object Entry(PickupItem prefab, int mode, int count, float weight)
        {
            var entry = Activator.CreateInstance(EntryType, true);
            Set(entry, "prefab", prefab); Set(entry, "fixedCount", count); Set(entry, "weight", weight);
            Set(entry, "generationMode", Enum.ToObject(Get(entry, "generationMode").GetType(), mode));
            return entry;
        }

        static int[] Select(PickupableItemSpawner spawner, IList entries, int count, long fixedTotal, double weights, int seed)
        {
            foreach (var entry in entries) Set(entry, "requested", 0);
            var rng = new System.Random(seed);
            var result = new int[count];
            int fixedIndex = 0;
            for (int i = 0; i < count; i++)
            {
                object[] args = { (long)i, fixedTotal, weights, fixedIndex, rng };
                var entry = SpawnerType.GetMethod("SelectEntry", Private).Invoke(spawner, args);
                fixedIndex = (int)args[3];
                result[i] = entries.IndexOf(entry);
                Set(entry, "requested", (int)Get(entry, "requested") + 1);
            }
            return result;
        }

        static string Error(PickupableItemSpawner spawner, out long fixedTotal, out double weights)
        {
            object[] args = { false, 0L, 0d };
            var error = (string)SpawnerType.GetMethod("MixedConfigurationError", Private).Invoke(spawner, args);
            fixedTotal = (long)args[1]; weights = (double)args[2];
            return error;
        }
        static void SetMode(PickupableItemSpawner spawner, int value) =>
            Set(spawner, "spawnMode", Enum.ToObject(Get(spawner, "spawnMode").GetType(), value));
        static object Get(object target, string field) => target.GetType().GetField(field, Private | BindingFlags.Public).GetValue(target);
        static void Set(object target, string field, object value) => target.GetType().GetField(field, Private | BindingFlags.Public).SetValue(target, value);
        static void Expect(bool valid, string description)
        {
            if (!valid) throw new InvalidOperationException("Spawn check failed: " + description);
            checks++;
            Debug.Log("Spawn PASS: " + description);
        }
    }
}
