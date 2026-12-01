using TMPro;
using UnityEngine;

namespace Howard.Interaction
{
    [DefaultExecutionOrder(400)]
    public class PickupPrompt : MonoBehaviour
    {
        [SerializeField] PickupInteractor parent, baby;
        [SerializeField] GameObject panel;
        [SerializeField] TMP_Text itemNameLabel;
        [SerializeField] PickupTargetOutline outline;
        string lastName;

        void LateUpdate()
        {
            var source = parent;
            var target = source ? source.LocalTarget : null;
            if (!target)
            {
                source = baby;
                target = source ? source.LocalTarget : null;
            }

            ShowTarget(target, source ? source.ViewCamera : null);
        }

        void ShowTarget(PickupItem target, Camera view)
        {
            if (panel.activeSelf != (target != null)) panel.SetActive(target != null);
            if (!target) return;
            var displayName = target.DisplayName;
            if (lastName != displayName)
            {
                itemNameLabel.text = displayName;
                lastName = displayName;
            }
            outline.Draw(target, view);
        }

        void OnDisable()
        {
            lastName = null;
            if (panel != null) panel.SetActive(false);
        }
    }
}
