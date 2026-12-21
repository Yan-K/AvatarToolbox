using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // Units, the same in all models: lengths and positions are world meters in the pose at the time of reading, directions are
    // world unit vectors, angles are degrees, and forces are shares per step of 1/60 s. Lists are never null.

    /// <summary>Where along a chain a curve is read.</summary>
    public enum CurveAxis
    {
        /// <summary>There is no curve.</summary>
        None = 0,
        /// <summary>The number of the segment, over the deepest chain of the component (forces, limits and stretch of PhysBone).</summary>
        BoneIndex = 1,
        /// <summary>The number of the joint, over the deepest chain of the component (radius of PhysBone, ImitatedPhysics).</summary>
        JointIndex = 2,
        /// <summary>The length from the root over the longest one from that root (Dynamic Bone).</summary>
        Length = 3,
        /// <summary>The length from the nearest fixed point over the longest one in the component (MagicaCloth2).</summary>
        ComponentDepth = 4,
        /// <summary><see cref="JointIndex"/> of the parent joint (only immobileCurve of ImitatedPhysics).</summary>
        ParentJoint = 5,
    }

    /// <summary>A field and its curve as the source has them. The curve always multiplies: what counts is Value × Curve(t).</summary>
    public sealed class CurveParam
    {
        /// <summary>The field itself, in the source's unit.</summary>
        public float Value;
        /// <summary>Null when there is none; one without keys is none.</summary>
        public AnimationCurve Curve;
        /// <summary>None without a curve.</summary>
        public CurveAxis Axis;
        /// <summary>The value in <see cref="BoneSample"/> = what counts × Factor. NaN: not proportional, so the curve can't be carried over as it is.</summary>
        public float Factor = float.NaN;

        public float At(float t) => Curve == null ? Value : Value * Curve.Evaluate(t);

        /// <summary>A copy with tangents, weights and wrap modes; null becomes a curve without keys.</summary>
        public static AnimationCurve Clone(AnimationCurve source) =>
            source == null ? new AnimationCurve() : new AnimationCurve(source.keys) { preWrapMode = source.preWrapMode, postWrapMode = source.postWrapMode };
    }

    public enum ParamId
    {
        Return, Keep, Stiffness, Gravity, GravityFalloff, Follow, Radius,
        LimitMain, LimitYaw, LimitRotationX, LimitRotationY, LimitRotationZ,
        MaxStretch, MaxSquish, StretchMotion, Friction,
    }

    /// <summary>One source component, or one spring of VRM 1.0.</summary>
    public sealed class ChainSet : SourceModel
    {
        /// <summary>The source's root field as it is; null when it is empty.</summary>
        public Transform RootField;
        /// <summary>One for each root, at least one.</summary>
        public readonly List<Chain> Chains = new List<Chain>();
        public ForkMode Fork;
        /// <summary>Bending adds up along the chain (PhysBone, ImitatedPhysics, VRM, JigglePhysics).</summary>
        public bool Accumulates;
        /// <summary>The rest pose follows the animation every frame (Dynamic Bone, ImitatedPhysics, JigglePhysics, PhysBone when animated).</summary>
        public bool FollowsAnimation;
        /// <summary>The bones go back to the rest pose when the component is turned off.</summary>
        public bool ResetOnDisable;
        /// <summary>
        /// The start of the names of the Animator parameters that the chain writes, as the Parameter of PhysBone: {p}_Angle,
        /// {p}_Stretch, {p}_Squish, {p}_IsGrabbed and {p}_IsPosed. Null when it writes none, or names that don't follow this.
        /// </summary>
        public string Parameter;
        /// <summary>Steps per second of the source; 0 = one per frame.</summary>
        public float NativeRate = 60f;
        /// <summary>How the source takes a step; only for simulating it.</summary>
        public SourceStep Step;

        /// <summary>Only what the source has.</summary>
        public readonly Dictionary<ParamId, CurveParam> Params = new Dictionary<ParamId, CurveParam>();
        /// <summary>Empty: follows nothing, so it has all of its inertia.</summary>
        public readonly List<InertiaFollow> Inertias = new List<InertiaFollow>();

        /// <summary>What the user excluded, each with all that is under it, without nulls and repeats.</summary>
        public readonly List<Transform> Exclusions = new List<Transform>();
        /// <summary>Branches left out by rule: roots of other components, objects this tool added.</summary>
        public readonly List<Transform> ImpliedExclusions = new List<Transform>();

        /// <summary>In the order of the source's list.</summary>
        public readonly List<ColliderSpec> Colliders = new List<ColliderSpec>();
        /// <summary>Collisions with colliders that are not in the list; null = none.</summary>
        public GlobalCollision GlobalCollision;
        /// <summary>Only the spheres at the joints collide, not the capsules between them.</summary>
        public bool BonesAsSpheres;
        /// <summary>0–1: the speed lost in each step while touching; 0 = none.</summary>
        public float Friction;

        /// <summary>Null when the source belongs to no family.</summary>
        public Mirror Mirror;
    }

    [Flags]
    public enum SourceStep
    {
        /// <summary>Gravity is a force added in each step.</summary>
        Force = 0,
        /// <summary>Pulls to a point exactly one bone length away from the parent joint (PhysBone, ImitatedPhysics 1.1).</summary>
        FixedLength = 1,
        /// <summary>Keeps the movement from before the bone length is restored (PhysBone Simplified).</summary>
        RawMotion = 2,
        /// <summary>Can't be simulated.</summary>
        Unknown = 4,
    }

    public sealed class GlobalCollision
    {
        /// <summary>The avatar itself, and other avatars. Without <see cref="Filtered"/> both are allowed, whatever these say.</summary>
        public bool Self = true, Others = true;
        public bool Filtered;
    }

    /// <summary>What a bone with several children does.</summary>
    public enum ForkMode
    {
        /// <summary>It does not move, and each child starts anew from a fixed point.</summary>
        Ignore = 0,
        /// <summary>It follows its first child; the others are fixed to it.</summary>
        First = 1,
        /// <summary>It turns to the average of all children.</summary>
        Average = 2,
        /// <summary>It does not turn, but the children still move away from their places (Dynamic Bone).</summary>
        Shift = 3,
    }

    public sealed class Chain
    {
        public Transform Root;
        /// <summary>The root first; parents come before their children, depth first, in sibling order.</summary>
        public readonly List<BoneSample> Bones = new List<BoneSample>();
    }

    /// <summary>A joint, and the parameters of the segment from its parent joint to it: they always belong to the tip of a segment.</summary>
    public sealed class BoneSample
    {
        /// <summary>Null for an end that has no object.</summary>
        public Transform Bone;
        /// <summary>Index in <see cref="Chain.Bones"/>; −1 for the root.</summary>
        public int Parent = -1;
        /// <summary>Segments from the root.</summary>
        public int Depth;
        /// <summary>At rest.</summary>
        public Vector3 Position;
        /// <summary>For an end without an object: its place in the local space of the parent joint.</summary>
        public Vector3 LocalOffset;
        /// <summary>From the parent joint; 0 for the root.</summary>
        public float Length;
        /// <summary>Fixed to the parent bone, so the segment before it is not simulated and has no parameters.</summary>
        public bool Anchored;
        /// <summary>The simulation turns this bone.</summary>
        public bool Rotates;
        public AxisPosition Axis;

        /// <summary>E, 0–1: the share of the way back to rest in each step.</summary>
        public float Return = 1f;
        /// <summary>M, 0–1: the share of the speed kept in each step.</summary>
        public float Keep;
        /// <summary>Empty = no gravity; two at most (Dynamic Bone).</summary>
        public readonly List<GravityPull> Gravity = new List<GravityPull>(1);
        /// <summary>0–1 for each of <see cref="ChainSet.Inertias"/>.</summary>
        public float[] Follow = Array.Empty<float>();
        /// <summary>Null = no limit.</summary>
        public AngleLimit Limit;
        /// <summary>Null = keeps its length.</summary>
        public Stretch Stretch;

        /// <summary>0 = does not collide. Anchored joints have one as well: a capsule may start there.</summary>
        public float Radius;
        /// <summary>The fields as they are, for systems with parameters on every joint (VRM); null for the others.</summary>
        public Dictionary<string, FieldValue> Mirror;
    }

    /// <summary>The place of a joint on every <see cref="CurveAxis"/>, 0–1.</summary>
    public struct AxisPosition
    {
        public float BoneIndex, JointIndex, Length, ComponentDepth, ParentJoint;

        public float At(CurveAxis axis) => axis switch
        {
            CurveAxis.BoneIndex => BoneIndex,
            CurveAxis.JointIndex => JointIndex,
            CurveAxis.Length => Length,
            CurveAxis.ComponentDepth => ComponentDepth,
            CurveAxis.ParentJoint => ParentJoint,
            _ => 0f,
        };
    }

    /// <summary>The turn that gravity falloff looks at.</summary>
    public enum FalloffBasis
    {
        None,
        /// <summary>How far this segment is from its rest direction (ImitatedPhysics).</summary>
        Bone,
        /// <summary>All that the bone turned from the first pose, with the bends before it and the parent's turn (PhysBone).</summary>
        BoneTotal,
        /// <summary>Only what the root turned from the first pose (m_Gravity of Dynamic Bone).</summary>
        RootRotation,
    }

    public struct GravityPull
    {
        public Vector3 Direction;
        /// <summary>0–90: how far a single segment hangs down when its rest direction is at a right angle to <see cref="Direction"/>.</summary>
        public float SagDegrees;
        /// <summary>The same force in m/s². Counts instead of <see cref="SagDegrees"/> when that is over 89.</summary>
        public float Acceleration;
        /// <summary>0–1: how much is taken off in the first pose; 0 = always all of it.</summary>
        public float Falloff;
        public FalloffBasis Basis;
    }

    public sealed class InertiaFollow
    {
        /// <summary>What is followed; null = the movement of the whole in the world.</summary>
        public Transform Reference;
        /// <summary>Takes out the movement.</summary>
        public bool Position = true;
        /// <summary>Takes out the turning.</summary>
        public bool Rotation = true;
    }

    public enum LimitShape { Cone = 1, Hinge = 2, Polar = 3 }

    /// <summary>
    /// In the limit's own space +Y is the direction of the bone at rest. Cone: the angle from +Y. Hinge: turns around X only.
    /// Polar: pitch = atan2(z, y), yaw = asin(x).
    /// </summary>
    public sealed class AngleLimit
    {
        public LimitShape Shape;
        /// <summary>Cone: from the middle, 0–180. Hinge: to either side, 0–180. Polar: pitch to either side, 0–180.</summary>
        public float MaxDegrees;
        /// <summary>Polar: yaw to either side, 0–180; 0 for the others.</summary>
        public float MaxYawDegrees;
        /// <summary>From the limit's space to the local space of the parent joint's bone at rest.</summary>
        public Quaternion Frame = Quaternion.identity;
        /// <summary>Measured from the parent bone as simulated; otherwise from the animated pose (Dynamic Bone).</summary>
        public bool FollowsParent = true;
        /// <summary>1 = can't be passed; less in MagicaCloth2 and JigglePhysics.</summary>
        public float Hardness = 1f;
    }

    public sealed class Stretch
    {
        /// <summary>How much longer it can get, in lengths.</summary>
        public float MaxStretch;
        /// <summary>How much shorter it can get, 0–1.</summary>
        public float MaxSquish;
        /// <summary>How much of it comes from movement, 0–1.</summary>
        public float Motion;
    }
}
