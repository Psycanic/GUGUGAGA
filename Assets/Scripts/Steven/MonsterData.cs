using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// One monster in the glossary. Create these as assets:
/// Project window > right-click > Create > Glossary > Monster Entry
/// </summary>
[CreateAssetMenu(fileName = "NewMonster", menuName = "Glossary/Monster Entry")]
public class MonsterData : ScriptableObject
{
    [Header("Basics")]
    public string monsterName = "New Monster";

    [Tooltip("Small picture shown in the glossary grid.")]
    public Sprite thumbnail;

    [Tooltip("Large picture shown on the detail page. If left empty, the thumbnail is used.")]
    public Sprite portrait;

    [Header("Descriptions")]
    [TextArea(3, 12)]
    public string description;

    [Tooltip("Optional short facts, e.g. Habitat: Swamp / Weakness: Fire.")]
    public List<MonsterFact> facts = new List<MonsterFact>();

    /// <summary>The picture to show on the detail page.</summary>
    public Sprite LargeImage => portrait != null ? portrait : thumbnail;
}

[System.Serializable]
public class MonsterFact
{
    public string label;
    public string value;
}
