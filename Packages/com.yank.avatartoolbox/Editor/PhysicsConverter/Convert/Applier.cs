using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>Where a plan is carried out: in the scene with Undo, or in the copy of a file without.</summary>
    public interface IApplyTarget
    {
        /// <summary>Makes the copy first if there is to be one. Throws when it can't.</summary>
        CopyMap Begin();
        GameObject AddObject(Transform parent, string name);
        /// <summary>Null when Unity refuses.</summary>
        Component AddComponent(GameObject gameObject, Type type);
        /// <summary>Writes the changed fields into the object.</summary>
        void Commit(SerializedObject changed);
        void Remove(Component component);
        UnityEngine.Object CreateAsset(Type scriptableObject, string fileName);

        /// <summary>Saves a file and loads it again. Given the objects in use, returns the same ones as loaded, null for those that are gone. In a scene they stay as they are.</summary>
        IReadOnlyList<UnityEngine.Object> Save(IReadOnlyList<UnityEngine.Object> used);
        /// <summary>Puts everything back, and deletes the copy and the new assets.</summary>
        void Revert();
        /// <summary>Always called at the end, and never throws.</summary>
        void End();
    }

    public sealed class SceneTarget : IApplyTarget
    {
        public SceneTarget(PlanSession session) => throw new NotImplementedException();
        public CopyMap Begin() => throw new NotImplementedException();
        public GameObject AddObject(Transform parent, string name) => throw new NotImplementedException();
        public Component AddComponent(GameObject gameObject, Type type) => throw new NotImplementedException();
        public void Commit(SerializedObject changed) => throw new NotImplementedException();
        public void Remove(Component component) => throw new NotImplementedException();
        public UnityEngine.Object CreateAsset(Type scriptableObject, string fileName) => throw new NotImplementedException();
        public IReadOnlyList<UnityEngine.Object> Save(IReadOnlyList<UnityEngine.Object> used) => throw new NotImplementedException();
        public void Revert() => throw new NotImplementedException();
        public void End() => throw new NotImplementedException();
    }

    public sealed class AssetTarget : IApplyTarget
    {
        public AssetTarget(PlanSession session) => throw new NotImplementedException();
        public CopyMap Begin() => throw new NotImplementedException();
        public GameObject AddObject(Transform parent, string name) => throw new NotImplementedException();
        public Component AddComponent(GameObject gameObject, Type type) => throw new NotImplementedException();
        public void Commit(SerializedObject changed) => throw new NotImplementedException();
        public void Remove(Component component) => throw new NotImplementedException();
        public UnityEngine.Object CreateAsset(Type scriptableObject, string fileName) => throw new NotImplementedException();
        public IReadOnlyList<UnityEngine.Object> Save(IReadOnlyList<UnityEngine.Object> used) => throw new NotImplementedException();
        public void Revert() => throw new NotImplementedException();
        public void End() => throw new NotImplementedException();
    }

    /// <summary>Carries out a plan, reads back what it wrote, and puts everything back when that is not the same.</summary>
    public sealed class Applier
    {
        /// <param name="targets">Null = <see cref="AssetTarget"/> for files and <see cref="SceneTarget"/> for the rest.</param>
        public Applier(Func<PlanSession, IApplyTarget> targets = null) => throw new NotImplementedException();

        /// <param name="rebuild">Plans again with the items that are left after one failed, as <see cref="Planner.Build"/> with the same scan does.</param>
        public Report Apply(ConversionPlan plan, Func<ConversionRequest, ConversionPlan> rebuild) => throw new NotImplementedException();
    }
}
