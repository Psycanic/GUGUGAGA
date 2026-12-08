using UnityEngine;

namespace Howard.Spawning
{
    // Local X/Z define the editable rectangle. Local Y is the height of the board top.
    public sealed class ShelfSpawnSurface : MonoBehaviour
    {
        public Collider support;
        public Vector2 size = Vector2.one;
        [Min(0)] public float edgePadding = .015f;
        [Min(1)] public int level = 1;
        [Tooltip("Zero allows as many items as physically fit.")]
        [Min(0)] public int capacity;
        public bool showGizmo = true;

        internal bool Usable => isActiveAndEnabled && support && support.enabled &&
            support.gameObject.activeInHierarchy && !support.isTrigger && !support.attachedRigidbody &&
            support.gameObject.scene == gameObject.scene && size.x > 0 && size.y > 0 &&
            SpawnPlacementValidator.Orthogonal(transform);

        internal void DrawRegion()
        {
            if (!showGizmo || !enabled) return;
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = Color.Lerp(Color.cyan, Color.yellow, (level % 5) / 4f);
            Gizmos.DrawWireCube(Vector3.zero, new Vector3(size.x, .002f, size.y));
        }
    }
}
