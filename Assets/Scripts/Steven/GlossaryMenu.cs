using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Controls the monster glossary:
///   Start page  --(Glossary button)-->  grid of monster pictures  --(click a picture)-->  detail page
/// Escape (or gamepad B / East) goes back one level.
/// </summary>
public class GlossaryMenu : MonoBehaviour
{
    [Header("Monsters (shown in this order)")]
    [SerializeField] private List<MonsterData> monsters = new List<MonsterData>();

    [Header("Panels")]
    [Tooltip("Full-screen panel holding the grid of monster pictures.")]
    [SerializeField] private GameObject glossaryPanel;

    [Tooltip("Full-screen panel with the large picture and descriptions. Should sit above the glossary panel in the hierarchy (lower = drawn on top).")]
    [SerializeField] private GameObject detailPanel;

    [Tooltip("Optional: the start page's buttons/title, hidden while the glossary is open.")]
    [SerializeField] private GameObject startMenuContent;

    [Header("Grid")]
    [Tooltip("The 'Content' object of the Scroll View (has the Grid Layout Group).")]
    [SerializeField] private Transform gridContent;

    [Tooltip("Prefab with a MonsterEntryButton component.")]
    [SerializeField] private MonsterEntryButton entryPrefab;

    [Tooltip("Optional: the grid's Scroll View, reset to the top on open.")]
    [SerializeField] private ScrollRect gridScroll;

    [Header("Detail page")]
    [SerializeField] private Image detailImage;
    [SerializeField] private TMP_Text detailName;
    [SerializeField] private TMP_Text detailDescription;

    [Tooltip("Optional: text that lists the monster's facts (Habitat, Weakness, ...).")]
    [SerializeField] private TMP_Text detailFacts;

    [Tooltip("Optional: Scroll View around the description, reset to the top for each monster.")]
    [SerializeField] private ScrollRect detailScroll;

    [Header("Keyboard / gamepad focus (optional)")]
    [Tooltip("Highlight a button automatically when a menu opens, so keyboard and gamepad players can navigate.")]
    [SerializeField] private bool autoSelectForGamepad = true;

    [Tooltip("The Glossary button on the start page (focus returns here when the glossary closes).")]
    [SerializeField] private Selectable glossaryButton;

    [Tooltip("The Back button on the detail page.")]
    [SerializeField] private Selectable detailBackButton;

    private readonly List<MonsterEntryButton> entries = new List<MonsterEntryButton>();
    private MonsterEntryButton lastOpenedEntry;
    private bool gridBuilt;

    private void Awake()
    {
        if (glossaryPanel != null) glossaryPanel.SetActive(false);
        if (detailPanel != null) detailPanel.SetActive(false);
    }

    private void Update()
    {
        if (!BackPressed()) return;

        if (detailPanel != null && detailPanel.activeSelf)
            CloseDetail();
        else if (glossaryPanel != null && glossaryPanel.activeSelf)
            CloseGlossary();
    }

    // ---------- Hook these up to buttons (OnClick) ----------

    /// <summary>Start page "Glossary" button.</summary>
    public void OpenGlossary()
    {
        BuildGrid();

        glossaryPanel.SetActive(true);
        detailPanel.SetActive(false);
        if (startMenuContent != null) startMenuContent.SetActive(false);

        if (gridScroll != null) gridScroll.verticalNormalizedPosition = 1f;

        Select(entries.Count > 0 ? entries[0].Button : null);
    }

    /// <summary>"Back" button on the glossary grid.</summary>
    public void CloseGlossary()
    {
        detailPanel.SetActive(false);
        glossaryPanel.SetActive(false);
        if (startMenuContent != null) startMenuContent.SetActive(true);

        Select(glossaryButton);
    }

    /// <summary>"Back" button on the detail page.</summary>
    public void CloseDetail()
    {
        detailPanel.SetActive(false);
        Select(lastOpenedEntry != null ? lastOpenedEntry.Button : null);
    }

    // ---------- Detail page ----------

    public void ShowDetail(MonsterData monster)
    {
        if (monster == null) return;

        if (detailImage != null)
        {
            detailImage.sprite = monster.LargeImage;
            detailImage.preserveAspect = true;
        }

        if (detailName != null) detailName.text = monster.monsterName;
        if (detailDescription != null) detailDescription.text = monster.description;

        if (detailFacts != null)
        {
            var sb = new StringBuilder();
            foreach (var fact in monster.facts)
            {
                if (fact == null || string.IsNullOrWhiteSpace(fact.label)) continue;
                sb.AppendLine($"<b>{fact.label}:</b> {fact.value}");
            }
            detailFacts.text = sb.ToString();
            detailFacts.gameObject.SetActive(sb.Length > 0);
        }

        detailPanel.SetActive(true);

        if (detailScroll != null) detailScroll.verticalNormalizedPosition = 1f;

        Select(detailBackButton);
    }

    // ---------- Internals ----------

    private void OnEntryClicked(MonsterEntryButton entry)
    {
        lastOpenedEntry = entry;
        ShowDetail(entry.Monster);
    }

    private void BuildGrid()
    {
        if (gridBuilt) return;
        gridBuilt = true;

        // Clear any placeholder children (but keep the template if it lives in the scene).
        for (int i = gridContent.childCount - 1; i >= 0; i--)
        {
            Transform child = gridContent.GetChild(i);
            if (entryPrefab != null && child == entryPrefab.transform)
            {
                child.gameObject.SetActive(false);
                continue;
            }
            Destroy(child.gameObject);
        }

        foreach (MonsterData monster in monsters)
        {
            if (monster == null) continue;

            MonsterEntryButton entry = Instantiate(entryPrefab, gridContent);
            entry.gameObject.SetActive(true);
            entry.name = "Entry_" + monster.monsterName;
            entry.Setup(monster, OnEntryClicked);
            entries.Add(entry);
        }
    }

    private void Select(Selectable target)
    {
        if (!autoSelectForGamepad || EventSystem.current == null) return;
        EventSystem.current.SetSelectedGameObject(target != null ? target.gameObject : null);
    }

    private static bool BackPressed()
    {
#if ENABLE_INPUT_SYSTEM
        if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame) return true;
        if (Gamepad.current != null && Gamepad.current.buttonEast.wasPressedThisFrame) return true;
        return false;
#else
        return Input.GetKeyDown(KeyCode.Escape);
#endif
    }
}
