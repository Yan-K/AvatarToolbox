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
            int at = extras.FindIndex(e => e.path == path);
            if (at >= 0) extras[at] = extra;
            else extras.Add(extra);
        }

        public void RemoveExtra(string path) => extras.RemoveAll(e => e.path == path);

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

    /// <summary>A hand or foot that stays where it is (in the avatar's space) while the rest of the body moves.</summary>
    [Serializable]
    internal struct Pin
    {
        public bool on;
        public Vector3 position;
        public Quaternion rotation;
    }
}
