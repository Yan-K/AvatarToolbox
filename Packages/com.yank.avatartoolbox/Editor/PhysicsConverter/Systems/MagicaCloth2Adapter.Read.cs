using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    public sealed partial class MagicaCloth2Adapter
    {
        public SourceModel Read(SourceItem item, ReadContext context)
        {
            var component = item.Component;
            var set = new ChainSet { System = Id, Host = component.gameObject, Enabled = ((Behaviour)component).enabled, Fork = ForkMode.Average, NativeRate = MagicaMath.StepRate, Step = SourceStep.Unknown };
            using (var fields = context.Open(component, set.Used))
            {
                int type = fields.Int(Data + "clothType", Feature.None);
                if (type == kMeshCloth)
                {
                    context.Report(new Issue(IssueLevel.Error, "ypcMeshCloth", "Mesh Cloth moves vertices, not bones"));
                    return null;
                }
                bool spring = type == kBoneSpring;
                if (!ReadChains(fields, component.transform, set, context, out var marks))
                {
                    context.Report(new Issue(IssueLevel.Error, "ypcNothingMoves", "No bone would move in {0}", Id));
                    return null;
                }

                ReadForces(fields, component.transform, set, spring, context);
                ReadLimits(fields, set);
                ReadCollision(fields, set, marks, spring, context);
                ReadExtras(fields, set, spring, context);
                ReadWind(fields, context);
                ReadRunning(fields, set, context);
            }
            return set;
        }

        /// <summary>A field of type CurveSerializeData. The curve is stored also while it is turned off.</summary>
        private static CurveParam Curved(Fields fields, string name, Feature feature, float? none = null, float factor = float.NaN)
        {
            string path = Data + name;
            bool curved = fields.Bool(path + ".useCurve", Feature.None);
            if (!curved) fields.Inactive(path + ".curve");
            return fields.Param(path + ".value", curved ? path + ".curve" : null, CurveAxis.ComponentDepth, feature, none, factor);
        }

        /// <summary>What counts at a bone.</summary>
        private static float At(CurveParam param, BoneSample bone, float most = 1f) => Mathf.Clamp(param.At(bone.Axis.ComponentDepth), 0f, most);

        private static void Inactive(Fields fields, params string[] names) => fields.Inactive(Array.ConvertAll(names, name => Data + name));

        #region The chains

        private static bool ReadChains(Fields fields, Transform own, ChainSet set, ReadContext context, out Marks marks)
        {
            var roots = fields.References<Transform>(Data + "rootBones", Feature.None).Where(t => t).Distinct().ToList();
            set.RootField = roots.FirstOrDefault();
            marks = Marks.Read(fields, own);

            var walk = new FixedWalk { Marks = marks, Roots = roots, Set = set, Context = context };
            foreach (var root in roots)
                if (marks.Of(root, true) != Mark.Invalid) walk.Go(root, true, false);
            foreach (var root in walk.Starts)
                set.Chains.Add(ChainWalk.Build(root, new WalkRules { Fork = ForkMode.Average, Exclusions = set.Exclusions, Skip = walk.Fixed.Contains }, set.ImpliedExclusions));
            ChainWalk.FillAxes(set);
            return Segments(set.Chains).Any();
        }

        /// <summary>Goes through everything under the roots and finds where chains start: at every fixed bone that has a moving one under it.</summary>
        private sealed class FixedWalk
        {
            public Marks Marks;
            public List<Transform> Roots;
            public ChainSet Set;
            public ReadContext Context;
            public readonly List<Transform> Starts = new List<Transform>();
            /// <summary>Those that don't belong to the chain above them, the other roots included.</summary>
            public readonly HashSet<Transform> Fixed = new HashSet<Transform>();

            public void Go(Transform bone, bool isFixed, bool inChain)
            {
                var next = new List<(Transform bone, bool isFixed)>();
                foreach (Transform child in bone)
                {
                    if (Roots.Contains(child)) Fixed.Add(child);
                    else if (ChainWalk.HelperOf(child) != HelperKind.Collider)
                    {
                        var mark = Marks.Of(child, false);
                        if (mark == Mark.Invalid) Set.Exclusions.Add(child);
                        else next.Add((child, mark == Mark.Fixed));
                    }
                }
                if (isFixed && next.Exists(n => !n.isFixed)) Starts.Add(bone);
                foreach (var (child, stays) in next)
                {
                    if (stays)
                    {
                        Fixed.Add(child);
                        // It stays where the animation puts it, not where the bone above it goes.
                        if (inChain || !isFixed) Context.Report(On(child, new Issue(IssueLevel.Approximate, "ypcFixedBone", "{0} is fixed in the middle of the chain", child)));
                    }
                    Go(child, stays, inChain || !isFixed);
                }
            }
        }

        #endregion

        #region Forces

        private static void ReadForces(Fields fields, Transform own, ChainSet set, bool spring, ReadContext context)
        {
            var damping = Curved(fields, "damping", Feature.Keep);
            CurveParam stiffness = null;
            float attenuation = 0f;
            if (fields.Bool(Data + Restoration + "useAngleRestoration", Feature.None))
            {
                stiffness = Curved(fields, Restoration + "stiffness", Feature.Return);
                attenuation = Mathf.Clamp01(fields.Float(Data + Restoration + "velocityAttenuation", Feature.Keep));
                fields.Float(Data + Restoration + "gravityFalloff", Feature.Other, 0f);
                set.Params[ParamId.Return] = stiffness;
            }
            else Inactive(fields, Restoration + "stiffness", Restoration + "velocityAttenuation", Restoration + "gravityFalloff");
            set.Params[ParamId.Keep] = damping;

            var holds = new Dictionary<BoneSample, float>();
            foreach (var bone in Segments(set.Chains))
            {
                var response = MagicaMath.Read(stiffness != null ? At(stiffness, bone) : 0f, At(damping, bone), attenuation, out float lag);
                bone.Return = response.Return;
                bone.Keep = response.Keep;
                // It stays behind less than others that swing like this, as if it went along a little with what the root is fixed to.
                holds.Add(bone, response.Return >= 1e-4f ? MagicaMath.HoldFor(response, lag) : 0f);
            }
            ReadInertia(fields, own, set, holds, context);
            ReadGravity(fields, set, spring, stiffness, damping, attenuation);
        }

        private static void ReadGravity(Fields fields, ChainSet set, bool spring, CurveParam stiffness, CurveParam damping, float attenuation)
        {
            float gravity = 0f;
            var direction = Vector3.zero;
            if (spring) Inactive(fields, "gravity");
            else gravity = Mathf.Max(fields.Float(Data + "gravity", Feature.Gravity, 0f), 0f);
            if (gravity > 0f) direction = fields.Vector(Data + "gravityDirection", Feature.GravityDirection, Vector3.down).normalized;
            if (direction == Vector3.zero)
            {
                Inactive(fields, "gravityDirection", "gravityFalloff");
                return;
            }
            // It takes off half of the falloff where the root is level, and all of it in the first pose.
            float falloff = Mathf.Clamp01(fields.Float(Data + "gravityFalloff", Feature.GravityFalloff, 0f)), acceleration = gravity * (1f - falloff * 0.5f);
            foreach (var bone in Segments(set.Chains))
                bone.Gravity.Add(new GravityPull
                {
                    Direction = direction,
                    SagDegrees = new Response(bone.Return, bone.Keep).SagDegrees(acceleration / 3600f, bone.Length),
                    Acceleration = acceleration,
                    Falloff = falloff / (2f - falloff),
                    Basis = FalloffBasis.RootRotation,
                });
            if (stiffness == null) return;

            // Bones carry some of the weight of those after them, so the sag of each one shows only when the whole chain hangs.
            var sags = new Dictionary<BoneSample, (float sum, int count)>();
            foreach (var run in ChainFit.Runs(set))
            {
                var turn = ChainFit.LevelTurn(run);
                var rest = Array.ConvertAll(run.Rest, r => turn * r);
                var chain = new MagicaChain(run.Length, Array.ConvertAll(run.Bones, b => At(stiffness, b)), Array.ConvertAll(run.Bones, b => At(damping, b)), attenuation);
                var hang = chain.Hang(rest, run.Down, acceleration);
                for (int i = 0; i < hang.Length; i++)
                {
                    sags.TryGetValue(run.Bones[i], out var before);
                    sags[run.Bones[i]] = (before.sum + Shapes.Angle(rest[i], hang[i]), before.count + 1);
                }
            }
            foreach (var sag in sags)
            {
                if (sag.Key.Return < 1e-4f) continue;
                var pull = sag.Key.Gravity[0];
                pull.SagDegrees = Mathf.Min(sag.Value.sum / sag.Value.count, 90f);
                sag.Key.Gravity[0] = pull;
            }
        }

        private static void ReadInertia(Fields fields, Transform own, ChainSet set, Dictionary<BoneSample, float> holds, ReadContext context)
        {
            string path = Data + Inertia;
            float world = Mathf.Clamp01(fields.Float(path + "worldInertia", Feature.Inertia, 1f)), local = Mathf.Clamp01(fields.Float(path + "localInertia", Feature.Inertia, 1f));
            float depth = 0f;
            if (local > 0f) depth = Mathf.Clamp01(fields.Float(path + "depthInertia", Feature.Inertia, 0f));
            else fields.Inactive(path + "depthInertia");

            foreach (var anchor in set.Chains.Select(c => ChainFit.AnchorOf(c.Root)).Distinct().ToList())
            {
                bool IsHere(Chain chain) => ChainFit.AnchorOf(chain.Root) == anchor;
                Follow(set, new InertiaFollow { Reference = anchor, Rotation = false }, (chain, bone) => IsHere(chain) ? holds[bone] : 0f);
                Follow(set, new InertiaFollow { Reference = anchor }, (chain, bone) => IsHere(chain) ? 1f - local * (1f - depth * (1f - bone.Axis.ComponentDepth * bone.Axis.ComponentDepth)) : 0f);
            }
            if (world < 1f) Follow(set, new InertiaFollow { Reference = MoverOf(own, context) }, (chain, bone) => 1f - world);

            fields.Float(path + "movementInertiaSmoothing", Feature.SpeedLimits, 0f);
            foreach (string limit in kSpeedLimits)
            {
                fields.Bool(path + limit + ".use", Feature.SpeedLimits, false);
                fields.Ignore(path + limit + ".value");
            }
            fields.Float(path + "centrifualAcceleration", Feature.Other, 0f);
            if (fields.Reference<Transform>(path + "anchor", Feature.InertiaReference)) fields.Float(path + "anchorInertia", Feature.InertiaReference, 0f);
            else fields.Inactive(path + "anchorInertia");
            fields.Int(path + "teleportMode", Feature.Teleport, 0);
            fields.Ignore(path + "teleportDistance", path + "teleportRotation");
        }

        /// <summary>
        /// The avatar for an object that does not move by itself and is where the avatar is: that is what the component goes by there,
        /// and other systems can follow the avatar but not such an object. Animations are not known yet while reading.
        /// </summary>
        private static Transform MoverOf(Transform own, ReadContext context)
        {
            var avatar = context.Root.Root.transform;
            if (!own.IsChildOf(avatar) || !IsAtOrigin(own, context.Root)) return own;
            var body = context.Shared((SystemId.MagicaCloth2, "body", avatar), () => References.BodyOf(context.Root));
            for (var t = own; t != avatar; t = t.parent)
                if (body.Contains(t)) return own;
            return avatar;
        }

        /// <summary>Adds an inertia to the model, unless no bone follows it.</summary>
        private static void Follow(ChainSet set, InertiaFollow inertia, Func<Chain, BoneSample, float> share)
        {
            var shares = (from chain in set.Chains from bone in chain.Bones where !bone.Anchored select (bone, share: share(chain, bone))).ToList();
            if (shares.TrueForAll(s => s.share < 1e-4f)) return;
            set.Inertias.Add(inertia);
            foreach (var (bone, value) in shares) bone.Follow = bone.Follow.Append(value).ToArray();
        }

        #endregion

        #region Limits and collisions

        private static void ReadLimits(Fields fields, ChainSet set)
        {
            if (!fields.Bool(Data + Limit + "useAngleLimit", Feature.None))
            {
                Inactive(fields, Limit + "limitAngle", Limit + "stiffness");
                return;
            }
            var angle = Curved(fields, Limit + "limitAngle", Feature.LimitCone, null, 1f);
            float hardness = Mathf.Clamp01(fields.Float(Data + Limit + "stiffness", Feature.SoftLimit, 1f));
            set.Params[ParamId.LimitMain] = angle;
            foreach (var chain in set.Chains)
                foreach (var bone in chain.Bones)
                {
                    float most = bone.Anchored ? 180f : At(angle, bone, 180f);
                    if (most < 180f) bone.Limit = new AngleLimit { Shape = LimitShape.Cone, MaxDegrees = most, Hardness = hardness, Frame = Shapes.Turn(Vector3.up, DirectionOf(chain, bone)) };
                }
            if (Segments(set.Chains).Any(b => b.Limit != null)) set.Used.Add(Feature.LimitCone, Data + Limit + "useAngleLimit");
        }

        private static void ReadCollision(Fields fields, ChainSet set, Marks marks, bool spring, ReadContext context)
        {
            int mode = 1;
            if (spring) Inactive(fields, Collision + "mode", Collision + "friction");
            else
            {
                mode = fields.Int(Data + Collision + "mode", Feature.None);
                Inactive(fields, Collision + "collisionBones");
            }
            Inactive(fields, Collision + "limitDistance");
            set.BonesAsSpheres = mode == 1;
            if (mode == 0)
            {
                Inactive(fields, "radius", Collision + "colliderList", Collision + "friction");
                return;
            }

            var radius = Curved(fields, "radius", Feature.Radius, 0f, 1f);
            var only = spring ? fields.References<Transform>(Data + Collision + "collisionBones", Feature.None) : null;
            set.Params[ParamId.Radius] = radius;
            foreach (var bone in set.Chains.SelectMany(c => c.Bones))
                bone.Radius = only != null && !only.Contains(bone.Bone) || !marks.Collides(bone.Bone) ? 0f : At(radius, bone, kMostRadius);

            foreach (var collider in fields.References<Component>(Data + Collision + "colliderList", Feature.Colliders).Where(c => c).Distinct()) set.Colliders.AddRange(context.Colliders(collider));
            if (spring) set.Friction = set.Colliders.Count > 0 ? kMostFriction : 0f;
            else if (set.Colliders.Count > 0) set.Friction = Mathf.Clamp(fields.Float(Data + Collision + "friction", Feature.Friction, 0f), 0f, kMostFriction);
            else Inactive(fields, Collision + "friction");
        }

        #endregion

        #region Everything else

        /// <summary>What only MagicaCloth2 has.</summary>
        private static void ReadExtras(Fields fields, ChainSet set, bool spring, ReadContext context)
        {
            if (spring)
            {
                // BoneSpring has fixed values for all of these.
                Inactive(fields, "connectionMode", "triangleBendingConstraint", "distanceConstraint", "tetherConstraint", "motionConstraint", "selfCollisionConstraint");
                bool moves = false;
                if (fields.Has(Data + Spring + "useSpring")) moves = fields.Bool(Data + Spring + "useSpring", Feature.None) && fields.Float(Data + Spring + "springPower", Feature.None) > 0f;
                if (moves)
                {
                    set.Used.Add(Feature.RootMotion, Data + Spring + "springPower");
                    context.Report(new Issue(IssueLevel.Lost, "ypcRootSpring", "The root could also move. Only the turning is converted") { Feature = Feature.RootMotion });
                }
            }
            else
            {
                fields.Int(Data + "connectionMode", Feature.CrossLinks, 0);
                Curved(fields, "distanceConstraint.stiffness", Feature.Stretch, 1f);
                fields.Bool(Data + "motionConstraint.useMaxDistance", Feature.MaxDistance, false);
                fields.Bool(Data + "motionConstraint.useBackstop", Feature.Backstop, false);
                fields.Int(Data + "selfCollisionConstraint.selfMode", Feature.SelfCollision, 0);
                fields.Int(Data + "selfCollisionConstraint.syncMode", Feature.SelfCollision, 0);
                // Either of no use without the above, or too small to notice.
                Inactive(fields, "triangleBendingConstraint", "tetherConstraint", "motionConstraint", "selfCollisionConstraint");
            }
            Inactive(fields, "springConstraint", "sourceRenderers", "meshWriteMode", "paintMode", "paintMaps", "paintMapUvChannel", "reductionSetting", "customSkinningSetting", "normalAlignmentSetting");

            string[] turns = { Data + "rootRotation", Data + "rotationalInterpolation" };
            var partial = turns.Where(path => fields.Float(path, Feature.Other, 1f) < 1f).ToList();
            if (partial.Count == 0) return;
            var issue = new Issue(IssueLevel.Approximate, "ypcPartialTurn", "The bones turned only part of the way before. They will turn fully") { Feature = Feature.Other };
            issue.Fields.AddRange(partial);
            context.Report(issue);
        }

        private static void ReadWind(Fields fields, ReadContext context)
        {
            const string moving = Data + "wind.movingWind";
            bool own = fields.Float(moving, Feature.None) > 0.01f;
            if (own || context.Components("MagicaCloth2.MagicaWindZone").Count > 0)
            {
                fields.Float(Data + "wind.influence", Feature.Wind, 0f);
                if (own) fields.Float(moving, Feature.Wind, 0f);
            }
            Inactive(fields, "wind");
        }

        /// <summary>When it runs, and what the component keeps for itself.</summary>
        private static void ReadRunning(Fields fields, ChainSet set, ReadContext context)
        {
            float pose = fields.Float(Data + "animationPoseRatio", Feature.AnimatedRest, 0f);
            set.FollowsAnimation = pose > 0f;
            if (pose > 0f && pose < 1f)
                context.Report(new Issue(IssueLevel.Approximate, "ypcPartialPose", "The bones followed the animation only part of the way before. They will follow it fully") { Feature = Feature.AnimatedRest });
            fields.Float(Data + "blendWeight", Feature.BlendWeight, 1f);

            // In step with the Animator or not: neither is worth a word.
            UseUnless(fields, set, "updateMode", Feature.UpdateMode, 0, 10);
            UseUnless(fields, set, "cullingSettings.cameraCullingMode", Feature.Culling, 0, 30);
            fields.Bool(Data + "cullingSettings.distanceCullingLength.use", Feature.DistanceDisable, false);
            set.ResetOnDisable = !fields.Has(Data + "disableMode") || fields.Int(Data + "disableMode", Feature.None) == 0;
            fields.Ignore(Data + "cullingSettings", Data + "stablizationTimeAfterReset", Data + "normalAxis");

            if (fields.Bool(PreBuilt, Feature.None)) context.Report(PreBuild());
            fields.Ignore("serializeData2.initData", "serializeData2.preBuildData", "serializeData2.selectionData", "gizmoSerializeData");
            // Copies of fields for animating them, which are filled in Play Mode.
            fields.Ignore("animationPoseRatioProperty", "gravityProperty", "dampingProperty", "worldInertiaProperty", "localInertiaProperty", "windInfluenceProperty", "blendWeightProperty");
        }

        private static void UseUnless(Fields fields, ChainSet set, string name, Feature feature, params int[] usual)
        {
            if (!usual.Contains(fields.Int(Data + name, Feature.None))) set.Used.Add(feature, Data + name);
        }

        private static Issue PreBuild() => new Issue(IssueLevel.Warning, "ypcPreBuild", "Uses pre-built data. Build it again after converting");

        #endregion
    }
}
