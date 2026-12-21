using UnityEngine;

namespace YanK.PhysicsConverter
{
    public enum ColliderShape { Sphere = 0, Capsule = 1, Plane = 2 }

    /// <summary>
    /// A collider, in world meters. One source component can give several. The same object stands for the same collider of the
    /// target, so a collider that several chains use must be one object.
    /// </summary>
    public sealed class ColliderSpec
    {
        public SystemId System;
        /// <summary>Null when the collider has no component of its own and is written in the list of the chain (JigglePhysics). Never the chain's component.</summary>
        public Component Source;
        /// <summary>Which one of the component: the spheres of VRM 0.x, the mirrored side of MagicaCloth2.</summary>
        public int Part;
        /// <summary>What it moves with; never null.</summary>
        public Transform Bone;
        public bool Enabled = true;

        public ColliderShape Shape;
        /// <summary>Sphere: both the center. Capsule: the centers of the two half spheres. Plane: both a point on it.</summary>
        public Vector3 A, B;
        /// <summary>0 for a plane.</summary>
        public float RadiusA, RadiusB;
        /// <summary>Plane: the side the bones stay on; 0 for the others.</summary>
        public Vector3 Normal;
        /// <summary>Keeps the bones inside; never for a plane.</summary>
        public bool Inside;
        /// <summary>Bones that touch it count as spheres.</summary>
        public bool SpheresOnly;
        /// <summary>Also hits chains that don't list it; null = it does not.</summary>
        public GlobalCollision Global;

        public readonly FeatureLog Used = new FeatureLog();
        public Mirror Mirror;
    }
}
