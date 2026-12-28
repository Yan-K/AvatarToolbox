using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YanK.PoseEditor
{
    /// <summary>How a still pose lies in a clip. As it comes: a single frame that doesn't loop.</summary>
    internal readonly struct PoseFormat
    {
        private readonly bool _two;
        public readonly bool Loop;

        /// <param name="frames">1, or 2: the same pose once more on the next frame, so that the clip has a length.</param>
        public PoseFormat(int frames, bool loop)
        {
            _two = frames > 1;
            Loop = loop;
        }

        public int Frames => _two ? 2 : 1;
    }

    /// <summary>Poses from clips and back. Reads a clip the way Idle Master does, so both show the same pose.</summary>
    internal static partial class PoseClip
    {
        private const float kFrameRate = 60f;
        private const string kQuaternion = "m_LocalRotation.", kEuler = "localEulerAnglesRaw.";

        private static AnimationClip s_counted;
        private static int s_countedAt, s_frames;
        private static bool s_part;

        /// <summary>The clip's frames after the first; 0 for a still pose, however long it is held.</summary>
        public static int Frames(AnimationClip clip)
        {
            if (clip == null || clip.length <= 0.0001f) return 0;
            Count(clip);
            return s_frames;
        }

        /// <summary>A Humanoid clip that doesn't place the body, such as one of a hand (<see cref="PoseStage.SaveParts"/>): it is made to play over another one.</summary>
        public static bool IsPart(AnimationClip clip)
        {
            if (clip == null) return false;
            Count(clip);
            return s_part;
        }

        private static void Count(AnimationClip clip)
        {
            int at = EditorUtility.GetDirtyCount(clip);
            if (clip == s_counted && at == s_countedAt) return;
            s_counted = clip;
            s_countedAt = at;
            s_frames = clip.length <= 0.0001f || IsStill(clip) ? 0 : Mathf.Max(1, Mathf.RoundToInt(clip.length * Rate(clip)));
            bool muscles = false, body = false;
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                if (binding.type != typeof(Animator) || !string.IsNullOrEmpty(binding.path)) continue;
                muscles |= Humanoid.FromProperty(binding.propertyName) >= 0;
                body |= Array.IndexOf(Humanoid.RootProperties, binding.propertyName) >= 0;
            }
            s_part = muscles && !body;
        }

        private static bool IsStill(AnimationClip clip)
        {
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                if (curve == null) continue;
                var keys = curve.keys;
                for (int i = 1; i < keys.Length; i++)
                    if (Mathf.Abs(keys[i].value - keys[0].value) > 1e-5f) return false;
            }
            foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
            {
                var keys = AnimationUtility.GetObjectReferenceCurve(clip, binding);
                for (int i = 1; i < keys.Length; i++)
                    if (keys[i].value != keys[0].value) return false;
            }
            return true;
        }

        private static float Rate(AnimationClip clip) => clip.frameRate > 0f ? clip.frameRate : kFrameRate;

        /// <summary>A still pose of the whole body in a file of its own: saving over it loses no animation, and makes no hand's clip one that moves everything.</summary>
        public static bool CanOverwrite(AnimationClip clip) =>
            clip != null && AssetDatabase.IsMainAsset(clip) && AssetDatabase.IsOpenForEdit(clip) && (clip.hideFlags & HideFlags.NotEditable) == 0
            && AssetDatabase.GetAssetPath(clip).EndsWith(".anim", StringComparison.OrdinalIgnoreCase) && !IsReadOnly(AssetDatabase.GetAssetPath(clip)) && Frames(clip) == 0 && !IsPart(clip);

        private static bool IsReadOnly(string path) => File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;

        // ── The curves of the clip read last ──

        /// <summary>Getting a curve copies all its keys, and while a frame is dragged the clip is read at every step. So its curves are kept for that long: up to this many keys (128 MB), and this many seconds after the last step.</summary>
        private const int kMostKeys = 1 << 22;
        private const double kKept = 3;
        private static AnimationClip s_opened;
        private static int s_openedAt, s_keys;
        private static double s_openedLast;
        /// <summary>Without its curve: one there was no room for, or not read yet.</summary>
        private static readonly List<(EditorCurveBinding binding, AnimationCurve curve)> s_curves = new List<(EditorCurveBinding, AnimationCurve)>();
        private static readonly List<(EditorCurveBinding binding, ObjectReferenceKeyframe[] keys)> s_objects = new List<(EditorCurveBinding, ObjectReferenceKeyframe[])>();

        private static void Open(AnimationClip clip)
        {
            s_openedLast = EditorApplication.timeSinceStartup;
            int at = EditorUtility.GetDirtyCount(clip);
            if (clip == s_opened && at == s_openedAt) return;
            Close();
            foreach (var binding in AnimationUtility.GetCurveBindings(clip)) s_curves.Add((binding, null));
            foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip)) s_objects.Add((binding, AnimationUtility.GetObjectReferenceCurve(clip, binding)));
            s_opened = clip;
            s_openedAt = at;
            EditorApplication.update += CloseLater;
        }

        private static void Close()
        {
            EditorApplication.update -= CloseLater;
            s_opened = null;
            s_keys = 0;
            s_curves.Clear();
            s_objects.Clear();
        }

        private static void CloseLater()
        {
            if (EditorApplication.timeSinceStartup - s_openedLast > kKept) Close();
        }

        private static AnimationCurve CurveAt(int i)
        {
            var (binding, curve) = s_curves[i];
            if (curve != null) return curve;
            curve = AnimationUtility.GetEditorCurve(s_opened, binding);
            if (curve == null || s_keys + curve.length > kMostKeys) return curve;
            s_keys += curve.length;
            s_curves[i] = (binding, curve);
            return curve;
        }

        // ── Reading ──

        /// <summary>
        /// One frame of a clip as a pose, with its other curves in <paramref name="kept"/>. <paramref name="found"/>: an empty mask,
        /// to learn what of the pose the clip has curves of; the other muscles are 0.
        /// </summary>
        public static PoseData Read(AnimationClip clip, int frame, PoseRig rig, List<KeptCurve> kept, PoseMask found = null)
        {
            kept.Clear();
            float time = Mathf.Clamp(frame / Rate(clip), 0f, clip.length);
            var pose = new PoseData();
            var root = new float[7];
            int rootFound = 0;
            bool humanoid = false, skeleton = false;
            var bones = new PoseMask();
            var turns = new Dictionary<string, Vector4>(StringComparer.Ordinal);
            var eulers = new Dictionary<string, Vector3>(StringComparer.Ordinal);

            Open(clip);
            for (int i = 0; i < s_curves.Count; i++)
            {
                var binding = s_curves[i].binding;
                var curve = CurveAt(i);
                if (curve == null || curve.length == 0) continue;
                float value = curve.Evaluate(time);
                if (binding.type == typeof(Animator) && string.IsNullOrEmpty(binding.path))
                {
                    int muscle = Humanoid.FromProperty(binding.propertyName);
                    if (muscle >= 0)
                    {
                        pose.muscles[muscle] = value;
                        if (found != null) found[muscle] = 1f;
                        humanoid = true;
                        continue;
                    }
                    int r = Array.IndexOf(Humanoid.RootProperties, binding.propertyName);
                    if (r >= 0)
                    {
                        root[r] = value;
                        rootFound |= 1 << r;
                        continue;
                    }
                    // The old pose's IK goals would pull the new one's hands and feet back: they are written anew.
                    if (IsGoal(binding.propertyName)) continue;
                }
                if (binding.type == typeof(Transform))
                {
                    var link = rig.Find(binding.path);
                    if (link != null && link.IsHuman)
                    {
                        // A generic clip's skeleton is read as a whole below.
                        skeleton = true;
                        if (found != null) Find(bones, link.Bone, binding.propertyName);
                        if (Axis(binding.propertyName, "m_LocalScale.") < 0) continue;
                    }
                    else if (IsExtra(link, rig))
                    {
                        int q = Axis(binding.propertyName, kQuaternion), e = Axis(binding.propertyName, kEuler);
                        if (q >= 0)
                        {
                            turns.TryGetValue(binding.path, out var turn);
                            turn[q] = value;
                            turns[binding.path] = turn;
                            continue;
                        }
                        if (e >= 0)
                        {
                            eulers.TryGetValue(binding.path, out var euler);
                            euler[e] = value;
                            eulers[binding.path] = euler;
                            continue;
                        }
                    }
                }
                kept.Add(new KeptCurve
                {
                    path = binding.path, type = binding.type.AssemblyQualifiedName, property = binding.propertyName, isDiscrete = binding.isDiscreteCurve, value = value,
                });
            }
            foreach (var (binding, keys) in s_objects)
            {
                if (keys == null || keys.Length == 0) continue;
                Object reference = keys[0].value;
                foreach (var key in keys)
                    if (key.time <= time + 1e-5f) reference = key.value;
                kept.Add(new KeptCurve { path = binding.path, type = binding.type.AssemblyQualifiedName, property = binding.propertyName, isObject = true, reference = reference });
            }

            // Of only the hips. A generic clip can have these curves too, for its root motion.
            humanoid |= rootFound != 0 && !skeleton;
            if (humanoid && rootFound == 0x7f)
            {
                pose.bodyPosition = new Vector3(root[0], root[1], root[2]);
                pose.bodyRotation = new Quaternion(root[3], root[4], root[5], root[6]).normalized;
            }
            else
            {
                var played = rig.Sample(clip, time, humanoid);
                if (!humanoid)
                {
                    played.muscles.CopyTo(pose.muscles, 0);
                    found?.Set(bones, 1f);
                    // What held the skeleton is in the body now.
                    string transform = typeof(Transform).AssemblyQualifiedName;
                    kept.RemoveAll(k => k.type == transform && rig.Find(k.path) is Link link && rig.Posed.Contains(link));
                }
                pose.bodyPosition = played.bodyPosition;
                pose.bodyRotation = played.bodyRotation;
            }
            if (found != null && humanoid)
            {
                // RootT is the first three, RootQ the other four. Of a body with only one of them the clip tells that.
                if ((rootFound & 7) == 7) found.HipsPosition = 1f;
                if ((rootFound & 0x78) == 0x78) found.HipsRotation = 1f;
            }
            foreach (var turn in turns)
                if (turn.Value.sqrMagnitude > 1e-6f) pose.SetExtra(turn.Key, new Quaternion(turn.Value.x, turn.Value.y, turn.Value.z, turn.Value.w).normalized);
            foreach (var euler in eulers) pose.SetExtra(euler.Key, Quaternion.Euler(euler.Value));
            if (found != null)
                foreach (var extra in pose.extras) found.SetExtra(extra.path, 1f);
            return pose;
        }

        /// <summary>A pose turns it by a rotation of its own. Not the avatar itself: a clip's curves for that one are kept as they are, or it would leave its place in the scene.</summary>
        private static bool IsExtra(Link link, PoseRig rig) => link != null && link.Holder != null && !link.IsHuman && !rig.Posed.Contains(link);

        /// <summary>What a curve on a humanoid bone's transform moves.</summary>
        private static void Find(PoseMask found, HumanBodyBones bone, string property)
        {
            bool turns = Axis(property, kQuaternion) >= 0 || Axis(property, kEuler) >= 0;
            if (bone != HumanBodyBones.Hips)
            {
                if (turns) found.Set(bone, 1f);
            }
            else if (turns) found.HipsRotation = 1f;
            else if (Axis(property, "m_LocalPosition.") >= 0) found.HipsPosition = 1f;
        }

        private static int Axis(string property, string start) =>
            property.StartsWith(start, StringComparison.Ordinal) && property.Length == start.Length + 1 ? "xyzw".IndexOf(property[start.Length]) : -1;

        private static bool IsGoal(string property)
        {
            foreach (string goal in Humanoid.Goals)
                if (property.StartsWith(goal + "T.", StringComparison.Ordinal) || property.StartsWith(goal + "Q.", StringComparison.Ordinal)) return true;
            return false;
        }

        // ── Writing ──

        /// <summary>
        /// The curves a pose is made of, each with its value in it. The rig's copy stands in the pose then. <paramref name="parts"/> as
        /// for <see cref="Write"/>.
        /// </summary>
        private static List<(EditorCurveBinding binding, float value)> Values(PoseData pose, PoseRig rig, PoseMask parts)
        {
            var values = new List<(EditorCurveBinding, float)>();
            void Animate(string property, float value) => values.Add((EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), property), value));

            for (int i = 0; i < 3; i++)
                if (parts == null || parts.HipsPosition != 0f) Animate(Humanoid.RootProperties[i], pose.bodyPosition[i]);
            for (int i = 0; i < 4; i++)
                if (parts == null || parts.HipsRotation != 0f) Animate(Humanoid.RootProperties[3 + i], pose.bodyRotation[i]);
            rig.Set(pose);
            var goals = parts == null || HasGoals(parts) ? rig.Goals(pose) : null;
            if (goals != null)
                for (int g = 0; g < Humanoid.Goals.Length; g++)
                    for (int k = 0; k < 7; k++)
                        Animate(Humanoid.Goals[g] + (k < 3 ? "T." + "xyz"[k] : "Q." + "xyzw"[k - 3]), goals[g * 7 + k]);
            for (int m = 0; m < Humanoid.MuscleCount; m++)
                if (parts == null || parts[m] != 0f) Animate(Humanoid.Property(m), pose.muscles[m]);
            void Turn(string path, Quaternion rotation)
            {
                for (int k = 0; k < 4; k++) values.Add((EditorCurveBinding.FloatCurve(path, typeof(Transform), kQuaternion + "xyzw"[k]), rotation[k]));
            }
            foreach (var extra in pose.extras)
                if (parts == null || parts.Extra(extra.path) != 0f) Turn(extra.path, extra.rotation);
            // Extra bones that were chosen by themselves are in it also when they aren't turned.
            if (parts != null && parts.Extras == 0f)
                foreach (var link in rig.Links)
                    if (!link.IsHuman && parts.Extra(link.Path) != 0f && pose.IndexOf(link.Path) < 0) Turn(link.Path, link.Rotation);
            return values;
        }

        /// <summary>
        /// The pose as a still clip. The rig's copy stands in it. <paramref name="parts"/>: only those, whatever their strength;
        /// the clip then has no curves of anything else, the expressions and toggles of <paramref name="kept"/> included.
        /// </summary>
        public static AnimationClip Write(PoseData pose, List<KeptCurve> kept, PoseRig rig, PoseMask parts = null, PoseFormat format = default)
        {
            var bindings = new List<EditorCurveBinding>();
            var curves = new List<AnimationCurve>();
            void Add(EditorCurveBinding binding, float value)
            {
                bindings.Add(binding);
                var first = new Keyframe(0f, value, 0f, 0f);
                curves.Add(format.Frames > 1 ? new AnimationCurve(first, new Keyframe(1f / kFrameRate, value, 0f, 0f)) : new AnimationCurve(first));
            }
            foreach (var (binding, value) in Values(pose, rig, parts)) Add(binding, value);

            var objects = new List<KeyValuePair<EditorCurveBinding, Object>>();
            foreach (var curve in kept)
            {
                if (parts != null && !parts.IsWhole) break;
                var type = Type.GetType(curve.type);
                if (type == null) continue;
                if (curve.isObject) objects.Add(new KeyValuePair<EditorCurveBinding, Object>(EditorCurveBinding.PPtrCurve(curve.path, type, curve.property), curve.reference));
                else Add(curve.isDiscrete ? EditorCurveBinding.DiscreteCurve(curve.path, type, curve.property) : EditorCurveBinding.FloatCurve(curve.path, type, curve.property), curve.value);
            }

            var clip = new AnimationClip { frameRate = kFrameRate };
            AnimationUtility.SetEditorCurves(clip, bindings.ToArray(), curves.ToArray());
            foreach (var o in objects)
                AnimationUtility.SetObjectReferenceCurve(clip, o.Key, new[] { new ObjectReferenceKeyframe { time = 0f, value = o.Value } });
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = format.Loop;
            settings.keepOriginalOrientation = settings.keepOriginalPositionY = settings.keepOriginalPositionXZ = true;
            settings.loopBlendOrientation = settings.loopBlendPositionY = settings.loopBlendPositionXZ = true;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            return clip;
        }

        /// <summary>
        /// How a pose is to be written to <paramref name="path"/>, asked before it is: a clip that is there already stays the way it
        /// was made, a new one is made like <paramref name="fresh"/>.
        /// </summary>
        public static PoseFormat FormatAt(string path, PoseFormat fresh)
        {
            var there = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            return there == null ? fresh : new PoseFormat(IsOneFrame(there) ? 1 : 2, AnimationUtility.GetAnimationClipSettings(there).loopTime);
        }

        /// <summary>The clip has no length. To object references Unity gives a frame more than their last key, so with those the keys tell.</summary>
        private static bool IsOneFrame(AnimationClip clip)
        {
            if (clip.length <= 0.0001f) return true;
            var objects = AnimationUtility.GetObjectReferenceCurveBindings(clip);
            if (objects.Length == 0) return false;
            foreach (var binding in objects)
                foreach (var key in AnimationUtility.GetObjectReferenceCurve(clip, binding))
                    if (key.time > 0.0001f) return false;
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                var keys = AnimationUtility.GetEditorCurve(clip, binding)?.keys;
                if (keys != null && keys.Length > 0 && keys[keys.Length - 1].time > 0.0001f) return false;
            }
            return true;
        }

        /// <summary>Parts that can move without a hand or foot of the body leaving its IK goal.</summary>
        private const BodyPart kBeside = BodyPart.LeftFingers | BodyPart.RightFingers | BodyPart.Eyes | BodyPart.Jaw | BodyPart.LeftToes | BodyPart.RightToes;

        /// <summary>
        /// Whether a clip of these parts can hold the IK goals. They are told from the body's middle, so they are right only
        /// together with all that moves it; without it Foot IK would pull hands and feet to some other place.
        /// </summary>
        private static bool HasGoals(PoseMask parts)
        {
            if (parts.HipsPosition == 0f || parts.HipsRotation == 0f) return false;
            for (int m = 0; m < Humanoid.MuscleCount; m++)
                if (parts[m] == 0f && (PoseMask.Parts.OfMuscle[m] & kBeside) == 0) return false;
            return true;
        }

        /// <summary>An asset label: nothing in a clip itself tells, and one among the curves would be played with them.</summary>
        private const string kDistances = "PoseDistances";

        /// <summary>The clip was saved with the distance of its avatar to the first character's in it (<see cref="PoseStage.Save"/>).</summary>
        public static bool HasDistances(AnimationClip clip) => clip != null && AssetDatabase.Contains(clip) && Array.IndexOf(AssetDatabase.GetLabels(clip), kDistances) >= 0;

        /// <summary>Marks a saved clip as one with the distances in it, or as one without. Labels of the user's stay.</summary>
        internal static void MarkDistances(AnimationClip clip, bool has)
        {
            if (HasDistances(clip) == has) return;
            var labels = new List<string>(AssetDatabase.GetLabels(clip));
            if (has) labels.Add(kDistances);
            else labels.Remove(kDistances);
            AssetDatabase.SetLabels(clip, labels.ToArray());
            AssetDatabase.WriteImportSettingsIfDirty(AssetDatabase.GetAssetPath(clip));
        }

        /// <summary>
        /// Saves to <paramref name="path"/>; a clip already there keeps its identity, so everything that uses it gets the new pose, and
        /// its Animation Events. Null when the file can't be written.
        /// </summary>
        public static AnimationClip Save(AnimationClip clip, string path)
        {
            clip.name = Path.GetFileNameWithoutExtension(path);
            var there = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            var before = File.GetLastWriteTimeUtc(path);
            if (there == null)
            {
                try { AssetDatabase.CreateAsset(clip, path); }
                catch (UnityException e) { Debug.LogWarning("Pose Editor: " + e.Message); }
                // While Unity holds back imports, as when it closes several windows at once, the AssetDatabase doesn't know the file yet.
                if (EditorUtility.IsPersistent(clip) || File.GetLastWriteTimeUtc(path) != before) there = clip;
                else
                {
                    Object.DestroyImmediate(clip);
                    return null;
                }
            }
            else
            {
                bool closed = IsReadOnly(path);
                if (!closed)
                {
                    var events = AnimationUtility.GetAnimationEvents(there);
                    if (events.Length > 0) AnimationUtility.SetAnimationEvents(clip, events);
                    EditorUtility.CopySerialized(clip, there);
                    EditorUtility.SetDirty(there);
                }
                Object.DestroyImmediate(clip);
                if (closed) return null;
            }
            AssetDatabase.SaveAssetIfDirty(there);
            // Unity doesn't tell when it couldn't write, but then the clip still waits for it.
            return EditorUtility.IsDirty(there) && File.GetLastWriteTimeUtc(path) == before ? null : there;
        }
    }
}
