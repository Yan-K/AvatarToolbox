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

        /// <summary>What the fields are to be, apart from the bones and colliders and from what is the same for every component.</summary>
        private sealed class Values
        {
            public bool Springs, Turns, Restores, Limits, FollowsAnimation;
            /// <summary>See <see cref="Group.Carried"/>.</summary>
            public bool Carried;
            /// <summary>The limit angle is null without limits, and the radius when no bone is to collide.</summary>
            public CurveParam Damping, Stiffness, LimitAngle, Radius;
            public float Attenuation, Gravity, Falloff, World = 1f, Local = 1f, LimitStiffness = 1f, Friction;
            public Vector3 Down = Vector3.down;
            /// <summary>Only for a BoneSpring.</summary>
            public float SpringPower, SpringDistance;
        }

        /// <param name="tell">Gets what the fields can't take as it is; null = nobody wants to know.</param>
        /// <param name="references">What there is to say about where the component is, see <see cref="LostReferences"/>.</param>
        private Values ValuesOf(ChainSet set, Group group, bool springs, Action<Issue> tell = null, IEnumerable<Issue> references = null)
        {
            var values = new Values { Springs = springs, Turns = group.Trees[0].Turns, FollowsAnimation = set.FollowsAnimation, Carried = group.Carried };
            FindForces(values, group, tell);
            (values.World, values.Local) = InertiaOf(set, group, tell);
            if (tell != null && references != null)
                foreach (var issue in references) tell(issue);
            FindLimits(values, group);
            if (group.Bones.Any(b => b.bone.Radius > 0f))
            {
                // In the world, whatever the scale. A capsule can start at the root, so that counts as well.
                var roots = group.Trees.Select(t => (0f, RadiusOf(t.Chain.Bones[0].Radius > 0f ? t.Chain.Bones[0] : t.First.First()))).ToArray();
                values.Radius = FieldOf(group.Bones, RadiusOf, roots);
            }
            values.Friction = Mathf.Clamp(set.Friction, 0f, kMostFriction);
            TellRange("friction", set.Friction, values.Friction, tell, Feature.Friction);
            if (springs) FindSpring(values, group);
            return values;
        }

        /// <summary>False when there is no place for it. The reason has been reported.</summary>
        private bool AddCloth(ChainSet set, Group group, bool springs, PlanContext context)
        {
            var place = PlaceOf(set.Host.transform, TiesOf(set, group, springs), context);
            if (!place)
            {
                context.Report(NoPlace(set.Host));
                return false;
            }
            var values = ValuesOf(set, group, springs, context.Report, LostReferences(set, group, place, context));
            var component = Write(group.Trees, values, place, CollidersOf(set, context), IsOnAt(place, set), context);
            context.Chains(component, group.Chains.ToArray());
            LeaveHost(set, place, component, context);
            return true;
        }

        private static Issue NoPlace(GameObject host) => On(host, new Issue(IssueLevel.Error, "ypcUnevenScale", "No place with an even scale for the component above {0}", host));

        private static List<ObjectRef> CollidersOf(ChainSet set, PlanContext context) =>
            context.Options.ConvertColliders ? set.Colliders.SelectMany(context.Colliders).ToList() : new List<ObjectRef>();

        /// <summary>Whether what is added there runs from the start, as the original does.</summary>
        private static bool IsOnAt(Transform place, ChainSet set) => set.Enabled && ObjectsAbove(set.Host, place).TrueForAll(o => o.activeSelf);

        /// <summary>A new component with all its fields, and the objects at the ends of the chains.</summary>
        private ObjectRef Write(IReadOnlyList<Tree> trees, Values values, Transform place, List<ObjectRef> colliders, bool enabled, PlanContext context)
        {
            var ops = context.Ops;
            var ends = new Dictionary<BoneSample, ObjectRef>();
            foreach (var chain in trees.Select(t => t.Chain))
                foreach (var end in chain.Bones)
                    if (!end.Bone) ends.Add(end, ops.AddObject(ObjectRef.To(chain.Bones[end.Parent].Bone), ChainWalk.EndName, end.LocalOffset, Quaternion.identity, Vector3.one, HelperKind.EndBone));

            var component = ops.AddComponent(ObjectRef.To(place.gameObject), context.TypeOf(ClothType.FullName));
            foreach (var tree in trees) _places.Add(tree.Chain, place);

            var sheet = new Sheet(ops, component);
            sheet.SetEnum("clothType", values.Springs ? kBoneSpring : kBoneCloth);
            sheet.SetList("rootBones", trees.Select(t => ObjectRef.To(t.Chain.Root)));
            sheet.SetEnum("connectionMode", 0);
            sheet.Set("rootRotation", values.Turns ? 1f : 0f);
            sheet.Set("rotationalInterpolation", 1f);
            WriteForces(sheet, values);
            WriteInertia(sheet, values);
            WriteLimits(sheet, values);
            WriteCollision(sheet, trees, values, colliders, ends);
            if (values.Springs) WriteSpring(sheet, values);
            WriteRest(sheet, values);
            ops.SetEnabled(component, enabled);
            return component;
        }

        /// <summary>Tells what turning the object of the original off does no longer, when the component is somewhere else.</summary>
        private static void LeaveHost(ChainSet set, Transform place, ObjectRef component, PlanContext context)
        {
            if (place == set.Host.transform) return;
            var above = ObjectsAbove(set.Host, place);
            if (context.Animations.TurnsOnOrOff(above))
                context.Report(On(place.gameObject, new Issue(IssueLevel.Note, "ypcMovedTo", "Added to {0}. Turning {1} off no longer stops it", place.gameObject, set.Host)));
            foreach (var o in above)
                context.Breaks(new BrokenBinding { Object = o, Type = typeof(GameObject), Property = "m_IsActive", Reason = BindingReason.HostNoLongerMatters, MovedTo = component.AsGameObject });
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

        /// <summary>Where a component goes, and what there is to say about it.</summary>
        private struct Placing
        {
            /// <summary>Null when there is no place.</summary>
            public Transform Place;
            /// <summary>Where it would go if the user had not chosen the root for all.</summary>
            public Transform Home;
            /// <summary>Why it is not where it was wanted; null when it is, or when the user has chosen.</summary>
            public (string key, string text)? Moved;
            /// <summary>It swings differently there.</summary>
            public bool Differs;
        }

        /// <summary><paramref name="wanted"/> where it swings the same there, or what the user has chosen for all.</summary>
        private static Placing FindPlace(Transform wanted, Ties ties, PlanContext context)
        {
            var avatar = context.Root.Root.transform;
            var reason = WhyNot(wanted, ties, context);
            var place = reason == null ? wanted : PlaceAbove(wanted, ties, context);
            // Then everything above it is in a chain or not part of the source. It still works there, only not quite the same.
            bool differs = !place && CanHold(wanted, context) && ties.Lean(wanted) >= kMostLean;
            if (!place && CanHold(wanted, context)) place = wanted;

            if (context.Options.MagicaLocation == MagicaLocation.AvatarRoot && CanHold(avatar, context))
                return new Placing { Place = avatar, Home = place, Differs = place && ties.Lean(avatar, place) >= kMostLean };
            return new Placing { Place = place, Home = place, Moved = place && place != wanted ? reason : null, Differs = differs };
        }

        /// <summary>The same, and reports what there is to say about it.</summary>
        private static Transform PlaceOf(Transform wanted, Ties ties, PlanContext context)
        {
            var found = FindPlace(wanted, ties, context);
            if (found.Moved is (string key, string text)) context.Report(On(found.Place.gameObject, new Issue(IssueLevel.Note, key, text, found.Place.gameObject, wanted.gameObject)));
            if (found.Differs) context.Report(SwingsOn(found.Place));
            return found.Place;
        }

        private static Issue SwingsOn(Transform place) =>
            On(place.gameObject, new Issue(IssueLevel.Approximate, "ypcPlaceSwing", "Swings differently on {0}, because of gravity falloff", place.gameObject) { Feature = Feature.GravityFalloff });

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

        private static void FindForces(Values values, Group group, Action<Issue> tell)
        {
            values.Damping = FieldOf(group.Bones, b => group.Damping[b], (0f, group.Setting.Damping));
            values.Restores = group.Restores;
            // With the value at the root the curve starts at 1.
            values.Stiffness = group.Restores ? FieldOf(group.Bones, b => group.Stiffness[b], (0f, group.Setting.Stiffness)) : new CurveParam { Value = 0f };
            values.Attenuation = group.Setting.Attenuation;

            float gravity = values.Springs ? 0f : group.Gravity;
            values.Gravity = Mathf.Min(gravity, MagicaMath.MostGravity);
            TellRange("gravity", gravity, values.Gravity, tell);
            if (gravity <= 0f) return;
            values.Down = group.Down;
            values.Falloff = Mathf.Clamp01(group.Falloff);
        }

        private static void WriteForces(Sheet sheet, Values values)
        {
            sheet.Set("damping", values.Damping);
            sheet.Set(Restoration + "useAngleRestoration", values.Restores);
            sheet.Set(Restoration + "stiffness", values.Stiffness);
            sheet.Set(Restoration + "velocityAttenuation", values.Attenuation);
            sheet.Set(Restoration + "gravityFalloff", 0f);
            sheet.Set("gravity", values.Gravity);
            sheet.Set("gravityDirection", FieldValue.Of(values.Down));
            sheet.Set("gravityFalloff", values.Falloff);
        }

        /// <summary>Nothing for differences nobody would notice.</summary>
        private static void TellRange(string field, float needed, float used, Action<Issue> tell, Feature feature = Feature.None)
        {
            if (Mathf.Abs(needed - used) > 0.005f)
                tell?.Invoke(new Issue(IssueLevel.Approximate, "ypcForceRange", "{0} would need {1}. Uses {2}", ObjectNames.NicifyVariableName(field), needed, used) { Feature = feature });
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

        /// <summary>worldInertia and localInertia for the chains of a group.</summary>
        private (float world, float local) InertiaOf(ChainSet set, Group group, Action<Issue> tell)
        {
            float world = 1f, local = 1f;
            bool anyLocal = false, anyWorld = false;
            for (int i = 0; i < set.Inertias.Count; i++)
            {
                var (share, least, most) = SharesOf(set, group, i);
                if (most <= 0f) continue;
                if (most - least > kNoticed) tell?.Invoke(OneValue(Feature.Inertia));
                if (IsLocal(set.Inertias[i], group))
                {
                    local *= 1f - share;
                    anyLocal = true;
                    continue;
                }
                world *= 1f - share;
                anyWorld = true;
                if (!set.Inertias[i].Rotation && !group.Carried) tell?.Invoke(new Issue(IssueLevel.Approximate, "ypcTurnsToo", "{0} also follows turning, not only movement", Id) { Feature = Feature.Inertia });
            }
            if (float.IsNaN(group.Inertia)) return (world, local);

            // It was found together with the rest, from all of them, and the component takes out the movement and the turning
            // alike. One that goes with the whole avatar stays on its field, where animation does not count.
            float left = Mathf.Clamp01(1f - group.Inertia);
            return anyWorld && !anyLocal ? (left, 1f) : (1f, left);
        }

        /// <summary>It goes by what the roots are fixed to, and not by the object of the component.</summary>
        private static bool IsLocal(InertiaFollow inertia, Group group) => inertia.Rotation && inertia.Reference == ChainFit.AnchorOf(group.Trees[0].From.Root);

        /// <summary>What the source follows although the component on this object goes by something else; empty when it moves the same.</summary>
        private static IEnumerable<Issue> LostReferences(ChainSet set, Group group, Transform place, PlanContext context)
        {
            var root = group.Trees[0].From.Root;
            for (int i = 0; i < set.Inertias.Count; i++)
            {
                var inertia = set.Inertias[i];
                if (IsLocal(inertia, group) || SharesOf(set, group, i).most <= 0f) continue;
                // The root of a chain goes wherever the object above it goes, and what does not move by itself wherever the avatar goes.
                bool same = inertia.Reference && (inertia.Reference == place || inertia.Reference == root && ChainFit.AnchorOf(root) == place)
                    || context.IsStill(place) && (!inertia.Reference || context.IsStill(inertia.Reference));
                if (!same)
                    yield return new Issue(IssueLevel.Approximate, "ypcInertiaWorld", "Movement damping follows {0} instead of {1}", place, inertia.Reference ? inertia.Reference : (object)"ypcWorld") { Feature = Feature.InertiaReference };
            }
        }

        private static void WriteInertia(Sheet sheet, Values values)
        {
            sheet.Set(Inertia + "worldInertia", values.World);
            sheet.Set(Inertia + "localInertia", values.Local);
            sheet.Set(Inertia + "depthInertia", 0f);
            sheet.Set(Inertia + "movementInertiaSmoothing", 0f);
            foreach (string limit in kSpeedLimits) sheet.Set(Inertia + limit + ".use", false);
            if (values.Carried)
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

        private static void FindLimits(Values values, Group group)
        {
            var limits = group.Bones.Select(b => b.bone.Limit).Where(l => WidestOf(l) < kNoLimit).ToList();
            values.Limits = limits.Count > 0;
            if (!values.Limits) return;
            // The fit may have found a smaller one to hold back what the source's limit does not let through at all.
            values.LimitAngle = FieldOf(group.Bones, b => WidestOf(b.Limit) < kNoLimit ? WidestOf(b.Limit) * group.LimitScale : kNoLimit);
            values.LimitStiffness = Mathf.Clamp01(limits.Average(l => l.Hardness));
        }

        private static void WriteLimits(Sheet sheet, Values values)
        {
            sheet.Set(Limit + "useAngleLimit", values.Limits);
            sheet.Set(Limit + "limitAngle", values.LimitAngle ?? new CurveParam { Value = 60f });
            sheet.Set(Limit + "stiffness", values.LimitStiffness);
        }

        private static float RadiusOf(BoneSample bone) => Mathf.Clamp(bone.Radius, kLeastRadius, kMostRadius);

        private static void WriteCollision(Sheet sheet, IReadOnlyList<Tree> trees, Values values, List<ObjectRef> colliders, Dictionary<BoneSample, ObjectRef> ends)
        {
            bool collides = colliders.Count > 0 && values.Radius != null;
            // Then there is nothing to mark on single bones either.
            if (!collides)
                foreach (var bone in trees.SelectMany(t => t.Chain.Bones)) bone.Radius = 0f;
            // Edge, also for sources that only test the joints: a collider thinner than a bone is long then cannot pass between them,
            // and passing through the body is worse than being held off it.
            sheet.SetEnum(Collision + "mode", collides ? 2 : 0);
            sheet.Set("radius", collides ? values.Radius : new CurveParam { Value = 0.02f });
            sheet.Set(Collision + "friction", values.Friction);
            sheet.SetList(Collision + "colliderList", colliders);

            var colliding = new List<ObjectRef>();
            if (values.Springs && collides)
                foreach (var bone in trees.SelectMany(t => t.Chain.Bones).Where(b => b.Radius > 0f)) colliding.Add(bone.Bone ? ObjectRef.To(bone.Bone) : ends[bone].AsTransform);
            sheet.SetList(Collision + "collisionBones", colliding);
        }

        /// <summary>The root springs back as fast as the first segment turns back.</summary>
        private static void FindSpring(Values values, Group group)
        {
            var first = group.Trees.SelectMany(t => t.First).ToList();
            var response = new Response(first.Average(b => b.Return), first.Average(b => b.Keep)).AtRate(60f, MagicaMath.StepRate);
            values.SpringPower = Mathf.Clamp(response.Return, 0.001f, 0.2f);
            values.SpringDistance = Mathf.Min(0.5f, first.Average(b => b.Length));
        }

        private static void WriteSpring(Sheet sheet, Values values)
        {
            sheet.Set(Spring + "useSpring", true);
            sheet.Set(Spring + "springPower", values.SpringPower);
            sheet.Set(Spring + "limitDistance", values.SpringDistance);
            sheet.Set(Spring + "normalLimitRatio", 1f);
            sheet.Set(Spring + "springNoise", 0f);
            sheet.SetCurved(Collision + "limitDistance", 0.05f);
        }

        /// <summary>What the source has nothing like, so that it does not change the movement.</summary>
        private static void WriteRest(Sheet sheet, Values values)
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
            sheet.Set("animationPoseRatio", values.FollowsAnimation ? 1f : 0f);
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
