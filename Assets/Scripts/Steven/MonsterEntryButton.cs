using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Put this on the prefab used for each picture in the glossary grid.
/// The prefab needs a Button, plus a child Image for the picture.
/// </summary>
[RequireComponent(typeof(Button))]
public class MonsterEntryButton : MonoBehaviour
{
    [Tooltip("Image that shows the monster's thumbnail.")]
    [SerializeField] private Image picture;

    [Tooltip("Optional: label under the picture showing the monster's name.")]
    [SerializeField] private TMP_Text nameLabel;

    public MonsterData Monster { get; private set; }
    public Button Button { get; private set; }

    public void Setup(MonsterData monster, Action<MonsterEntryButton> onClicked)
    {
        Monster = monster;
        Button = GetComponent<Button>();

        if (picture != null)
        {
            picture.sprite = monster.thumbnail;
            picture.preserveAspect = true;
        }

        if (nameLabel != null)
            nameLabel.text = monster.monsterName;

        Button.onClick.RemoveAllListeners();
        Button.onClick.AddListener(() => onClicked?.Invoke(this));
    }
}
