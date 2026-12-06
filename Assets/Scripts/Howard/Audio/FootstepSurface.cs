using UnityEngine;

namespace Howard.Audio
{
    [RequireComponent(typeof(BoxCollider))]
    public class FootstepSurface : MonoBehaviour
    {
        public bool wet, squeaky;
        [Min(0)] public float cooldown = 1.5f, noiseRadius = 8, loudness = 1;
        internal double nextSqueak;
    }
}
