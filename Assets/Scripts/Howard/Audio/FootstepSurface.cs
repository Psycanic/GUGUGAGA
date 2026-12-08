using UnityEngine;

namespace Howard.Audio
{
    [RequireComponent(typeof(Collider))]
    public class FootstepSurface : MonoBehaviour
    {
        public bool wet, squeaky;
        [Min(0)] public float cooldown = 1.5f, noiseRadius = 8, loudness = 1;
        [Range(0f, 1f)] public float squeakVolume = 1f;
        internal double nextSqueak;
    }
}
