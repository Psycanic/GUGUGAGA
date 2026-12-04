using UnityEngine;
using UnityEngine.Audio;

namespace Howard.Audio
{
    public class AudioManager : MonoBehaviour
    {
        public AudioMixer mixer;
        [Range(-80, 0)] public float master, music, sfx, ambient, voice;
        static AudioMixerGroup voiceGroup;
        bool settingsChanged;

        void Start()
        {
            voiceGroup = System.Array.Find(mixer.FindMatchingGroups("Voice"), g => g.name == "Voice");
            foreach (var tap in FindObjectsByType<VoiceFilterRunner>(FindObjectsSortMode.None))
                RouteVoice(tap.GetComponent<AudioSource>());
            Apply();
        }
        public static void RouteVoice(AudioSource tap)
        {
            if (voiceGroup) tap.outputAudioMixerGroup = voiceGroup;
        }
        void OnDestroy() => voiceGroup = null;
        void OnValidate() => settingsChanged = true;
        void Update()
        {
            if (settingsChanged) Apply();
        }
        [ContextMenu("Apply Mixer Volumes")]
        public void Apply()
        {
            settingsChanged = false;
            mixer.SetFloat("Master", master);
            mixer.SetFloat("Music", music);
            mixer.SetFloat("SFX", sfx);
            mixer.SetFloat("Ambient", ambient);
            mixer.SetFloat("Voice", voice);
        }
    }
}
