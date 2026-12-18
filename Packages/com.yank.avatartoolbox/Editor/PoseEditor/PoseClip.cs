using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YanK.PoseEditor
{
    /// <summary>Poses from clips and back. Reads a clip the way Idle Master does, so both show the same pose.</summary>
    internal static class PoseClip
    {
        private const float kFrameRate = 60f;
        private const string kQuaternion = "m_LocalRotation.", kEuler = "localEulerAnglesRaw.";

        private static AnimationClip s_counted;
        private static int s_countedAt, s_frames;

        /// <summary>The clip's frames after the first; 0 for a still pose, however long it is held.</summary>
        public static int Frames(AnimationClip clip)
        {
            if (clip == null || clip.length <= 0.0001f) return 0;
            int at = EditorUtility.GetDirtyCount(clip);
            if (clip == s_counted && at == s_countedAt) return s_frames;
            s_counted = clip;
            s_countedAt = at;
            return s_frames = IsStill(clip) ? 0 : Mathf.Max(1, Mathf.RoundToInt(clip.length * Rate(clip)));
        }

        private static bool IsStill(AnimationClip clip)
        {
            if (Mathf.RoundToInt(clip.length * Rate(clip)) <= 1) return true;
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                if (curve == null) continue;
                var keys = curve.keys;
                for (int i = 1; i < keys.Length; i++)
                    if (Mathf.Abs(keys[i].value - keys[0].value) > 1e-5f) return false;
            }
            foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                if (AnimationUtility.GetObjectReferenceCurve(clip, binding).Length > 1) return false;
            return true;
        }

        private static float Rate(AnimationClip clip) => clip.frameRate > 0f ? clip.frameRate : kFrameRate;

        /// <summary>A still pose in a file of its own: saving over it loses no animation.</summary>
        public static bool CanOverwrite(AnimationClip clip) =>
            clip != null && AssetDatabase.IsMainAsset(clip) && AssetDatabase.IsOpenForEdit(clip) && (clip.hideFlags & HideFlags.NotEditable) == 0
            && AssetDatabase.GetAssetPath(clip).EndsWith(".anim", StringComparison.OrdinalIgnoreCase) && Frames(clip) == 0;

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
            bool humanoid = false;
            var bones = new PoseMask();
            var turns = new Dictionary<string, Vector4>(StringComparer.Ordinal);
            var eulers = new Dictionary<string, Vector3>(StringComparer.Ordinal);

            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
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
                        if (found != null) Find(bones, link.Bone, binding.propertyName);
                        if (Axis(binding.propertyName, "m_LocalScale.") < 0) continue;
                    }
                    else if (link != null && !rig.Posed.Contains(link))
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
            foreach (var binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
            {
                var keys = AnimationUtility.GetObjectReferenceCurve(clip, binding);
                if (keys == null || keys.Length == 0) continue;
                Object reference = keys[0].value;
                foreach (var key in keys)
                    if (key.time <= time + 1e-5f) reference = key.value;
                kept.Add(new KeptCurve { path = binding.path, type = binding.type.AssemblyQualifiedName, property = binding.propertyName, isObject = true, reference = reference });
            }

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

        /// <summary>The pose as a one-frame clip. The rig's copy stands in it.</summary>
        public static AnimationClip Write(PoseData pose, List<KeptCurve> kept, PoseRig rig)
        {
            var bindings = new List<EditorCurveBinding>();
            var curves = new List<AnimationCurve>();
            void Add(EditorCurveBinding binding, float value)
            {
                bindings.Add(binding);
                curves.Add(new AnimationCurve(new Keyframe(0f, value, 0f, 0f), new Keyframe(1f / kFrameRate, value, 0f, 0f)));
            }
            void Animate(string property, float value) => Add(EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), property), value);

            for (int i = 0; i < 3; i++) Animate(Humanoid.RootProperties[i], pose.bodyPosition[i]);
            for (int i = 0; i < 4; i++) Animate(Humanoid.RootProperties[3 + i], pose.bodyRotation[i]);
            rig.Set(pose);
            var goals = rig.Goals(pose);
            if (goals != null)
                for (int g = 0; g < Humanoid.Goals.Length; g++)
                    for (int k = 0; k < 7; k++)
                        Animate(Humanoid.Goals[g] + (k < 3 ? "T." + "xyz"[k] : "Q." + "xyzw"[k - 3]), goals[g * 7 + k]);
            for (int m = 0; m < Humanoid.MuscleCount; m++) Animate(Humanoid.Property(m), pose.muscles[m]);
            foreach (var extra in pose.extras)
                for (int k = 0; k < 4; k++)
                    Add(EditorCurveBinding.FloatCurve(extra.path, typeof(Transform), kQuaternion + "xyzw"[k]), extra.rotation[k]);

            var objects = new List<KeyValuePair<EditorCurveBinding, Object>>();
            foreach (var curve in kept)
            {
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
            settings.loopTime = true;
            settings.keepOriginalOrientation = settings.keepOriginalPositionY = settings.keepOriginalPositionXZ = true;
            settings.loopBlendOrientation = settings.loopBlendPositionY = settings.loopBlendPositionXZ = true;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            return clip;
        }

        /// <summary>Saves to <paramref name="path"/>; a clip already there keeps its identity, so everything that uses it gets the new pose.</summary>
        public static AnimationClip Save(AnimationClip clip, string path)
        {
            clip.name = System.IO.Path.GetFileNameWithoutExtension(path);
            var there = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (there == null)
            {
                AssetDatabase.CreateAsset(clip, path);
                there = clip;
            }
            else
            {
                EditorUtility.CopySerialized(clip, there);
                Object.DestroyImmediate(clip);
                EditorUtility.SetDirty(there);
            }
            AssetDatabase.SaveAssetIfDirty(there);
            return there;
        }
    }
}
