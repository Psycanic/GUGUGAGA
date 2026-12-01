using UnityEditor;
using UnityEngine;

// Editor-only view of the replicated state; the disabled control keeps it read-only.
[CustomEditor(typeof(EnemyBrain))]
sealed class EnemyBrainEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        using (new EditorGUI.DisabledScope(true))
            EditorGUILayout.EnumPopup("Current State", ((EnemyBrain)target).CurrentState);

        if (Application.isPlaying)
            Repaint();
    }
}
