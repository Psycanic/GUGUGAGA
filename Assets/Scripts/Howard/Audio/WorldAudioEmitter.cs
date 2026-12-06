using UnityEngine;

namespace Howard.Audio
{
    [RequireComponent(typeof(AudioSource))]
    public class WorldAudioEmitter : MonoBehaviour
    {
        [Range(0, .25f)] public float pitchVariation;
        public AudioClip pickup, thrown, impact, death, collect, unlock;
        public AudioClip footstep;
        [Min(.1f)] public float stride = 1.8f;
        float travelled;
        Vector3 previous;
        AudioSource source;
        float pitch;
        void Awake()
        {
            source = GetComponent<AudioSource>();
            pitch = source.pitch;
            previous = transform.position;
        }
        void LateUpdate()
        {
            if (!footstep) return;
            Vector3 delta = transform.position - previous;
            previous = transform.position;
            float distance = new Vector2(delta.x,delta.z).magnitude;
            if (distance > stride * 2) { travelled = 0; return; }
            travelled += distance;
            if (travelled < stride) return;
            travelled %= stride;
            Play(footstep);
        }
        public void Play(AudioClip clip)
        {
            if (!clip) return;
            source.pitch = pitch + Random.Range(-pitchVariation, pitchVariation);
            source.PlayOneShot(clip);
        }
    }
}
