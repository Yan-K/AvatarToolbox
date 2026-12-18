using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>Scales, axes, capsules and the angles that the systems write down in their own ways.</summary>
    public static class Shapes
    {
        /// <summary>The largest of the three, signs aside.</summary>
        public static float MaxScale(Transform t)
        {
            var scale = Absolute(t.lossyScale);
            return Mathf.Max(scale.x, scale.y, scale.z);
        }

        /// <summary>To divide by: no signs, and nothing below 1e-6.</summary>
        public static Vector3 SafeScale(Transform t) => Vector3.Max(Absolute(t.lossyScale), Vector3.one * 1e-6f);

        /// <summary>The axes differ by no more than <paramref name="tolerance"/> of the largest, and none is 0.</summary>
        public static bool IsUniform(Vector3 scale, float tolerance = 0.01f)
        {
            scale = Absolute(scale);
            float least = Mathf.Min(scale.x, scale.y, scale.z), most = Mathf.Max(scale.x, scale.y, scale.z);
            return least > 0f && most - least <= tolerance * most;
        }

        /// <summary>
        /// Whether a direction in the world is along an axis of the object, within 0.1°. <paramref name="axis"/> is 0, 1 or 2, and
        /// the nearest one when it is not.
        /// </summary>
        public static bool IsLocalAxis(Transform t, Vector3 worldDirection, out int axis, out bool negative)
        {
            var local = Quaternion.Inverse(t.rotation) * worldDirection;
            var size = Absolute(local);
            axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
            negative = local[axis] < 0f;
            float along = size[axis];
            local[axis] = 0f;
            return along > 0f && Mathf.Atan2(local.magnitude, along) * Mathf.Rad2Deg <= 0.1f;
        }

        /// <summary>
        /// The centers of the two half spheres of a capsule whose height includes them; <paramref name="a"/> is the one at the end
        /// of the axis. Both are the center when the capsule is no longer than it is wide: then it is a sphere with the larger radius.
        /// All in the world, <paramref name="axis"/> of length 1.
        /// </summary>
        public static void Ends(Vector3 center, Vector3 axis, float height, float radiusA, float radiusB, out Vector3 a, out Vector3 b)
        {
            a = b = center;
            if (height * 0.5f <= Mathf.Max(radiusA, radiusB)) return;
            a += axis * (height * 0.5f - radiusA);
            b -= axis * (height * 0.5f - radiusB);
        }

        /// <summary>First around X, then around Y, last around Z, all fixed axes, as PhysBone does. Unity's Euler angles start with Z.</summary>
        public static Quaternion FromZyx(Vector3 degrees) =>
            Quaternion.AngleAxis(degrees.z, Vector3.forward) * Quaternion.AngleAxis(degrees.y, Vector3.up) * Quaternion.AngleAxis(degrees.x, Vector3.right);

        /// <summary>The reverse, −180–180 on every axis.</summary>
        public static Vector3 ToZyx(Quaternion rotation)
        {
            var m = Matrix4x4.Rotate(rotation);
            float y = Mathf.Asin(Mathf.Clamp(-m.m20, -1f, 1f));
            // Looking straight along the axis, X and Z turn the same way.
            bool locked = Mathf.Abs(m.m20) > 0.99999f;
            float x = locked ? Mathf.Atan2(-m.m12, m.m11) : Mathf.Atan2(m.m21, m.m22);
            float z = locked ? 0f : Mathf.Atan2(m.m10, m.m00);
            return new Vector3(x, y, z) * Mathf.Rad2Deg;
        }

        /// <summary>How far m_Stiffness of Dynamic Bone lets a bone turn.</summary>
        public static float StiffnessToAngle(float stiffness) => 2f * Mathf.Asin(1f - Mathf.Clamp01(stiffness)) * Mathf.Rad2Deg;
        public static float AngleToStiffness(float degrees) => 1f - Mathf.Sin(Mathf.Clamp(degrees, 0f, 180f) * 0.5f * Mathf.Deg2Rad);

        /// <summary>The shortest turn from one direction of length 1 to another. Unlike Unity's it is precise for small angles; for opposite ones it turns around X, or around Y if they are on X.</summary>
        internal static Quaternion Turn(Vector3 from, Vector3 to)
        {
            var across = Vector3.Cross(from, to);
            float along = (from + to).sqrMagnitude * 0.5f;
            float size = Mathf.Sqrt(across.sqrMagnitude + along * along);
            if (size > 1e-6f) return new Quaternion(across.x / size, across.y / size, across.z / size, along / size);
            var axis = Mathf.Abs(from.x) < 0.9f ? Vector3.right : Vector3.up;
            axis = (axis - from * Vector3.Dot(axis, from)).normalized;
            return new Quaternion(axis.x, axis.y, axis.z, 0f);
        }

        /// <summary>In degrees; precise for small angles, which Vector3.Angle is not.</summary>
        internal static float Angle(Vector3 a, Vector3 b) => Mathf.Atan2(Vector3.Cross(a, b).magnitude, Vector3.Dot(a, b)) * Mathf.Rad2Deg;

        private static Vector3 Absolute(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
    }
}
