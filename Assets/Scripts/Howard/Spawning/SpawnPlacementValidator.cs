using System.Collections.Generic;
using UnityEngine;

namespace Howard.Spawning
{
    // Shapes are measured about the prefab pivot at its authored scale. Project
    // each primitive onto the board axes; no temporary colliders or GameObjects.
    internal class SpawnPlacementValidator
    {
        struct Shape
        {
            public Vector3 center, x, y, z;
            public float radius;
            public bool box;
            public float Extent(Vector3 axis) => radius + Mathf.Abs(Vector3.Dot(axis, y)) +
                (box ? Mathf.Abs(Vector3.Dot(axis, x)) + Mathf.Abs(Vector3.Dot(axis, z)) : 0);
        }

        readonly List<Shape> shapes = new();

        internal static bool Orthogonal(Transform t)
        {
            Vector3 x = t.TransformVector(Vector3.right).normalized;
            Vector3 y = t.TransformVector(Vector3.up).normalized;
            Vector3 z = t.TransformVector(Vector3.forward).normalized;
            return Vector3.Dot(x, t.right) > 0.9999f && Vector3.Dot(y, t.up) > 0.9999f &&
                   Vector3.Dot(z, t.forward) > 0.9999f &&
                   Mathf.Abs(Vector3.Dot(x,y)) < 0.0001f && Mathf.Abs(Vector3.Dot(y,z)) < 0.0001f &&
                   Mathf.Abs(Vector3.Dot(z,x)) < 0.0001f;
        }

        internal static SpawnPlacementValidator Measure(GameObject prefab)
        {
            var result = new SpawnPlacementValidator();
            Quaternion inverse = Quaternion.Inverse(prefab.transform.rotation);
            var rootBody = prefab.GetComponent<Rigidbody>();
            foreach (Collider c in prefab.GetComponentsInChildren<Collider>(true))
            {
                if (!c.enabled || c.isTrigger) continue;
                Transform t = c.transform;
                bool active = true;
                for (var node = t; node != null; node = node.parent) active &= node.gameObject.activeSelf;
                if (!active) continue;
                if (!Orthogonal(t) || rootBody == null || c.GetComponentInParent<Rigidbody>(true) != rootBody)
                {
                    Debug.LogWarning($"Unsupported transform or nested rigidbody at {t.name} on {prefab.name}.", prefab);
                    return null;
                }
                Vector3 scale = t.lossyScale;
                Shape s = default;
                Vector3 center;
                switch (c)
                {
                    case BoxCollider b:
                        center = b.center;
                        s.box = true;
                        s.x = inverse * t.TransformVector(Vector3.right * b.size.x / 2);
                        s.y = inverse * t.TransformVector(Vector3.up * b.size.y / 2);
                        s.z = inverse * t.TransformVector(Vector3.forward * b.size.z / 2);
                        break;
                    case SphereCollider ball:
                        center = ball.center;
                        s.radius = ball.radius * Mathf.Max(scale.x, Mathf.Max(scale.y,scale.z));
                        break;
                    case CapsuleCollider cap:
                        center = cap.center;
                        int axis = cap.direction;
                        s.radius = cap.radius * Mathf.Max(scale[(axis+1)%3], scale[(axis+2)%3]);
                        Vector3 direction = axis == 0 ? t.right : axis == 1 ? t.up : t.forward;
                        s.y = inverse * direction * Mathf.Max(0, cap.height * scale[axis] / 2 - s.radius);
                        break;
                    default: return null;
                }
                s.center = inverse * (t.TransformPoint(center) - prefab.transform.position);
                result.shapes.Add(s);
            }
            return result.shapes.Count == 0 ? null : result;
        }

        void Project(Vector3 axis, Quaternion rotation, out float low, out float high)
        {
            axis = Quaternion.Inverse(rotation) * axis;
            low = float.PositiveInfinity;
            high = float.NegativeInfinity;
            foreach (var shape in shapes)
            {
                float center = Vector3.Dot(axis, shape.center), extent = shape.Extent(axis);
                low = Mathf.Min(low, center - extent);
                high = Mathf.Max(high, center + extent);
            }
        }

        internal enum Failure { None, Footprint, Outside, Blocked }

        internal Failure Place(BoxCollider board, ShelfSpawnSurface region, Vector3 area, Vector3 half, Quaternion areaRotation,
            Quaternion prefabRotation, bool yaw, System.Random rng, float gap, float clearance, int mask,
            out Vector3 position, out Quaternion rotation)
        {
            Transform t = region ? region.transform : board.transform;
            var scale = t.lossyScale;
            Vector3 edge = region
                ? new Vector3(region.size.x * scale.x / 2 - region.edgePadding, 0, region.size.y * scale.z / 2 - region.edgePadding)
                : Vector3.Scale(board.size, scale) / 2;
            Vector3 top = region ? t.position : t.TransformPoint(board.center) + t.up * edge.y;
            rotation = t.rotation * Quaternion.Euler(0, yaw ? (float)rng.NextDouble()*360 : 0, 0) * prefabRotation;
            position = default;
            Vector3 low = default, high = default, offset = default;
            for (int i = 0; i < 3; i++)
            {
                Vector3 axis = i == 0 ? t.right : i == 1 ? t.up : t.forward;
                Project(axis, rotation, out float min, out float max);
                low[i] = min;
                high[i] = max;
                if (i == 1) { offset.y = gap - min; continue; }

                // Intersect the shelf and spawn box projections before sampling,
                // even when the board extends well outside the volume.
                Vector3 a = Quaternion.Inverse(areaRotation) * axis;
                float span = Mathf.Abs(a.x)*half.x + Mathf.Abs(a.y)*half.y + Mathf.Abs(a.z)*half.z;
                float mid = Vector3.Dot(area - top, axis);
                float from = (region ? -edge[i] : Mathf.Max(-edge[i], mid - span)) - min;
                float to = (region ? edge[i] : Mathf.Min(edge[i], mid + span)) - max;
                if (from > to) return Failure.Footprint;
                offset[i] = Mathf.Lerp(from, to, (float)rng.NextDouble());
            }
            position = top + t.rotation * offset;
            for (int i = 0; !region && i < 3; i++)
            {
                Vector3 axis = areaRotation * (i == 0 ? Vector3.right : i == 1 ? Vector3.up : Vector3.forward);
                Project(axis, rotation, out float min, out float max);
                float pivot = Vector3.Dot(position - area, axis);
                if (pivot + min < -half[i] || pivot + max > half[i]) return Failure.Outside;
            }
            // A conservative box encloses the whole compound. Only this board is
            // exempt: its plane and four edges have already been checked exactly.
            Vector3 center = position + t.rotation * ((low + high) / 2);
            Vector3 extents = (high - low) / 2;
            if (region)
            {
                // Probe the edited marker against the actual board, including the corners
                // of the full projected hull. A moved marker over empty air cannot spawn.
                var baseCenter = center - t.up * (extents.y + gap);
                for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                {
                    Vector3 point = baseCenter + t.right * (extents.x * x) + t.forward * (extents.z * z);
                    if (!region.support.Raycast(new Ray(point + t.up * .015f, -t.up), out var hit, .03f) ||
                        Mathf.Abs(hit.distance - .015f) > .003f || Vector3.Dot(hit.normal, t.up) < .98f)
                        return Failure.Footprint;
                }
                // Keep the probe just above the board. Check the entire mesh, including
                // its central wall, other boards and brackets, even when they share one collider.
                const float skin = .003f;
                var lift = (clearance + skin) * .5f;
                var probe = extents + new Vector3(clearance, (clearance - skin) * .5f, clearance);
                if (Physics.CheckBox(center + t.up * lift, probe, t.rotation, mask, QueryTriggerInteraction.Ignore) ||
                    (mask != Physics.AllLayers && Physics.CheckBox(center + t.up * skin * .5f,
                        extents - Vector3.up * skin * .5f, t.rotation, ~mask, QueryTriggerInteraction.Ignore)))
                    return Failure.Blocked;
                return Failure.None;
            }
            if (Obstructed(center, extents + Vector3.one * clearance, t.rotation, mask, board) ||
                (mask != Physics.AllLayers && Obstructed(center, extents, t.rotation, ~mask, board)))
                return Failure.Blocked;
            return Failure.None;
        }

        static bool Obstructed(Vector3 center, Vector3 extents, Quaternion rotation, int mask, Collider board)
        {
            foreach (var hit in Physics.OverlapBox(center, extents, rotation, mask, QueryTriggerInteraction.Ignore))
                if (hit != board) return true;
            return false;
        }
    }
}
