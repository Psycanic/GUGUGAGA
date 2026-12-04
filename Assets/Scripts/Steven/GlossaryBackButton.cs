using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Put this on a Back button in the glossary. It hooks itself up to the
/// GlossaryMenu, so you don't need to set anything in the button's OnClick list.
///   Glossary panel's Back button -> Closes "Glossary"  (returns to the start page)
///   Detail panel's Back button   -> Closes "Detail"    (returns to the picture grid)
/// </summary>
[RequireComponent(typeof(Button))]
public class GlossaryBackButton : MonoBehaviour
{
    public enum BackTarget
    {
        Glossary,
        Detail
    }

    [Tooltip("Glossary = back to the start page. Detail = back to the picture grid.")]
    [SerializeField] private BackTarget closes = BackTarget.Detail;

    [Tooltip("Optional: found automatically if left empty.")]
    [SerializeField] private GlossaryMenu glossaryMenu;

    private void Awake()
    {
        if (glossaryMenu == null)
        {
#if UNITY_2023_1_OR_NEWER
            glossaryMenu = FindFirstObjectByType<GlossaryMenu>();
#else
            glossaryMenu = FindObjectOfType<GlossaryMenu>();
#endif
        }

        if (glossaryMenu == null)
        {
            Debug.LogWarning($"{name}: no GlossaryMenu found in the scene, so this Back button won't do anything.", this);
            return;
        }

        GetComponent<Button>().onClick.AddListener(GoBack);
    }

    private void GoBack()
    {
        if (closes == BackTarget.Glossary)
            glossaryMenu.CloseGlossary();
        else
            glossaryMenu.CloseDetail();
    }
}
