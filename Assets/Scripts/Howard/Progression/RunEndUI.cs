using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace Howard.Progression
{
    public class RunEndUI : MonoBehaviour
    {
        [SerializeField] GameObject victoryPanel;
        [SerializeField] GameObject losePanel;
        [SerializeField] TMP_Text livesText;
        [SerializeField] Button backToPartyButton;
        [SerializeField] Volume hitOnceVolume;
        [SerializeField] Volume hitTwiceVolume;

        EscapeProgress m_Progress;

        void Awake()
        {
            if (victoryPanel && losePanel && backToPartyButton && hitOnceVolume && hitTwiceVolume)
                return;

            Debug.LogError("RunEndUI requires both end panels, the back button, and both low-life volumes.", this);
            enabled = false;
        }

        void OnEnable()
        {
            EscapeProgress.ActiveChanged += Bind;
            backToPartyButton.onClick.AddListener(RequestReturnToParty);
            Bind(EscapeProgress.Active);
        }

        void OnDisable()
        {
            EscapeProgress.ActiveChanged -= Bind;
            if (backToPartyButton)
                backToPartyButton.onClick.RemoveListener(RequestReturnToParty);
            Bind(null);
        }

        void Update()
        {
            var networkManager = NetworkManager.Singleton;
            if (!Debug.isDebugBuild || m_Progress == null || !m_Progress.IsSpawned ||
                networkManager == null || !networkManager.IsServer || Keyboard.current == null)
                return;
            if (Keyboard.current.f8Key.wasPressedThisFrame)
                m_Progress.FinishForTesting(true);
            else if (Keyboard.current.f9Key.wasPressedThisFrame)
                m_Progress.FinishForTesting(false);
        }

        void Bind(EscapeProgress progress)
        {
            if (m_Progress == progress)
            {
                Refresh();
                return;
            }

            if (m_Progress != null)
                m_Progress.StateChanged -= Refresh;
            m_Progress = progress;
            if (m_Progress != null)
                m_Progress.StateChanged += Refresh;
            Refresh();
        }

        void Refresh()
        {
            if (m_Progress == null)
            {
                if (victoryPanel) victoryPanel.SetActive(false);
                if (losePanel) losePanel.SetActive(false);
                if (backToPartyButton) backToPartyButton.gameObject.SetActive(false);
                SetVolume(hitOnceVolume, false);
                SetVolume(hitTwiceVolume, false);
                return;
            }

            int lives = m_Progress.Lives.Value;
            bool won = m_Progress.Complete.Value;
            bool lost = m_Progress.Lost.Value;
            bool finished = won || lost;

            Cursor.lockState = finished ? CursorLockMode.None : CursorLockMode.Locked;
            Cursor.visible = finished;

            if (livesText)
                livesText.text = $"Lives: {lives}/3";
            victoryPanel.SetActive(won);
            losePanel.SetActive(lost);
            backToPartyButton.gameObject.SetActive(finished &&
                NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer);

            SetVolume(hitOnceVolume, !finished && lives == 2);
            SetVolume(hitTwiceVolume, !finished && lives == 1);
        }

        static void SetVolume(Volume volume, bool active)
        {
            if (!volume) return;
            volume.weight = active ? 1f : 0f;
            if (volume.gameObject.activeSelf != active)
                volume.gameObject.SetActive(active);
        }

        void RequestReturnToParty()
        {
            if (m_Progress != null && m_Progress.Finished)
                m_Progress.RequestReturnToParty();
        }
    }
}
