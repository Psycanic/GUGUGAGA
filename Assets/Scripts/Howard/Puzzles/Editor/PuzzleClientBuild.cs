using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Howard.Puzzles.Editor
{
    internal static class PuzzleClientBuild
    {
        [MenuItem("Tools/Howard/Build Loopback Puzzle Checks")]
        static void Build()
        {
            var description = PlayerSettings.iOS.microphoneUsageDescription;
            try
            {
                if (string.IsNullOrEmpty(description))
                    PlayerSettings.iOS.microphoneUsageDescription = "Voice chat between Parent and Baby.";
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = EditorBuildSettings.scenes.Where(s=>s.enabled).Select(s=>s.path).ToArray(),
                locationPathName = System.IO.Path.Combine(System.IO.Path.GetTempPath(),"HowardPuzzleChecks.app"),
                target = BuildTarget.StandaloneOSX,
                extraScriptingDefines = new[]{"HOWARD_PUZZLE_CHECKS"},
                options = BuildOptions.Development
            });
                Debug.Log($"Puzzle check build {report.summary.result} at {report.summary.outputPath}");
            }
            finally { PlayerSettings.iOS.microphoneUsageDescription = description; }
        }
    }
}
