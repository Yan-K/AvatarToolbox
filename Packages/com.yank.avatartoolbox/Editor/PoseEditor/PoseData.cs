using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YanK.PoseEditor
{
    /// <summary>
    /// A humanoid pose the way clips hold it: muscles and the body frame (RootT, RootQ), plus the turned bones that are no
    /// humanoid ones (hair, ears, tail), by path.
    /// </summary>
    [Serializable]
    internal sealed class PoseData
    {
        [Serializable]
        public struct Extra
        {
            public string path;
            public Quaternion rotation;
        }

        public float[] muscles = new float[Humanoid.MuscleCount];
        public Vector3 bodyPosition;
        public Quaternion bodyRotation = Quaternion.identity;
        public List<Extra> extras = new List<Extra>();

        public void CopyFrom(PoseData other)
        {
            Array.Copy(other.muscles, muscles, muscles.Length);
            bodyPosition = other.bodyPosition;
            bodyRotation = other.bodyRotation;
            extras.Clear();
            extras.AddRange(other.extras);
        }

        public PoseData Clone()
        {
            var copy = new PoseData();
            copy.CopyFrom(this);
            return copy;
        }

        public void SetExtra(string path, Quaternion rotation)
        {
            var extra = new Extra { path = path, rotation = rotation };
            int at = IndexOf(path);
            if (at >= 0) extras[at] = extra;
            else extras.Add(extra);
        }

        public void RemoveExtra(string path)
        {
            int at = IndexOf(path);
            if (at >= 0) extras.RemoveAt(at);
        }

        /// <summary>Where an extra bone is in <see cref="extras"/>, or −1 when it isn't turned.</summary>
        public int IndexOf(string path)
        {
            for (int i = 0; i < extras.Count; i++)
                if (extras[i].path == path) return i;
            return -1;
        }

        /// <summary>Left ↔ right across the avatar's middle. The extra bones are the rig's to mirror (<see cref="PoseRig.MirrorExtras"/>).</summary>
        public void Mirror()
        {
            var from = (float[])muscles.Clone();
            for (int m = 0; m < muscles.Length; m++)
            {
                int partner = Humanoid.Partner(m);
                muscles[m] = partner >= 0 ? from[partner] : Humanoid.IsSideways(m) ? -from[m] : from[m];
            }
            bodyPosition.x = -bodyPosition.x;
            bodyRotation = MirrorRotation(bodyRotation);
        }

        public static Quaternion MirrorRotation(Quaternion q) => new Quaternion(q.x, -q.y, -q.z, q.w);
    }

    /// <summary>A curve of the source clip that is no part of the pose (expressions, toggles, …), held at the pose's moment.</summary>
    [Serializable]
    internal struct KeptCurve
    {
        public string path, type, property;
        public bool isObject, isDiscrete;
        public float value;
        public Object reference;

        private const string kShape = "blendShape.";
        public string Shape => !isObject && property.StartsWith(kShape, StringComparison.Ordinal) ? property.Substring(kShape.Length) : null;
    }

    /// <summary>
    /// A hand or foot that stays where it is while the rest of the body moves: at a point of the avatar's space, or on a bone
    /// of a character, its own or another one, with which it then goes.
    /// </summary>
    [Serializable]
    internal struct Pin
    {
        public bool on;
        /// <summary>In the avatar's space. On a bone: where that had it the last time; <see cref="PoseActor.PinOf"/> tells where it is now.</summary>
        public Vector3 position;
        public Quaternion rotation;
        /// <summary>On a bone of the character <see cref="actor"/>: the humanoid one, or with LastBone the one at <see cref="path"/>.</summary>
        public bool held;
        public int actor;
        public HumanBodyBones bone;
        public string path;
        /// <summary>From that bone, in metres of its avatar's space.</summary>
        public Vector3 localPosition;
        public Quaternion localRotation;

        /// <summary>The same pin, let go of the bone: it stays where it was last.</summary>
        public Pin Free() => new Pin { on = on, position = position, rotation = rotation };
    }
}
