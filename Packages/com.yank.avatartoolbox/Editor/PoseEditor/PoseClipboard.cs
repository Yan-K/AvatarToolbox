using System;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// A pose, or parts of one, in the system's clipboard: as text, so it outlives script reloads and goes to other characters
    /// and other projects. What is in there may come from anywhere and is checked before it is used.
    /// </summary>
    internal static class PoseClipboard
    {
        private const string kFormat = "YanK.PoseEditor.Pose";
        private const int kVersion = 1;

        [Serializable]
        private sealed class Content
        {
            public string format;
            public int version;
            /// <summary>The avatar it was copied from: the same one has the same extra bones.</summary>
            public string avatar;
            /// <summary>Always the whole pose: without all of it there is no telling where the hips are.</summary>
            public PoseData pose;
            /// <summary>What of it was copied.</summary>
            public PoseMask has;
        }

        /// <summary>Copies parts of the pose a character is in.</summary>
        public static void Copy(PoseActor actor, PoseMask parts) => EditorGUIUtility.systemCopyBuffer = Write(actor, parts);

        /// <summary>Whether a pose seems to be in there; quick enough for a menu.</summary>
        public static bool HasPose => IsPose(EditorGUIUtility.systemCopyBuffer);

        /// <summary>What was copied, for a character; null when there is no pose in the clipboard.</summary>
        public static PoseSource Read(PoseActor actor) => Read(EditorGUIUtility.systemCopyBuffer, actor);

        // ── The text ──

        internal static string Write(PoseActor actor, PoseMask parts)
        {
            var content = new Content { format = kFormat, version = kVersion, avatar = KeyOf(actor.Rig.Avatar), pose = actor.Pose.Clone(), has = new PoseMask() };
            content.has.Set(parts, 1f);
            // Extra bones that were chosen by themselves are part of it also when they aren't turned.
            if (parts.Extras == 0f)
                foreach (var link in actor.Rig.Links)
                    if (!link.IsHuman && parts.Extra(link.Path) != 0f && content.pose.IndexOf(link.Path) < 0) content.pose.SetExtra(link.Path, link.Rotation);
            return JsonUtility.ToJson(content);
        }

        private static bool IsPose(string text) => text != null && text.StartsWith("{\"format\":\"" + kFormat + "\"", StringComparison.Ordinal);

        internal static PoseSource Read(string text, PoseActor actor)
        {
            if (!IsPose(text)) return null;
            Content content;
            try { content = JsonUtility.FromJson<Content>(text); }
            catch (ArgumentException) { return null; }
            if (content == null || content.version != kVersion || content.has == null || !content.has.IsValid || content.has.IsEmpty || !IsPose(content.pose)) return null;
            string key = KeyOf(actor.Rig.Avatar);
            return new PoseSource(content.pose, content.has, path => key.Length > 0 && key == content.avatar) { Tag = new SourceTag { kind = SourceKind.Copied } };
        }

        private static bool IsPose(PoseData pose)
        {
            if (pose == null || pose.muscles == null || pose.muscles.Length != Humanoid.MuscleCount || pose.extras == null) return false;
            float sum = 0f;
            foreach (float value in pose.muscles) sum += Mathf.Abs(value);
            for (int i = 0; i < 3; i++) sum += Mathf.Abs(pose.bodyPosition[i]);
            foreach (var extra in pose.extras)
                if (string.IsNullOrEmpty(extra.path) || !IsTurn(extra.rotation)) return false;
            // Not a number, or infinite, as soon as one of them is; and nobody stands like this above it.
            return sum < 1e4f && IsTurn(pose.bodyRotation);
        }

        private static bool IsTurn(Quaternion q) => Mathf.Abs(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w - 1f) < 0.01f;

        private static string KeyOf(Avatar avatar) =>
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(avatar, out string guid, out long id) ? guid + ":" + id : string.Empty;
    }
}
