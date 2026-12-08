using TMPro;
using UnityEngine;

namespace Howard.Interaction
{
    [DefaultExecutionOrder(400)]
    public class PickupPrompt : MonoBehaviour
    {
        [SerializeField] PickupInteractor parent, baby;
        [SerializeField] GameObject panel;
        [SerializeField] TMP_Text itemNameLabel, actionLabel;
        [SerializeField] PickupTargetOutline outline;
        [SerializeField, Min(100)] float stationPanelWidth = 470;
        string lastName;
        RectTransform panelRect;
        float pickupWidth;

        void Awake()
        {
            panelRect = panel.GetComponent<RectTransform>();
            pickupWidth = panelRect.sizeDelta.x;
        }

        void LateUpdate()
        {
            var source = parent && (parent.LocalTarget || parent.Station) ? parent : baby;
            var target = source ? source.LocalTarget : null;
            var station = source && source.isActiveAndEnabled && source.IsSpawned && source.IsOwner ? source.Station : null;
            bool visible = target || station;
            if (panel.activeSelf != visible) panel.SetActive(visible);
            if (!visible) return;
            float width = station ? stationPanelWidth : pickupWidth;
            if (panelRect.sizeDelta.x != width)
                panelRect.sizeDelta = new Vector2(width, panelRect.sizeDelta.y);
            var displayName = station ? station.Label(source) : target.DisplayName;
            if (lastName != displayName)
            {
                itemNameLabel.text = displayName;
                lastName = displayName;
            }
            actionLabel.text = station ? $"[{source.UseKeyLabel}] Use" : "[Left Click] Pick Up";
            outline.Draw(station ? station.renderers : target.OutlineRenderers, source.ViewCamera);
        }

        void OnDisable()
        {
            lastName = null;
            if (panel != null) panel.SetActive(false);
        }
    }
}
