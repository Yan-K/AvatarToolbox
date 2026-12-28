using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace YanK.PhysicsConverter
{
    /// <summary>The object that the MagicaCloth2 components that are written go on.</summary>
    public enum MagicaLocation
    {
        /// <summary>Where the original is, or where it swings the same when it would not there.</summary>
        OriginalObject,
        /// <summary>All of them on the root of the source, also those that swing differently there.</summary>
        AvatarRoot,
    }

    /// <summary>The curves of a MagicaCloth2 component that several sources go into. They run along its longest chain.</summary>
    public enum MergedCurves
    {
        /// <summary>In steps, so that every chain gets the values it would have alone, as far as they fit.</summary>
        Stepped,
        /// <summary>As for one chain: easier to edit, but chains of another length swing differently.</summary>
        Smooth,
    }

    /// <summary>
    /// MagicaCloth2, as far as it moves bones: BoneCloth, and BoneSpring when the user wants it. This part has the types; reading,
    /// writing, the marks on the bones and the colliders are in the other parts.
    /// </summary>
    public sealed partial class MagicaCloth2Adapter : IMergingAdapter, ISceneCheck
    {
        private const string Data = "serializeData.", Selection = "serializeData2.selectionData.", Init = "serializeData2.initData.", PreBuilt = "serializeData2.preBuildData.enabled";
        private const string Restoration = "angleRestorationConstraint.", Limit = "angleLimitConstraint.", Inertia = "inertiaConstraint.", Collision = "colliderCollisionConstraint.", Spring = "springConstraint.";
        private const int kMeshCloth = 0, kBoneCloth = 1, kBoneSpring = 10;
        // What the component itself cuts off.
        private const float kLeastRadius = 0.001f, kMostRadius = 1f, kMostFriction = 0.5f;

        private static readonly string[] kSpeedLimits = { "movementSpeedLimit", "rotationSpeedLimit", "localMovementSpeedLimit", "localRotationSpeedLimit", "particleSpeedLimit" };

        private static readonly TypeSpec ClothType = new TypeSpec("MagicaCloth2.MagicaCloth")
        {
            Essential = new[] { Data + "rootBones" },
            Expected = new[]
                {
                    "clothType", "connectionMode", "rootRotation", "rotationalInterpolation", "gravity", "gravityDirection.x", "gravityDirection.y", "gravityDirection.z", "gravityFalloff",
                    Restoration + "useAngleRestoration", Restoration + "velocityAttenuation", Restoration + "gravityFalloff",
                    Inertia + "worldInertia", Inertia + "localInertia", Inertia + "depthInertia", Inertia + "movementInertiaSmoothing", Inertia + "centrifualAcceleration",
                    Inertia + "anchor", Inertia + "anchorInertia", Inertia + "teleportMode", Inertia + "movementSpeedLimit.value",
                    "tetherConstraint.distanceCompression", "triangleBendingConstraint.stiffness", Limit + "useAngleLimit", Limit + "stiffness",
                    "motionConstraint.useMaxDistance", "motionConstraint.useBackstop", Collision + "mode", Collision + "colliderList", Collision + "friction", Collision + "collisionBones",
                    "selfCollisionConstraint.selfMode", "selfCollisionConstraint.syncMode", "wind.influence", "wind.movingWind",
                    "animationPoseRatio", "blendWeight", "updateMode", "stablizationTimeAfterReset", "cullingSettings.cameraCullingMode", "cullingSettings.distanceCullingLength.use", "normalAxis",
                }
                .Concat(kSpeedLimits.Select(name => Inertia + name + ".use"))
                .Concat(new[] { "damping", "radius", Restoration + "stiffness", Limit + "limitAngle", "distanceConstraint.stiffness" }.SelectMany(name => new[] { name + ".value", name + ".useCurve", name + ".curve" }))
                .Select(path => Data + path)
                .Concat(new[]
                {
                    Selection + "positions", Selection + "attributes", Selection + "attributes.[].Value", Selection + "maxConnectionDistance", Selection + "userEdit",
                    Init + "initVersion", Init + "localHash", Init + "globalHash", Init + "clothSetupDataList", PreBuilt,
                })
                .ToArray(),
            Optional = new[] { Spring + "useSpring", Spring + "springPower", Spring + "limitDistance", Spring + "normalLimitRatio", Spring + "springNoise", "disableMode" }.Select(path => Data + path).ToArray(),
            NotSettings = new[] { Data + "rootBones", "serializeData2", "gizmoSerializeData" },
        };
        private static readonly TypeSpec SphereType = ColliderSpecOf("MagicaCloth2.MagicaSphereCollider");
        private static readonly TypeSpec CapsuleType = ColliderSpecOf("MagicaCloth2.MagicaCapsuleCollider", "direction", "radiusSeparation", "alignedOnCenter");
        private static readonly TypeSpec PlaneType = ColliderSpecOf("MagicaCloth2.MagicaPlaneCollider");
        private static readonly TypeSpec SettingsType = new TypeSpec("MagicaCloth2.MagicaSettings") { Optional = new[] { "simulationFrequency" } };

        private static TypeSpec ColliderSpecOf(string fullName, params string[] also) => new TypeSpec(fullName)
        {
            Expected = new[] { "center", "size" }.Concat(also).ToArray(),
            Optional = also.Length > 0 ? new[] { "symmetryMode", "symmetryTarget", "reverseDirection" } : new[] { "symmetryMode", "symmetryTarget" },
        };

        public SystemId Id => SystemId.MagicaCloth2;
        public Category Category => Category.Physics;
        public string DisplayName => "MagicaCloth2";
        public IReadOnlyList<TypeSpec> Types { get; } = new[] { ClothType, SphereType, CapsuleType, PlaneType };

        public SystemStatus Check(ITypeFinder types) => TypeCheck.Status(types, Id, Types);

        public void Find(Component component, ScanContext context)
        {
            if (component.GetType().FullName != ClothType.FullName) return;
            var unsupported = TypeCheck.Unsupported(component.GetType(), ClothType);
            if (unsupported != null) context.Report(unsupported);
            // Those that move vertices are listed as well, or it would look as if they had been overlooked.
            else context.Add(component);
        }

        public bool IsCollider(Component component) => component && SpecOf(component) != null;

        private static TypeSpec SpecOf(Component collider)
        {
            string name = collider.GetType().FullName;
            return name == SphereType.FullName ? SphereType : name == CapsuleType.FullName ? CapsuleType : name == PlaneType.FullName ? PlaneType : null;
        }

        public void Retire(SourceItem item, OriginalMode mode, PlanContext context)
        {
            if (mode == OriginalMode.Delete) context.Ops.Remove(ObjectRef.To(item.Component));
            else context.Ops.SetEnabled(ObjectRef.To(item.Component), false);
        }

        // MagicaCloth2 runs without it, at the rate the values are made for.
        public IReadOnlyList<Issue> CheckScenes(IEnumerable<SourceRoot> roots, ITypeFinder types) => Array.Empty<Issue>();

        /// <summary>The settings of the scene, with the rate of simulation that the values are made for. One that is there is left as it is, also when it is turned off.</summary>
        public IReadOnlyList<Component> AddToScenes(IEnumerable<SourceRoot> roots, ITypeFinder types)
        {
            var scene = SceneTarget.SceneFor(roots);
            var settings = TypeCheck.ToCreate(types, SettingsType);
            if (!scene.IsValid() || !scene.isLoaded || settings == null) return Array.Empty<Component>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var open = SceneManager.GetSceneAt(i);
                if (open.isLoaded && open.GetRootGameObjects().Any(o => o.GetComponentsInChildren(settings, true).Length > 0)) return Array.Empty<Component>();
            }
            var added = SceneTarget.AddToScene(scene, "MagicaSettings", settings);
            using (var fields = new SerializedObject(added))
            {
                var rate = fields.FindProperty("simulationFrequency");
                if (rate != null) rate.intValue = Mathf.RoundToInt(MagicaMath.StepRate);
                // It is new, so taking it back takes this too.
                fields.ApplyModifiedPropertiesWithoutUndo();
            }
            return new[] { added };
        }

        private static bool Has(Type type, string path) => TypeCheck.Missing(type, new[] { path }).Count == 0;

        private static Issue On(UnityEngine.Object o, Issue issue)
        {
            if (o) issue.Objects.Add(o);
            return issue;
        }

        private static IEnumerable<BoneSample> Segments(IEnumerable<Chain> chains) => chains.SelectMany(c => c.Bones).Where(b => !b.Anchored);

        /// <summary>The direction of the bone that ends at this joint, seen from its parent bone. A bone with several children turns to the middle of them, so it has one direction for all.</summary>
        private static Vector3 DirectionOf(Chain chain, BoneSample joint)
        {
            var parent = chain.Bones[joint.Parent];
            var children = chain.Bones.Where(b => b.Parent == joint.Parent && !b.Anchored).ToList();
            var middle = children.Aggregate(Vector3.zero, (sum, b) => sum + b.Position) / children.Count;
            var direction = Quaternion.Inverse(parent.Bone.rotation) * (middle - parent.Position);
            return direction.magnitude > 1e-6f ? direction / direction.magnitude : Vector3.up;
        }
    }
}
