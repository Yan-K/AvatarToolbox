using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    public sealed partial class MagicaCloth2Adapter
    {
        /// <summary>The fields of a new component that is being planned.</summary>
        private sealed class Sheet
        {
            private readonly OpWriter _ops;
            private readonly ObjectRef _component;

            public Sheet(OpWriter ops, ObjectRef component)
            {
                _ops = ops;
                _component = component;
            }

            public void Set(string name, FieldValue value, bool optional = false) => _ops.Set(_component, Data + name, value, optional);
            public void Set(string name, float value) => Set(name, FieldValue.Of(value));
            public void Set(string name, bool value) => Set(name, FieldValue.Of(value));
            public void SetEnum(string name, int value, bool optional = false) => Set(name, FieldValue.OfEnum(value), optional);
            public void SetList(string name, IEnumerable<ObjectRef> objects) => _ops.SetArray(_component, Data + name, objects.Select(FieldValue.Of).ToList());

            /// <summary>A field of type CurveSerializeData. Some of them have a curve by default, so it is written even when there is none.</summary>
            public void Set(string name, CurveParam param)
            {
                Set(name + ".value", param.Value);
                Set(name + ".useCurve", param.Curve != null);
                Set(name + ".curve", FieldValue.Of(param.Curve ?? new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, 1f))));
            }

            public void SetCurved(string name, float value) => Set(name, new CurveParam { Value = value });
        }

        private static CurveParam FieldOf(IEnumerable<(BoneSample bone, float t)> bones, Func<BoneSample, float> value, params (float t, float value)[] also) =>
            Curves.Fit(also.Concat(bones.Select(b => (b.t, value(b.bone)))).ToList(), CurveAxis.ComponentDepth);

        /// <summary>False when there is no place for it. The reason has been reported.</summary>
        private bool AddCloth(ChainSet set, Group group, bool springs, PlanContext context)
        {
            var place = PlaceOf(set.Host.transform, TiesOf(set, group, springs), context);
            if (!place)
            {
                context.Report(On(set.Host, new Issue(IssueLevel.Error, "ypcUnevenScale", "No place with an even scale for the component above {0}", set.Host)));
                return false;
            }

            var ops = context.Ops;
            var ends = new Dictionary<BoneSample, ObjectRef>();
            foreach (var chain in group.Chains)
                foreach (var end in chain.Bones)
                    if (!end.Bone) ends.Add(end, ops.AddObject(ObjectRef.To(chain.Bones[end.Parent].Bone), ChainWalk.EndName, end.LocalOffset, Quaternion.identity, Vector3.one, HelperKind.EndBone));

            var component = ops.AddComponent(ObjectRef.To(place.gameObject), context.TypeOf(ClothType.FullName));
            context.Chains(component, group.Chains.ToArray());
            foreach (var chain in group.Chains) _places.Add(chain, place);

            var sheet = new Sheet(ops, component);
            sheet.SetEnum("clothType", springs ? kBoneSpring : kBoneCloth);
            sheet.SetList("rootBones", group.Trees.Select(t => ObjectRef.To(t.Chain.Root)));
            sheet.SetEnum("connectionMode", 0);
            sheet.Set("rootRotation", group.Trees[0].Turns ? 1f : 0f);
            sheet.Set("rotationalInterpolation", 1f);
            WriteForces(sheet, group, springs, context);
            WriteInertia(sheet, set, group, place, context);
            WriteLimits(sheet, group);
            WriteCollision(sheet, set, group, springs, ends, context);
            if (springs) WriteSpring(sheet, group);
            WriteRest(sheet, set);

            var above = ObjectsAbove(set.Host, place);
            ops.SetEnabled(component, set.Enabled && above.TrueForAll(o => o.activeSelf));
            if (place == set.Host.transform) return true;
            if (context.Animations.TurnsOnOrOff(above))
                context.Report(On(place.gameObject, new Issue(IssueLevel.Note, "ypcMovedTo", "Added to {0}. Turning {1} off no longer stops it", place.gameObject, set.Host)));
            foreach (var o in above)
                context.Breaks(new BrokenBinding { Object = o, Type = typeof(GameObject), Property = "m_IsActive", Reason = BindingReason.HostNoLongerMatters, MovedTo = component.AsGameObject });
            return true;
        }

        #region Where it goes

        // Measured: an object that leans less, or is closer to the origin of the avatar, makes no difference that can be seen.
        private const float kMostLean = 10f, kMostAside = 0.01f;

        /// <summary>
        /// What ties a component to certain objects. Without these it swings the same on any: the bones are put back before the
        /// component looks at its object, so it never takes its own swing for movement, not even on a bone that it moves itself.
        /// </summary>
        private readonly struct Ties
        {
            /// <summary>It takes out the movement of the avatar in the world, and for that it goes by its object.</summary>
            public readonly bool World;
            /// <summary>Where gravity pulls to when it has a falloff, otherwise zero. The falloff takes this for a direction of the object, which is right only for one that is upright.</summary>
            public readonly Vector3 Falloff;

            public Ties(bool world, Vector3 falloff)
            {
                World = world;
                Falloff = falloff;
            }

            /// <summary>How far apart the two objects are in what the falloff goes by, in degrees; without a second one, how far the first is from upright.</summary>
            public float Lean(Transform on, Transform other = null) => Vector3.Angle(on.rotation * Falloff, other ? other.rotation * Falloff : Falloff);
        }

        private static Ties TiesOf(ChainSet set, Group group, bool springs)
        {
            bool world = Enumerable.Range(0, set.Inertias.Count).Any(i => !set.Inertias[i].Reference && SharesOf(set, group, i).most > 0f);
            return new Ties(world, !springs && group.Gravity > 0f && group.Falloff > 0f ? group.Down : Vector3.zero);
        }

        /// <summary>
        /// The object for a component, null when there is none: <paramref name="wanted"/> where it swings the same there, or what the
        /// user has chosen for all.
        /// </summary>
        private static Transform PlaceOf(Transform wanted, Ties ties, PlanContext context)
        {
            var avatar = context.Root.Root.transform;
            var reason = WhyNot(wanted, ties, context);
            var place = reason == null ? wanted : PlaceAbove(wanted, ties, context);
            // Then everything above it is in a chain or not part of the source. It still works there, only not quite the same.
            bool differs = !place && CanHold(wanted, context) && ties.Lean(wanted) >= kMostLean;
            if (!place && CanHold(wanted, context)) place = wanted;

            if (context.Options.MagicaLocation == MagicaLocation.AvatarRoot && CanHold(avatar, context))
            {
                differs = place && ties.Lean(avatar, place) >= kMostLean;
                place = avatar;
            }
            else if (place && place != wanted)
                context.Report(On(place.gameObject, new Issue(IssueLevel.Note, reason.Value.key, reason.Value.text, place.gameObject, wanted.gameObject)));
            if (differs)
                context.Report(On(place.gameObject, new Issue(IssueLevel.Approximate, "ypcPlaceSwing", "Swings differently on {0}, because of gravity falloff", place.gameObject) { Feature = Feature.GravityFalloff }));
            return place;
        }

        /// <summary>
        /// What would go wrong with the component on this object, as a text about the object it goes on instead and this one. Null
        /// when it swings the same here.
        /// </summary>
        private static (string key, string text)? WhyNot(Transform t, Ties ties, PlanContext context)
        {
            if (!context.CanWrite(t)) return ("ypcPlaceLocked", "Added to {0}, because {1} cannot be edited");
            if (!CanHold(t, context)) return ("ypcPlaceScale", "Added to {0}, because MagicaCloth2 does not support the scale of {1}");
            if (ties.Lean(t) >= kMostLean) return ("ypcPlaceTilted", "Added to {0}, because {1} is tilted, which changes gravity falloff");
            if (!ties.World) return null;
            if (!context.IsStill(t)) return ("ypcPlaceMoves", "Added to {0}, because {1} can move by itself, which changes movement damping");
            // Turning the avatar would move it around.
            if (!IsAtOrigin(t, context.Root)) return ("ypcPlaceAside", "Added to {0}, because {1} is not at the same position, which changes movement damping");
            return null;
        }

        /// <summary>The avatar itself for what takes out its movement, otherwise the nearest object that is in no chain.</summary>
        private static Transform PlaceAbove(Transform wanted, Ties ties, PlanContext context)
        {
            bool IsFit(Transform t) => CanHold(t, context) && !context.IsSimulated(t);
            var avatar = context.Root.Root.transform;
            if (ties.World && IsFit(avatar)) return avatar;
            for (var t = wanted; t; t = t.parent)
                if (IsFit(t)) return t;
            return null;
        }

        /// <summary>Whether it can be added and works there at all: scales that are uneven or negative make it fail.</summary>
        private static bool CanHold(Transform t, PlanContext context)
        {
            var scale = t.lossyScale;
            return context.CanWrite(t) && Shapes.IsUniform(scale) && scale.x > 0f && scale.y > 0f && scale.z > 0f;
        }

        private static bool IsAtOrigin(Transform t, SourceRoot root) => Vector3.Distance(t.position, root.Root.transform.position) <= kMostAside;

        /// <summary>The objects that turn the original off but not the new one: from its own object up to where both meet. Those further up turn off both.</summary>
        private static List<GameObject> ObjectsAbove(GameObject host, Transform place)
        {
            var above = new List<GameObject>();
            for (var t = host.transform; t && !place.IsChildOf(t); t = t.parent) above.Add(t.gameObject);
            return above;
        }

        #endregion

        #region Fields

        private static void WriteForces(Sheet sheet, Group group, bool springs, PlanContext context)
        {
            sheet.Set("damping", FieldOf(group.Bones, b => group.Damping[b], (0f, group.Setting.Damping)));
            sheet.Set(Restoration + "useAngleRestoration", group.Restores);
            // With the value at the root the curve starts at 1.
            sheet.Set(Restoration + "stiffness", group.Restores ? FieldOf(group.Bones, b => group.Stiffness[b], (0f, group.Setting.Stiffness)) : new CurveParam { Value = 0f });
            sheet.Set(Restoration + "velocityAttenuation", group.Setting.Attenuation);
            sheet.Set(Restoration + "gravityFalloff", 0f);

            float gravity = springs ? 0f : group.Gravity, used = Mathf.Min(gravity, MagicaMath.MostGravity);
            ReportRange("gravity", gravity, used, context);
            sheet.Set("gravity", used);
            sheet.Set("gravityDirection", FieldValue.Of(gravity > 0f ? group.Down : Vector3.down));
            sheet.Set("gravityFalloff", gravity > 0f ? Mathf.Clamp01(group.Falloff) : 0f);
        }

        /// <summary>Nothing for differences nobody would notice.</summary>
        private static void ReportRange(string field, float needed, float used, PlanContext context, Feature feature = Feature.None)
        {
            if (Mathf.Abs(needed - used) > 0.005f)
                context.Report(new Issue(IssueLevel.Approximate, "ypcForceRange", "{0} would need {1}. Uses {2}", ObjectNames.NicifyVariableName(field), needed, used) { Feature = feature });
        }

        /// <summary>How far the bones go along with an inertia of the model: the average by length, the least and the most.</summary>
        private static (float share, float least, float most) SharesOf(ChainSet set, Group group, int inertia)
        {
            float sum = 0f, length = 0f, least = 1f, most = 0f;
            foreach (var tree in group.Trees)
            {
                bool holds = inertia == ChainFit.HoldOf(set, tree.From);
                foreach (var bone in tree.Chain.Bones)
                {
                    if (bone.Anchored) continue;
                    float share = set.Inertias[inertia].Position && inertia < bone.Follow.Length ? bone.Follow[inertia] : 0f;
                    // That one is in the stiffness already, but for m_Inert, which only looks like it when the component is there.
                    if (holds) share = set.System == SystemId.DynamicBone ? share / Mathf.Max(1f - bone.Keep, 1e-4f) : 0f;
                    share = Mathf.Clamp01(share);
                    sum += share * bone.Length;
                    length += bone.Length;
                    least = Mathf.Min(least, share);
                    most = Mathf.Max(most, share);
                }
            }
            return (length > 0f ? sum / length : most, Mathf.Min(least, most), most);
        }

        private void WriteInertia(Sheet sheet, ChainSet set, Group group, Transform place, PlanContext context)
        {
            float world = 1f, local = 1f;
            bool anyLocal = false, anyWorld = false;
            var root = group.Trees[0].From.Root;
            for (int i = 0; i < set.Inertias.Count; i++)
            {
                var (share, least, most) = SharesOf(set, group, i);
                if (most <= 0f) continue;
                if (most - least > kNoticed) context.Report(OneValue(Feature.Inertia));

                var inertia = set.Inertias[i];
                if (inertia.Rotation && inertia.Reference == ChainFit.AnchorOf(root))
                {
                    local *= 1f - share;
                    anyLocal = true;
                    continue;
                }
                world *= 1f - share;
                anyWorld = true;
                if (!inertia.Rotation && !group.Carried) context.Report(new Issue(IssueLevel.Approximate, "ypcTurnsToo", "{0} also follows turning, not only movement", Id) { Feature = Feature.Inertia });
                // The root of a chain goes wherever the object above it goes, and what does not move by itself wherever the avatar goes.
                bool same = inertia.Reference && (inertia.Reference == place || inertia.Reference == root && ChainFit.AnchorOf(root) == place)
                    || context.IsStill(place) && (!inertia.Reference || context.IsStill(inertia.Reference));
                if (!same)
                    context.Report(new Issue(IssueLevel.Approximate, "ypcInertiaWorld", "Movement damping follows {0} instead of {1}", place, inertia.Reference ? inertia.Reference : (object)"ypcWorld") { Feature = Feature.InertiaReference });
            }

            if (!float.IsNaN(group.Inertia))
            {
                // It was found together with the rest, from all of them, and the component takes out the movement and the turning
                // alike. One that goes with the whole avatar stays on its field, where animation does not count.
                float left = Mathf.Clamp01(1f - group.Inertia);
                (world, local) = anyWorld && !anyLocal ? (left, 1f) : (1f, left);
            }

            sheet.Set(Inertia + "worldInertia", world);
            sheet.Set(Inertia + "localInertia", local);
            sheet.Set(Inertia + "depthInertia", 0f);
            sheet.Set(Inertia + "movementInertiaSmoothing", 0f);
            foreach (string limit in kSpeedLimits) sheet.Set(Inertia + limit + ".use", false);
            if (group.Carried)
            {
                // No speed of the object is left to the chain: all of its movement is given to it, whatever the inertia.
                sheet.Set(Inertia + "movementSpeedLimit.use", true);
                sheet.Set(Inertia + "movementSpeedLimit.value", 0f);
            }
            sheet.Set(Inertia + "centrifualAcceleration", 0f);
            sheet.Set(Inertia + "anchor", FieldValue.Of(ObjectRef.Null));
            sheet.Set(Inertia + "anchorInertia", 0f);
            sheet.SetEnum(Inertia + "teleportMode", 0);
        }

        /// <summary>The widest angle of a limit, which is all that a round one can keep.</summary>
        private static float WidestOf(AngleLimit limit) =>
            limit == null ? kNoLimit : Mathf.Clamp(limit.Shape == LimitShape.Polar ? Mathf.Max(limit.MaxDegrees, limit.MaxYawDegrees) : limit.MaxDegrees, 0f, kNoLimit);

        private static void WriteLimits(Sheet sheet, Group group)
        {
            var limits = group.Bones.Select(b => b.bone.Limit).Where(l => WidestOf(l) < kNoLimit).ToList();
            sheet.Set(Limit + "useAngleLimit", limits.Count > 0);
            // The fit may have found a smaller one to hold back what the source's limit does not let through at all.
            sheet.Set(Limit + "limitAngle", limits.Count > 0 ? FieldOf(group.Bones, b => WidestOf(b.Limit) < kNoLimit ? WidestOf(b.Limit) * group.LimitScale : kNoLimit) : new CurveParam { Value = 60f });
            sheet.Set(Limit + "stiffness", limits.Count > 0 ? Mathf.Clamp01(limits.Average(l => l.Hardness)) : 1f);
        }

        private void WriteCollision(Sheet sheet, ChainSet set, Group group, bool springs, Dictionary<BoneSample, ObjectRef> ends, PlanContext context)
        {
            var made = new List<ObjectRef>();
            if (context.Options.ConvertColliders)
                foreach (var collider in set.Colliders) made.AddRange(context.Colliders(collider));

            bool collides = made.Count > 0 && group.Bones.Any(b => b.bone.Radius > 0f);
            // Then there is nothing to mark on single bones either.
            if (!collides) group.Trees.ForEach(tree => tree.Chain.Bones.ForEach(b => b.Radius = 0f));
            // Edge, also for sources that only test the joints: a collider thinner than a bone is long then cannot pass between them,
            // and passing through the body is worse than being held off it.
            sheet.SetEnum(Collision + "mode", collides ? 2 : 0);
            if (collides)
            {
                // In the world, whatever the scale. A capsule can start at the root, so that counts as well.
                var roots = group.Trees.Select(t => (0f, RadiusOf(t.Chain.Bones[0].Radius > 0f ? t.Chain.Bones[0] : t.First.First()))).ToArray();
                sheet.Set("radius", FieldOf(group.Bones, RadiusOf, roots));
            }
            else sheet.SetCurved("radius", 0.02f);
            float friction = Mathf.Clamp(set.Friction, 0f, kMostFriction);
            ReportRange("friction", set.Friction, friction, context, Feature.Friction);
            sheet.Set(Collision + "friction", friction);
            sheet.SetList(Collision + "colliderList", made);

            var colliding = new List<ObjectRef>();
            if (springs && collides)
                foreach (var bone in group.Trees.SelectMany(t => t.Chain.Bones).Where(b => b.Radius > 0f)) colliding.Add(bone.Bone ? ObjectRef.To(bone.Bone) : ends[bone].AsTransform);
            sheet.SetList(Collision + "collisionBones", colliding);

            float RadiusOf(BoneSample bone) => Mathf.Clamp(bone.Radius, kLeastRadius, kMostRadius);
        }

        /// <summary>The root springs back as fast as the first segment turns back.</summary>
        private static void WriteSpring(Sheet sheet, Group group)
        {
            var first = group.Trees.SelectMany(t => t.First).ToList();
            var response = new Response(first.Average(b => b.Return), first.Average(b => b.Keep)).AtRate(60f, MagicaMath.StepRate);
            sheet.Set(Spring + "useSpring", true);
            sheet.Set(Spring + "springPower", Mathf.Clamp(response.Return, 0.001f, 0.2f));
            sheet.Set(Spring + "limitDistance", Mathf.Min(0.5f, first.Average(b => b.Length)));
            sheet.Set(Spring + "normalLimitRatio", 1f);
            sheet.Set(Spring + "springNoise", 0f);
            sheet.SetCurved(Collision + "limitDistance", 0.05f);
        }

        /// <summary>What the source has nothing like, so that it does not change the movement.</summary>
        private static void WriteRest(Sheet sheet, ChainSet set)
        {
            sheet.Set("tetherConstraint.distanceCompression", 1f);
            sheet.SetCurved("distanceConstraint.stiffness", 1f);
            sheet.Set("triangleBendingConstraint.stiffness", 1f);
            sheet.Set("motionConstraint.useMaxDistance", false);
            sheet.Set("motionConstraint.useBackstop", false);
            sheet.SetEnum("selfCollisionConstraint.selfMode", 0);
            sheet.SetEnum("selfCollisionConstraint.syncMode", 0);
            sheet.Set("wind.influence", 0f);
            sheet.Set("wind.movingWind", 0f);
            sheet.Set("animationPoseRatio", set.FollowsAnimation ? 1f : 0f);
            sheet.Set("blendWeight", 1f);
            sheet.SetEnum("updateMode", 0);
            sheet.SetEnum("disableMode", 0, optional: true);
            sheet.Set("stablizationTimeAfterReset", 0f);
            sheet.SetEnum("cullingSettings.cameraCullingMode", 30);
            sheet.Set("cullingSettings.distanceCullingLength.use", false);
            sheet.SetEnum("normalAxis", 1);
        }

        #endregion

        #region What to tell

        private Issue OneValue(Feature feature) => new Issue(IssueLevel.Approximate, "ypcOneValue", "{0} has only one value of {1} for the whole chain", Id, feature);

        private void ReportDifferences(ChainSet set, List<Group> groups, bool springs, PlanContext context)
        {
            var bones = groups.SelectMany(g => g.Bones).Select(b => b.bone).ToList();
            if (groups.Exists(g => !g.Setting.Exact)) context.Report(new Issue(IssueLevel.Approximate, "ypcClosest", "{0} cannot reach these values. Uses the closest", Id));
            // A fitted chain has a damping curve.
            var oneDamping = groups.Where(g => !g.Fitted).SelectMany(g => g.Bones).Select(b => b.bone).ToList();
            if (oneDamping.Count > 0 && oneDamping.Max(b => b.Keep) - oneDamping.Min(b => b.Keep) > kNoticed) context.Report(OneValue(Feature.Keep));

            // These are the same for every system in which bending does not add up.
            foreach (var issue in ChainFit.Fit(SetOf(set, groups.SelectMany(g => g.Chains)), new FitTarget { OneForce = true, Falloff = FalloffBasis.RootRotation }, false, DisplayName).Issues)
                if (issue.Key == "ypcLongChain" || issue.Key == "ypcVeryLong" || issue.Key == "ypcGravityMixed" && !springs) context.Report(issue);

            var pulls = bones.SelectMany(b => b.Gravity).ToList();
            if (springs)
            {
                context.Report(new Issue(IssueLevel.Approximate, "ypcRootMoves", "The root also moves, which it did not before"));
                if (pulls.Exists(p => p.SagDegrees != 0f || p.Acceleration != 0f)) context.Report(new Issue(IssueLevel.Lost, "ypcLost", "{1} has no {0}", Feature.Gravity, Id) { Feature = Feature.Gravity });
            }
            else
            {
                if (pulls.Exists(p => p.Falloff != 0f && p.Basis != FalloffBasis.RootRotation))
                    context.Report(new Issue(IssueLevel.Approximate, "ypcFalloffBaked", "Gravity falloff works differently in {0}. The current pose is kept", Id) { Feature = Feature.GravityFalloff });
                if (groups.Exists(g => g.Differs)) context.Report(new Issue(IssueLevel.Approximate, "ypcGravityRuns", "One gravity value for branches that hang differently"));
            }
            ReportLimits(groups, context);

            if (context.Root.Root.GetComponents<Component>().Any(c => c && c.GetType().Name == "VRCAvatarDescriptor"))
                context.ReportOnce(new Issue(IssueLevel.Warning, "ypcNotOnVrchat", "VRChat removes {0} from avatars", Id));

            context.Handled(Feature.Return, Feature.Keep, Feature.Stiffness, Feature.Gravity, Feature.GravityDirection, Feature.GravityFalloff, Feature.SecondGravity,
                Feature.Inertia, Feature.InertiaReference, Feature.LimitCone, Feature.LimitHinge, Feature.LimitPolar, Feature.LimitRotation, Feature.SoftLimit,
                Feature.Exclusions, Feature.IgnoreOthers, Feature.MultiChild, Feature.Radius, Feature.Friction, Feature.AnimatedRest, Feature.ResetOnDisable);
            if (context.Options.ConvertColliders) context.Handled(Feature.Colliders);
            if (context.Options.AddEndBones && set.Chains.TrueForAll(c => c.Bones.TrueForAll(b => b.Bone || context.CanWrite(c.Bones[b.Parent].Bone)))) context.Handled(Feature.EndBone);
        }

        private void ReportLimits(List<Group> groups, PlanContext context)
        {
            bool any = false, hard = false, round = true, animated = false;
            foreach (var chain in groups.SelectMany(g => g.Chains))
                foreach (var bone in chain.Bones)
                {
                    if (bone.Anchored || WidestOf(bone.Limit) >= kNoLimit) continue;
                    any = true;
                    hard |= bone.Limit.Hardness >= 1f;
                    animated |= !bone.Limit.FollowsParent;
                    // The middle of a limit is always the bone at rest here.
                    round &= bone.Limit.Shape == LimitShape.Cone && Shapes.Angle(bone.Limit.Frame * Vector3.up, DirectionOf(chain, bone)) <= 1f;
                }
            if (!any) return;
            if (hard) context.Report(new Issue(IssueLevel.Approximate, "ypcSoftLimit", "Angle limits are soft in {0} and can be passed for a moment", Id));
            if (!round) context.Report(new Issue(IssueLevel.Approximate, "ypcLimitCone", "{0} only has round limits. Uses one that is no wider than the widest angle", Id));
            if (animated) context.Report(new Issue(IssueLevel.Approximate, "ypcLimitParent", "Angle limits are measured from {0} instead of {1}", "ypcFromParent", "ypcFromAnimation"));
        }

        #endregion
    }
}
