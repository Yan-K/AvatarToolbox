using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>The order in which a plan is carried out: one phase of all items before the next.</summary>
    public enum Phase
    {
        /// <summary>Add objects and assets.</summary>
        Objects = 0,
        /// <summary>Add colliders and write their fields.</summary>
        Colliders = 1,
        /// <summary>Add chains and constraints and write their fields.</summary>
        Components = 2,
        /// <summary>Write references to new objects, and add to lists.</summary>
        Links = 3,
        /// <summary>Fields that must come last, and methods to call.</summary>
        Finish = 4,
        /// <summary>Turn off or remove the originals.</summary>
        Retire = 5,
    }

    public abstract class Operation { public Phase Phase; }

    /// <summary>What an added object is for. A holder only carries a component.</summary>
    public enum HelperKind { None, Collider, EndBone, Holder }

    public sealed class AddObject : Operation
    {
        public int NewId;
        /// <summary>Never null.</summary>
        public ObjectRef Parent;
        public string Name;
        public Vector3 LocalPosition;
        public Quaternion LocalRotation = Quaternion.identity;
        public Vector3 LocalScale = Vector3.one;
        public HelperKind Helper;
    }

    public sealed class AddComponent : Operation
    {
        public int NewId;
        public ObjectRef GameObject;
        /// <summary>From the right assembly already.</summary>
        public Type Type;
    }

    /// <summary>Makes a ScriptableObject file.</summary>
    public sealed class CreateAsset : Operation
    {
        public int NewId;
        public Type Type;
        /// <summary>Without folder and extension.</summary>
        public string FileName;
    }

    /// <summary>Adds one element to the end of a list.</summary>
    public sealed class AppendElement : Operation
    {
        public int ElementId;
        public ObjectRef Component;
        public string ArrayPath;
    }

    /// <summary>Takes one element out of a list of an original component.</summary>
    public sealed class RemoveElement : Operation
    {
        public ObjectRef Component;
        public string ArrayPath;
        /// <summary>As it was before the conversion, whatever else is removed.</summary>
        public int Index;
        /// <summary>The size of the list when this was planned. If it is another by then, nothing is removed.</summary>
        public int Count;
    }

    public sealed class SetField : Operation
    {
        public ObjectRef Component;
        /// <summary>Serialized path; may go through an element that <see cref="ElementRef.At"/> stands for.</summary>
        public string Path;
        public FieldValue Value;
        /// <summary>Left out without an error when this version of the target doesn't have the field.</summary>
        public bool Optional;
        /// <summary>False when the component changes it by itself afterwards, so that reading it back says nothing.</summary>
        public bool Verify = true;
    }

    public sealed class SetEnabled : Operation
    {
        public ObjectRef Component;
        public bool Enabled;
    }

    public sealed class RemoveComponent : Operation { public ObjectRef Component; }

    public sealed class CallMethod : Operation
    {
        public ObjectRef Component;
        /// <summary>A public method of the component, without parameters.</summary>
        public string Method;
        /// <summary>Left out without an error when there is no such method.</summary>
        public bool Optional = true;
    }

    /// <summary>An element that <see cref="AppendElement"/> adds. Its index is known only when the plan is carried out.</summary>
    public readonly struct ElementRef
    {
        internal const string Mark = "[#";

        public readonly int Id;
        public readonly string ArrayPath;

        public ElementRef(int id, string arrayPath) { Id = id; ArrayPath = arrayPath; }

        /// <summary>The path of the element, or of a field in it, with its number in place of the index.</summary>
        public string At(string child = null) => ArrayPath + ".Array.data" + Mark + Id + "]" + (string.IsNullOrEmpty(child) ? string.Empty : "." + child);
    }

    /// <summary>
    /// Hands out the numbers of new objects and elements, and knows who makes each of them and when. One for all
    /// <see cref="OpWriter"/>s of a plan.
    /// </summary>
    public sealed class PlanIds
    {
        private readonly Dictionary<int, (Phase phase, List<Operation> owner)> _made = new Dictionary<int, (Phase phase, List<Operation> owner)>();
        private int _elements;

        internal int Next(Phase phase, List<Operation> owner)
        {
            int id = _made.Count + 1;
            _made.Add(id, (phase, owner));
            return id;
        }

        internal int NextElement() => ++_elements;

        /// <summary>The operation that makes a new object; null when the plan doesn't have it any more.</summary>
        internal Operation MadeBy(int id) => _made.TryGetValue(id, out var made) ? made.owner.Find(o => Makes(o, id)) : null;

        private static bool Makes(Operation operation, int id) =>
            operation is AddObject added && added.NewId == id || operation is AddComponent component && component.NewId == id || operation is CreateAsset asset && asset.NewId == id;

        // Items are carried out one after the other within a phase, so what another item makes may not be there before the next one.
        internal Phase WriteFrom(int id, List<Operation> writer) => _made.TryGetValue(id, out var made) && ReferenceEquals(made.owner, writer) ? made.phase : Phase.Links;
    }

    /// <summary>The only way for an adapter to change anything: each call adds an operation to the plan.</summary>
    public sealed class OpWriter
    {
        private readonly List<Operation> _operations;
        private readonly PlanIds _ids;
        private readonly Phase _components;

        /// <param name="operations">Where the operations go.</param>
        /// <param name="components">When new components are added: Colliders or Components; or Retire, for a writer that takes care of the originals.</param>
        public OpWriter(List<Operation> operations, PlanIds ids, Phase components = Phase.Components)
        {
            _operations = operations;
            _ids = ids;
            _components = components;
        }

        /// <summary>Adds a child at the end. Use <see cref="ObjectRef.AsTransform"/> of the result for fields that take a Transform.</summary>
        public ObjectRef AddObject(ObjectRef parent, string name, Vector3 localPosition, Quaternion localRotation, Vector3 localScale, HelperKind helper)
        {
            Need(parent, nameof(parent));
            int id = NewId(Phase.Objects);
            Add(Phase.Objects, new AddObject { NewId = id, Parent = parent, Name = name, LocalPosition = localPosition, LocalRotation = localRotation, LocalScale = localScale, Helper = helper });
            return ObjectRef.New(id);
        }

        public ObjectRef AddComponent(ObjectRef gameObject, Type type)
        {
            Need(gameObject, nameof(gameObject));
            if (type == null) throw new ArgumentNullException(nameof(type));
            int id = NewId(_components);
            Add(_components, new AddComponent { NewId = id, GameObject = gameObject, Type = type });
            return ObjectRef.New(id);
        }

        public ObjectRef CreateAsset(Type scriptableObject, string fileName)
        {
            if (scriptableObject == null) throw new ArgumentNullException(nameof(scriptableObject));
            int id = NewId(Phase.Objects);
            Add(Phase.Objects, new CreateAsset { NewId = id, Type = scriptableObject, FileName = fileName });
            return ObjectRef.New(id);
        }

        /// <summary>Adds an element to a list. Unity fills it with a copy of the one before it, so write every field of it, and the sizes of the lists inside it.</summary>
        public ElementRef Append(ObjectRef component, string arrayPath)
        {
            Need(component, nameof(component));
            int id = _ids.NextElement();
            Add(OwnPhase(Phase.Links), new AppendElement { ElementId = id, Component = component, ArrayPath = arrayPath });
            return new ElementRef(id, arrayPath);
        }

        /// <summary><paramref name="phase"/> is only for a field that must be written last.</summary>
        public void Set(ObjectRef component, string path, FieldValue value, bool optional = false, bool verify = true, Phase? phase = null)
        {
            Need(component, nameof(component));
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("There is no path.", nameof(path));
            if (value.Kind == ValueKind.None) throw new ArgumentException("There is no value for " + path + ".", nameof(value));

            bool late = value.Reference.NewId != 0 || path.Contains(ElementRef.Mark);
            Add(phase ?? OwnPhase(late ? Phase.Links : _ids.WriteFrom(component.NewId, _operations)),
                new SetField { Component = component, Path = path, Value = value, Optional = optional, Verify = verify });
        }

        /// <summary>Writes the size of a list and then every element. Only for a list that is replaced as a whole.</summary>
        public void SetArray(ObjectRef component, string arrayPath, IReadOnlyList<FieldValue> items, bool optional = false)
        {
            Set(component, arrayPath, FieldValue.Size(items.Count), optional);
            for (int i = 0; i < items.Count; i++) Set(component, arrayPath + ".Array.data[" + i + "]", items[i], optional);
        }

        /// <summary>For a new component at any time; for one that was there before only while retiring.</summary>
        public void SetEnabled(ObjectRef component, bool enabled)
        {
            Need(component, nameof(component));
            if (component.NewId == 0) OnlyToRetire();
            Add(OwnPhase(_ids.WriteFrom(component.NewId, _operations)), new SetEnabled { Component = component, Enabled = enabled });
        }

        /// <summary>Only while retiring.</summary>
        public void Remove(ObjectRef component)
        {
            Need(component, nameof(component));
            OnlyToRetire();
            Add(Phase.Retire, new RemoveComponent { Component = component });
        }

        /// <summary>Only while retiring. <paramref name="index"/> is the one before the conversion, in whatever order the elements are removed.</summary>
        public void RemoveElement(ObjectRef component, string arrayPath, int index)
        {
            Need(component, nameof(component));
            OnlyToRetire();
            int count;
            using (var now = new SerializedObject(component.Existing))
                count = now.FindProperty(arrayPath)?.arraySize ?? throw new ArgumentException(component + " has no list " + arrayPath + ".", nameof(arrayPath));
            if (index < 0 || index >= count) throw new ArgumentOutOfRangeException(nameof(index));
            Add(Phase.Retire, new RemoveElement { Component = component, ArrayPath = arrayPath, Index = index, Count = count });
        }

        public void Call(ObjectRef component, string method, bool optional = true)
        {
            Need(component, nameof(component));
            Add(Phase.Finish, new CallMethod { Component = component, Method = method, Optional = optional });
        }

        private int NewId(Phase phase) => _ids.Next(phase, _operations);

        private Phase OwnPhase(Phase phase) => _components == Phase.Retire ? Phase.Retire : phase;

        private void Add(Phase phase, Operation operation)
        {
            operation.Phase = phase;
            _operations.Add(operation);
        }

        private void OnlyToRetire()
        {
            if (_components != Phase.Retire) throw new InvalidOperationException("An original can only be changed while retiring it.");
        }

        private static void Need(ObjectRef reference, string name)
        {
            if (reference.IsNull) throw new ArgumentException("There is no object.", name);
        }
    }
}
