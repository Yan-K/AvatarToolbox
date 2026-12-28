using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    internal static partial class PoseClip
    {
        // ── Keying ──

        /// <summary>
        /// Smaller differences come from working a pose out, not from the user: of a muscle, which goes from −1 to 1; of a place, in
        /// metres; and of a quaternion's numbers, about a thirtieth of a degree.
        /// </summary>
        private const float kMuscleStep = 5e-4f, kPlaceStep = 1e-4f, kTurnStep = 3e-4f;
        private static readonly string[] kPlace = Names("RootT.", 3), kTurn = Names("RootQ.", 4), kTurns = Names(kQuaternion, 4), kEulers = Names(kEuler, 3);

        private static string[] Names(string start, int count)
        {
            var names = new string[count];
            for (int k = 0; k < count; k++) names[k] = start + "xyzw"[k];
            return names;
        }

        /// <summary>It says something about a humanoid's joints. A clip that was only just made doesn't.</summary>
        public static bool HasPose(AnimationClip clip)
        {
            if (clip == null) return false;
            if (clip.humanMotion) return true;
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                if (binding.type == typeof(Animator) && Humanoid.FromProperty(binding.propertyName) >= 0) return true;
            return false;
        }

        /// <summary>It says where the hips are. With nothing else of a pose Unity doesn't take the clip for a humanoid's.</summary>
        public static bool HasHips(AnimationClip clip) =>
            Array.Exists(AnimationUtility.GetCurveBindings(clip), b => b.type == typeof(Animator) && Array.IndexOf(Humanoid.RootProperties, b.propertyName) >= 0);

        /// <summary>
        /// Keys a pose at a frame of a clip: with <paramref name="whole"/> all of it, else only what differs from what the clip has
        /// there. A clip without a pose always gets all of it, for its other joints would go to the middle of their muscles. False
        /// when there was nothing to key. Undo has it as a step of its own, for the caller to collapse with the edit. The rig's copy
        /// stands in <paramref name="pose"/> afterwards: as before, when that is its character's.
        /// </summary>
        /// <param name="before">
        /// The pose as it was when it last agreed with the clip. New curves have it at frame 0, and it tells whether something was
        /// changed that the clip knows nothing of, such as the fingers of a clip without any: those are shown as they were.
        /// </param>
        public static bool Key(AnimationClip clip, int frame, PoseRig rig, PoseData pose, PoseData before, bool whole)
        {
            var keys = new FrameKeys(clip, frame);
            // Of these parts the clip has curves, so that a muscle of theirs without one is 0. Loading it leaves the other parts as
            // they are (PoseActor.LoadClip), so for them it is the pose before that tells.
            var told = BodyPart.None;
            for (int m = 0; m < Humanoid.MuscleCount; m++)
                if (keys.HasAny(string.Empty, Humanoid.Property(m))) told |= PoseMask.Parts.OfMuscle[m];
            bool fresh = told == BodyPart.None;
            whole |= fresh;

            // The pose last, for the copy to stand in it.
            var was = Body(before, rig);
            Vector3 hips = rig.Hips.position;
            var hipsTurn = Numbers(rig.Hips.rotation);
            var now = Body(pose, rig);
            // The body's middle moves with every limb. A clip that doesn't place the body only gets to when the hips went somewhere, or
            // one of an arm would become one that moves everything.
            bool moved = (rig.Hips.position - hips).sqrMagnitude > kPlaceStep * kPlaceStep || Differ(Numbers(rig.Hips.rotation), hipsTurn);

            bool hasPlace = keys.HasAll(string.Empty, kPlace), hasTurn = keys.HasAll(string.Empty, kTurn);
            bool place = whole || (hasPlace ? (keys.At(string.Empty, kPlace) - Of(now, kPlace)).sqrMagnitude > kPlaceStep * kPlaceStep : moved);
            bool turn = whole || (hasTurn ? Differ(keys.At(string.Empty, kTurn), Of(now, kTurn)) : moved);
            if (place) keys.Set(typeof(Animator), string.Empty, kPlace, Of(now, kPlace), Of(was, kPlace));
            if (turn) keys.SetTurn(typeof(Animator), string.Empty, kTurn, Of(now, kTurn), Of(was, kTurn));

            bool body = place || turn;
            for (int m = 0; m < Humanoid.MuscleCount; m++)
            {
                var part = PoseMask.Parts.OfMuscle[m];
                string[] name = { Humanoid.Property(m) };
                float shown = keys.HasAny(string.Empty, name) ? keys.At(string.Empty, name).x : (told & part) != 0 ? 0f : before.muscles[m];
                if (!whole && Mathf.Abs(pose.muscles[m] - shown) <= kMuscleStep) continue;
                keys.Set(typeof(Animator), string.Empty, name, Of(now, name), Of(was, name));
                body |= (part & kBeside) == 0;
            }

            // The IK goals say again where hands and feet are: left as they were they would pull them back with Foot IK. A clip that
            // does without them stays so.
            foreach (string goal in Humanoid.Goals)
            {
                string[] at = Names(goal + "T.", 3), way = Names(goal + "Q.", 4);
                if (!body || !now.ContainsKey(at[0]) || !fresh && !keys.HasAny(string.Empty, at) && !keys.HasAny(string.Empty, way)) continue;
                keys.Set(typeof(Animator), string.Empty, at, Of(now, at), Of(was, at));
                keys.SetTurn(typeof(Animator), string.Empty, way, Of(now, way), Of(was, way));
            }

            var paths = new List<string>(keys.Turned);
            foreach (var extra in pose.extras) paths.Add(extra.path);
            foreach (var extra in before.extras) paths.Add(extra.path);
            var done = new HashSet<string>(StringComparer.Ordinal);
            foreach (string path in paths)
            {
                if (path == null || !done.Add(path)) continue;
                var link = rig.Find(path);
                if (!IsExtra(link, rig)) continue;
                int at = pose.IndexOf(path), old = before.IndexOf(path);
                var rotation = at >= 0 ? pose.extras[at].rotation : link.Rotation;
                var first = old >= 0 ? before.extras[old].rotation : link.Rotation;
                bool euler = keys.HasAny(path, kEulers), has = euler || keys.HasAny(path, kTurns);
                var there = keys.At(path, euler ? kEulers : kTurns);
                // A clip that places the body is of the whole character: bones it has nothing of are as in the scene.
                var shown = euler ? Numbers(Quaternion.Euler(there)) : has ? there : Numbers(hasPlace && hasTurn ? link.Rotation : first);
                if (!(whole && (has || at >= 0)) && !Differ(Numbers(rotation), shown)) continue;
                if (euler) keys.Set(typeof(Transform), path, kEulers, AnglesNear(rotation, there), AnglesNear(first, there));
                else keys.SetTurn(typeof(Transform), path, kTurns, Numbers(rotation), Numbers(first));
            }
            return keys.Write();
        }

        /// <summary>It has curves for where the body is. Without any it plays wherever the avatar is.</summary>
        public static bool PlacesBody(AnimationClip clip)
        {
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                if (binding.type == typeof(Animator) && string.IsNullOrEmpty(binding.path) && Array.IndexOf(Humanoid.RootProperties, binding.propertyName) >= 0) return true;
            return false;
        }

        /// <summary>It is longer than what a pose is written as (<see cref="PoseFormat"/>), if only to hold one: writing a pose over it would make it shorter.</summary>
        public static bool IsLong(AnimationClip clip) => clip != null && clip.length > 1.5f / Rate(clip);

        /// <summary>
        /// Whether a pose is the one read from its clip, but for what keying it left out. <paramref name="aside"/>: muscles that turn
        /// by themselves while the eyes follow something don't tell.
        /// </summary>
        public static bool Agrees(PoseData pose, PoseData read, PoseRig rig, Predicate<int> aside)
        {
            for (int m = 0; m < Humanoid.MuscleCount; m++)
                if (Mathf.Abs(pose.muscles[m] - read.muscles[m]) > kMuscleStep && !aside(m)) return false;
            if ((pose.bodyPosition - read.bodyPosition).sqrMagnitude > kPlaceStep * kPlaceStep || Differ(Numbers(pose.bodyRotation), Numbers(read.bodyRotation))) return false;
            foreach (var extra in read.extras)
            {
                int at = pose.IndexOf(extra.path);
                if (at < 0 || Differ(Numbers(pose.extras[at].rotation), Numbers(extra.rotation))) return false;
            }
            // Keying leaves out a bone that is as in the scene. Any other the clip has nothing of has lost its curves.
            foreach (var extra in pose.extras)
                if (read.IndexOf(extra.path) < 0 && rig.Find(extra.path) is Link link && IsExtra(link, rig) && Differ(Numbers(extra.rotation), Numbers(link.Rotation))) return false;
            return true;
        }

        /// <summary>What was read of clips so far is read anew: after keys were written, or an Undo took them back.</summary>
        public static void Forget()
        {
            Close();
            s_counted = null;
        }

        /// <summary>The values of the Animator's curves by their names. The rig's copy stands in the pose then.</summary>
        private static Dictionary<string, float> Body(PoseData pose, PoseRig rig)
        {
            var body = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var (binding, value) in Values(pose, rig, null))
                if (binding.type == typeof(Animator)) body[binding.propertyName] = value;
            return body;
        }

        /// <summary>Up to four values that belong together; what there is none of is 0.</summary>
        private static Vector4 Of(Dictionary<string, float> values, string[] names)
        {
            var four = Vector4.zero;
            for (int k = 0; k < names.Length; k++)
                if (values.TryGetValue(names[k], out float value)) four[k] = value;
            return four;
        }

        private static Vector4 Numbers(Quaternion q) => new Vector4(q.x, q.y, q.z, q.w);

        /// <summary>The keys one frame of a clip is about to get. <see cref="Write"/> puts them into it, all at once.</summary>
        private sealed class FrameKeys
        {
            private readonly AnimationClip _clip;
            /// <summary>The frame's time, the one <see cref="Read"/> shows for it, and half a frame.</summary>
            private readonly float _time, _shown, _half;
            /// <summary>The clip's curves by path and name, as places in <see cref="s_curves"/>.</summary>
            private readonly Dictionary<(string path, string name), int> _there = new Dictionary<(string, string), int>();
            private readonly List<EditorCurveBinding> _bindings = new List<EditorCurveBinding>();
            private readonly List<AnimationCurve> _curves = new List<AnimationCurve>();
            /// <summary>The paths of what the clip turns by its Transform. Some are there several times.</summary>
            public readonly List<string> Turned = new List<string>();

            public FrameKeys(AnimationClip clip, int frame)
            {
                float rate = Rate(clip);
                _clip = clip;
                _time = Mathf.Max(0, frame) / rate;
                _shown = Mathf.Clamp(_time, 0f, clip.length);
                _half = 0.5f / rate;
                Open(clip);
                for (int i = 0; i < s_curves.Count; i++)
                {
                    var binding = s_curves[i].binding;
                    string path = binding.path ?? string.Empty;
                    bool turns = binding.type == typeof(Transform) && (Axis(binding.propertyName, kQuaternion) >= 0 || Axis(binding.propertyName, kEuler) >= 0);
                    if (!turns && (binding.type != typeof(Animator) || path.Length > 0)) continue;
                    var curve = CurveAt(i);
                    if (curve == null || curve.length == 0) continue;
                    _there[(path, binding.propertyName)] = i;
                    if (turns) Turned.Add(path);
                }
            }

            public bool HasAny(string path, params string[] names) => Array.Exists(names, n => _there.ContainsKey((path, n)));
            public bool HasAll(string path, string[] names) => Array.TrueForAll(names, n => _there.ContainsKey((path, n)));

            /// <summary>What the clip has there now; 0 without a curve.</summary>
            public Vector4 At(string path, string[] names) => At(path, names, _shown);

            private Vector4 At(string path, string[] names, float time)
            {
                var four = Vector4.zero;
                for (int k = 0; k < names.Length; k++)
                    if (_there.TryGetValue((path, names[k]), out int i)) four[k] = CurveAt(i).Evaluate(time);
                return four;
            }

            public void Set(Type type, string path, string[] names, Vector4 value, Vector4 before)
            {
                for (int k = 0; k < names.Length; k++)
                {
                    bool has = _there.TryGetValue((path, names[k]), out int i);
                    var binding = has ? s_curves[i].binding : EditorCurveBinding.FloatCurve(path, type, names[k]);
                    // A copy of its own: the kept one is what the clip has.
                    var curve = has ? AnimationUtility.GetEditorCurve(_clip, binding) : new AnimationCurve();
                    // As when Unity records: with a single key the curve would hold its value from the start of the clip.
                    if (!has && _time > 0f) SetKey(curve, 0f, _half, before[k]);
                    SetKey(curve, _time, _half, value[k]);
                    _bindings.Add(binding);
                    _curves.Add(curve);
                }
            }

            /// <summary>The same for a quaternion, with the sign that fits the keys beside it.</summary>
            public void SetTurn(Type type, string path, string[] names, Vector4 value, Vector4 before)
            {
                Vector4 last = Vector4.zero, next = Vector4.zero, there = before;
                if (!HasAll(path, names)) last = _time > 0f ? before : last;
                else
                {
                    float from = float.NegativeInfinity, to = float.PositiveInfinity;
                    foreach (string name in names)
                    {
                        var curve = CurveAt(_there[(path, name)]);
                        int a = First(curve, _time - _half) - 1, b = First(curve, _time + _half);
                        if (a >= 0) from = Mathf.Max(from, curve[a].time);
                        if (b < curve.length) to = Mathf.Min(to, curve[b].time);
                    }
                    if (!float.IsInfinity(from)) last = At(path, names, from);
                    if (!float.IsInfinity(to)) next = At(path, names, to);
                    there = At(path, names);
                }
                Set(type, path, names, OnSide(value, last, next, there), before);
            }

            public bool Write()
            {
                if (_bindings.Count == 0) return false;
                Undo.RegisterCompleteObjectUndo(_clip, "Key Pose");
                AnimationUtility.SetEditorCurves(_clip, _bindings.ToArray(), _curves.ToArray());
                EditorUtility.SetDirty(_clip);
                Forget();
                return true;
            }
        }

        // ── Numbers and keys ──

        /// <summary>Whether two quaternions are different rotations.</summary>
        internal static bool Differ(Vector4 a, Vector4 b)
        {
            a = a.normalized;
            b = b.normalized;
            if (Vector4.Dot(a, b) < 0f) b = -b;
            return (a - b).sqrMagnitude > kTurnStep * kTurnStep;
        }

        /// <summary>
        /// A quaternion with all signs changed is the same rotation, but curves go from number to number: to a key with the other
        /// signs they turn the long way round. So it gets those of the key before it and of the one after it (zero: there is none).
        /// When these two don't agree, one of the ways is the long one whatever is done, for keys that are there aren't touched.
        /// Then it is the way to the key that is turned farther off, which makes the least turning in all. Without either key the
        /// signs are those of <paramref name="there"/>.
        /// </summary>
        internal static Vector4 OnSide(Vector4 value, Vector4 last, Vector4 next, Vector4 there)
        {
            float side = Vector4.Dot(value, last.normalized) + Vector4.Dot(value, next.normalized);
            if (side == 0f) side = Vector4.Dot(value, there);
            return side < 0f ? -value : value;
        }

        /// <summary>
        /// The angles of a rotation that are nearest to those the curves have at the same time, which lie between those of the keys
        /// beside it. A full turn more or less is the same rotation, and so is half a turn on every axis, X the other way.
        /// </summary>
        internal static Vector3 AnglesNear(Quaternion rotation, Vector3 near)
        {
            Vector3 one = rotation.eulerAngles, other = new Vector3(180f - one.x, one.y + 180f, one.z + 180f);
            float up = Mathf.DeltaAngle(0f, one.x);
            if (Mathf.Abs(up) > 89.9f)
            {
                // Straight up or down Y and Z turn about the same axis: only their sum counts, or their difference. Each takes half of the change.
                float sign = up > 0f ? -1f : 1f, half = Mathf.DeltaAngle(near.y + sign * near.z, one.y + sign * one.z) / 2f;
                one = other = new Vector3(one.x, near.y + half, near.z + sign * half);
            }
            float oneOff = 0f, otherOff = 0f;
            for (int k = 0; k < 3; k++)
            {
                float a = Mathf.DeltaAngle(near[k], one[k]), b = Mathf.DeltaAngle(near[k], other[k]);
                one[k] = near[k] + a;
                other[k] = near[k] + b;
                oneOff += Mathf.Abs(a);
                otherOff += Mathf.Abs(b);
            }
            return oneOff <= otherOff ? one : other;
        }

        /// <summary>
        /// Gives a curve a value at a time. A key that is less than half a frame away, a time given as <paramref name="half"/>, gets
        /// the value and is otherwise left the way it was made; a new one is Clamped Auto, like those that Unity records.
        /// </summary>
        internal static void SetKey(AnimationCurve curve, float time, float half, float value)
        {
            int at = -1;
            for (int i = First(curve, time - half); i < curve.length && curve[i].time < time + half; i++)
                if (at < 0 || Mathf.Abs(curve[i].time - time) < Mathf.Abs(curve[at].time - time)) at = i;
            if (at >= 0)
            {
                var key = curve[at];
                key.value = value;
                at = curve.MoveKey(at, key);
            }
            else
            {
                at = curve.AddKey(new Keyframe(time, value));
                SetTangents(curve, at, AnimationUtility.TangentMode.ClampedAuto, AnimationUtility.TangentMode.ClampedAuto, false);
            }
            for (int i = Mathf.Max(0, at - 1); i <= at + 1 && i < curve.length; i++)
                SetTangents(curve, i, AnimationUtility.GetKeyLeftTangentMode(curve, i), AnimationUtility.GetKeyRightTangentMode(curve, i), AnimationUtility.GetKeyBroken(curve, i));
        }

        /// <summary>
        /// Giving a key a mode, even the one it has, is the public way to have Unity work its tangents out anew. Free ones are the
        /// user's, and whether both sides go together stays as told.
        /// </summary>
        private static void SetTangents(AnimationCurve curve, int key, AnimationUtility.TangentMode left, AnimationUtility.TangentMode right, bool broken)
        {
            if (left != AnimationUtility.TangentMode.Free) AnimationUtility.SetKeyLeftTangentMode(curve, key, left);
            if (right != AnimationUtility.TangentMode.Free) AnimationUtility.SetKeyRightTangentMode(curve, key, right);
            if (AnimationUtility.GetKeyBroken(curve, key) != broken) AnimationUtility.SetKeyBroken(curve, key, broken);
        }

        /// <summary>The first key at a time or after it; the number of keys when there is none.</summary>
        private static int First(AnimationCurve curve, float time)
        {
            int from = 0, to = curve.length;
            while (from < to)
            {
                int middle = (from + to) / 2;
                if (curve[middle].time < time) from = middle + 1;
                else to = middle;
            }
            return from;
        }
    }
}
