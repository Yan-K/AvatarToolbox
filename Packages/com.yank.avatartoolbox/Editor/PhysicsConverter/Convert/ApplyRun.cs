using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>Carries out one session of a plan once. Either all of it is there afterwards, or nothing is.</summary>
    internal sealed class ApplyRun
    {
        public sealed class Entry
        {
            public readonly PlanItem Item;
            /// <summary>What came up while carrying it out.</summary>
            public readonly List<Issue> Issues = new List<Issue>();
            public readonly List<UnityEngine.Object> Created = new List<UnityEngine.Object>();
            public bool Failed;
            public Entry(PlanItem item) { Item = item; }
        }

        /// <summary>A field as it should be read back.</summary>
        private sealed class Write
        {
            public Entry By;
            public FieldValue Value;
            public UnityEngine.Object Reference;
            public bool Verify;
        }

        /// <summary>Something that only exists when another item has worked out.</summary>
        private sealed class NotMadeException : Exception
        {
            public NotMadeException(string what) : base(what + " has not been made") { }
        }

        private const string Enabled = "m_Enabled";
        private static readonly Regex kElement = new Regex(@"\[#(\d+)\]");

        private readonly PlanSession _session;
        private readonly RetireStep[] _steps;
        private readonly IApplyTarget _target;
        private CopyMap _map;

        private readonly Dictionary<int, UnityEngine.Object> _made = new Dictionary<int, UnityEngine.Object>();
        private readonly List<Component> _broughtAlong = new List<Component>();
        private readonly List<UnityEngine.Object> _assets = new List<UnityEngine.Object>();
        private readonly Dictionary<int, int> _elements = new Dictionary<int, int>();
        /// <summary>Elements of lists that this version does not have, so that nothing is written into them either.</summary>
        private readonly HashSet<int> _noElements = new HashSet<int>();
        /// <summary>The fields that this version of each type does not have, by the name of the type.</summary>
        private readonly Dictionary<string, List<string>> _skipped = new Dictionary<string, List<string>>();
        private readonly Dictionary<(UnityEngine.Object on, string path), int> _appended = new Dictionary<(UnityEngine.Object on, string path), int>();
        private Dictionary<(UnityEngine.Object on, string path), Write> _writes = new Dictionary<(UnityEngine.Object on, string path), Write>();
        private SerializedObject _open;

        /// <summary>What has to be the same in the saved file, for each original.</summary>
        private readonly List<(RetireStep step, UnityEngine.Object on, Func<UnityEngine.Object, bool> isDone)> _retired = new List<(RetireStep step, UnityEngine.Object on, Func<UnityEngine.Object, bool> isDone)>();
        private readonly HashSet<RetireStep> _kept = new HashSet<RetireStep>();

        /// <summary>In the order they are carried out, so what others need comes first.</summary>
        public readonly List<Entry> Entries;
        /// <summary>Why nothing of it works, whatever the items are; null = nothing like that.</summary>
        public Issue Broken { get; private set; }
        /// <summary>Also when it failed: those that could not be deleted again.</summary>
        public readonly List<string> NewFiles = new List<string>();
        /// <summary>What was left out because this version has no such field, one warning for each type.</summary>
        public IEnumerable<Issue> Skipped => _skipped.Select(s => TypeCheck.Skipped(s.Key, s.Value));

        public ApplyRun(ConversionPlan plan, int session, IApplyTarget target)
        {
            _session = plan.Sessions[session];
            _steps = plan.Retire.Where(s => s.Session == session).ToArray();
            _target = target;
            Entries = plan.Items.Where(i => i.Session == session && !i.Blocked).OrderBy(i => i.Id).Select(i => new Entry(i)).ToList();
        }

        private bool AnyFailed => Entries.Exists(e => e.Failed);

        /// <summary>False when anything failed; then everything is as it was before.</summary>
        public bool Go()
        {
            try
            {
                try
                {
                    _map = _target.Begin();
                    for (var phase = Phase.Objects; phase <= Phase.Finish; phase++)
                        foreach (var entry in Entries) CarryOut(entry, phase);
                    ReadBack();
                    if (!AnyFailed)
                    {
                        Retire();
                        Save();
                    }
                    if (!AnyFailed) return true;
                    SpreadFailures();
                }
                catch (Exception e) { Broken = IssueOf(e); }
                Revert();
                return false;
            }
            finally
            {
                _open?.Dispose();
                _open = null;
                _target.End();
            }
        }

        private void Revert()
        {
            NewFiles.Clear();
            try { _target.Revert(); }
            catch (FilesLeftException e) { NewFiles.AddRange(e.Paths); }
            catch (Exception e)
            {
                // Nothing else is tried on top of what is left now.
                var issue = IssueOf(e);
                Broken = Broken ?? issue;
            }
        }

        private static Issue IssueOf(Exception e)
        {
            if (e is TargetInvocationException && e.InnerException != null) e = e.InnerException;
            return e is IssueException known ? known.Issue : Scanner.Unexpected(e);
        }

        private static void Fail(Entry entry, Issue issue)
        {
            entry.Failed = true;
            Issue.Add(entry.Issues, issue);
        }

        private void SpreadFailures()
        {
            var of = Entries.ToDictionary(e => e.Item.Id);
            foreach (var entry in Entries)
                foreach (int id in entry.Item.Needs)
                    if (of.TryGetValue(id, out var need) && need.Failed)
                        foreach (var issue in need.Issues) Fail(entry, issue.Copy());
        }

        // ── New objects and fields ──

        private void CarryOut(Entry entry, Phase phase)
        {
            foreach (var operation in entry.Item.Operations)
            {
                if (operation.Phase != phase || entry.Failed) continue;
                try { Do(entry, operation); }
                catch (NotMadeException) when (AnyFailed) { } // Not its own fault, and all of this is undone anyway.
                catch (Exception e) { Stop(entry, e); }
            }
            if (entry.Failed) return;
            try { Flush(); }
            catch (Exception e) { Stop(entry, e); }
        }

        private void Stop(Entry entry, Exception e)
        {
            _open?.Dispose();
            _open = null;
            Fail(entry, IssueOf(e));
        }

        private void Do(Entry entry, Operation operation)
        {
            switch (operation)
            {
                case AddObject add:
                    Flush();
                    Add(entry, add);
                    break;
                case AddComponent add:
                    Flush();
                    Add(entry, add);
                    break;
                case CreateAsset create:
                    Flush();
                    var asset = _target.CreateAsset(create.Type, create.FileName);
                    if (!asset) throw new InvalidOperationException("Unity did not make " + create.FileName);
                    _assets.Add(asset);
                    Made(entry, create.NewId, asset);
                    break;
                case AppendElement append:
                    Append(entry, append);
                    break;
                case SetField set:
                    Set(entry, Writable(set.Component), PathOf(set.Path), set.Value, set.Optional, set.Verify);
                    break;
                case SetEnabled set:
                    var on = Writable(set.Component);
                    // One that has no switch is always on.
                    Set(entry, on, Enabled, FieldValue.Of(set.Enabled), set.Enabled, true);
                    break;
                case CallMethod call:
                    Flush();
                    Call(Writable(call.Component), call);
                    break;
                default: throw new NotSupportedException(operation.GetType().Name + " is only for the originals");
            }
        }

        private void Made(Entry entry, int id, UnityEngine.Object o)
        {
            _made.Add(id, o);
            entry.Created.Add(o);
        }

        private void Add(Entry entry, AddObject add)
        {
            var parent = (Transform)Writable(add.Parent.AsTransform);
            string name = ObjectNames.GetUniqueName(parent.Cast<Transform>().Select(t => t.name).ToArray(), add.Name);
            var added = _target.AddObject(parent, name);
            if (!added) throw new InvalidOperationException("Unity did not add " + name + " to " + parent.name);
            added.transform.localPosition = add.LocalPosition;
            added.transform.localRotation = add.LocalRotation;
            added.transform.localScale = add.LocalScale;
            Made(entry, add.NewId, added);
        }

        private void Add(Entry entry, AddComponent add)
        {
            var on = (GameObject)Writable(add.GameObject.AsGameObject);
            // Some components bring others along that they require. Adding one of those again would fail, or make a second one.
            var component = _broughtAlong.Find(c => c && c.gameObject == on && c.GetType() == add.Type);
            if (component)
            {
                _broughtAlong.Remove(component);
                foreach (var other in Entries) other.Created.Remove(component);
            }
            else
            {
                var before = on.GetComponents<Component>();
                component = _target.AddComponent(on, add.Type);
                if (!component) throw new InvalidOperationException("Unity did not add " + add.Type.Name + " to " + on.name);
                foreach (var other in on.GetComponents<Component>().Except(before))
                {
                    if (!other || other == component) continue;
                    _broughtAlong.Add(other);
                    entry.Created.Add(other);
                }
            }
            Applier.SeparateCurves(component);
            Made(entry, add.NewId, component);
        }

        private void Append(Entry entry, AppendElement append)
        {
            var on = Writable(append.Component);
            string path = PathOf(append.ArrayPath);
            var list = path != null ? Open(on).FindProperty(path) : null;
            if (list == null || !list.isArray)
            {
                if (path != null) Skip(on, path);
                _noElements.Add(append.ElementId);
                return;
            }
            int index = list.arraySize;
            list.arraySize = index + 1;
            _elements.Add(append.ElementId, index);
            _appended.TryGetValue((on, path), out int count);
            _appended[(on, path)] = count + 1;
            _writes[(on, path)] = new Write { By = entry, Value = FieldValue.Size(index + 1), Verify = true };
        }

        /// <summary>A field that this version does not have, or has with another type, is left out; one that is optional without a word.</summary>
        private void Set(Entry entry, UnityEngine.Object on, string path, FieldValue value, bool optional, bool verify)
        {
            if (path == null) return;
            var property = Open(on).FindProperty(path);
            if (property == null && optional) return;
            UnityEngine.Object reference = null;
            if (property != null && value.Kind == ValueKind.Reference && !value.Reference.IsNull)
            {
                reference = Resolve(value.Reference);
                if (!reference) throw new InvalidOperationException("What " + path + " points to is gone");
            }
            if (!FieldIO.Write(property, value, reference))
            {
                Skip(on, path);
                return;
            }
            _writes[(on, path)] = new Write { By = entry, Value = value, Reference = reference, Verify = verify };
        }

        private void Skip(UnityEngine.Object on, string path)
        {
            string type = on.GetType().Name;
            if (!_skipped.TryGetValue(type, out var paths)) _skipped.Add(type, paths = new List<string>());
            path = TypeCheck.Plain(path);
            if (!paths.Contains(path)) paths.Add(path);
        }

        private static void Call(UnityEngine.Object on, CallMethod call)
        {
            var method = on.GetType().GetMethod(call.Method, BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            if (method != null) method.Invoke(on, null);
            else if (!call.Optional) throw new MissingMethodException(on.GetType().Name, call.Method);
        }

        // Fields that are written one after the other go in together: some only make sense that way.
        private SerializedObject Open(UnityEngine.Object o)
        {
            if (_open != null && _open.targetObject == o) return _open;
            Flush();
            return _open = new SerializedObject(o);
        }

        private void Flush()
        {
            if (_open == null) return;
            using (var changed = _open)
            {
                _open = null;
                _target.Commit(changed);
            }
        }

        private UnityEngine.Object Resolve(ObjectRef reference)
        {
            UnityEngine.Object o;
            if (reference.NewId == 0) o = _map.Map(reference.Existing);
            else if (!_made.TryGetValue(reference.NewId, out o)) throw new NotMadeException(reference.ToString());
            if (!o || reference.As == ObjectRef.Part.Self) return o;
            var on = o is Component component ? component.gameObject : (GameObject)o;
            return reference.As == ObjectRef.Part.GameObject ? on : (UnityEngine.Object)on.transform;
        }

        /// <summary>Something to change. When working on a copy it must not be anything else than the copy.</summary>
        private UnityEngine.Object Writable(ObjectRef reference)
        {
            if (reference.NewId == 0 && _session.Copies && !_map.Covers(reference.Existing)) throw new InvalidOperationException(reference + " is not part of the copy");
            var o = Resolve(reference);
            return o ? o : throw new InvalidOperationException(reference + " is gone");
        }

        /// <summary>Null when it goes through an element that this version has no list for.</summary>
        private string PathOf(string path)
        {
            bool none = false;
            string found = kElement.Replace(path, match =>
            {
                int id = int.Parse(match.Groups[1].Value);
                if (_elements.TryGetValue(id, out int index)) return "[" + index + "]";
                none |= _noElements.Contains(id);
                return none ? match.Value : throw new NotMadeException("The element of " + path);
            });
            return none ? null : found;
        }

        // ── Reading back ──

        private void ReadBack()
        {
            foreach (var written in _writes.GroupBy(w => w.Key.on))
            {
                var fields = written.Key ? new SerializedObject(written.Key) : null;
                using (fields)
                    foreach (var write in written)
                    {
                        if (write.Value.By.Failed || !write.Value.Verify) continue;
                        var property = fields?.FindProperty(write.Key.path);
                        if (FieldIO.Same(property, write.Value.Value, write.Value.Reference)) continue;
                        string wrote = write.Value.Value.Kind != ValueKind.Reference ? write.Value.Value.ToString() : write.Value.Reference ? write.Value.Reference.name : "None";
                        string read = property != null ? FieldIO.Read(property).ToString() : "None";
                        Fail(write.Value.By, new Issue(IssueLevel.Error, "ypcReadBack", "{0}: wrote {1}, read {2}", write.Key.path, wrote, read));
                    }
            }
        }

        // ── Originals ──

        /// <summary>Everything new is there and works. An original that stays is worth a warning, but no reason to take it all back.</summary>
        private void Retire()
        {
            var removals = from step in _steps
                           from operation in step.Operations.OfType<RemoveElement>()
                           group (step, operation) by (operation.Component, operation.ArrayPath);
            foreach (var list in removals.ToList())
                if (!Try(() => RemoveElements(list.Key.Component, list.Key.ArrayPath, list.Select(r => r.operation).ToList(), list.Select(r => r.step).ToList())))
                    foreach (var (step, _) in list) Keep(step);

            foreach (var step in _steps)
                foreach (var operation in step.Operations)
                    if (!(operation is RemoveElement) && !(operation is RemoveComponent) && !_kept.Contains(step) && !Try(() => ChangeOriginal(step, operation))) Keep(step);
            foreach (var step in _steps)
                foreach (var operation in step.Operations.OfType<RemoveComponent>())
                {
                    if (!_kept.Contains(step) && Try(() => Remove(step, (Component)Writable(operation.Component)))) continue;
                    Keep(step);
                    // Another component may require it. It must not do its work along with the new one, though.
                    Try(() => TurnOff(Writable(operation.Component)));
                }
        }

        private static bool Try(Func<bool> action)
        {
            try { return action(); }
            catch (Exception e)
            {
                Debug.LogException(e);
                return false;
            }
        }

        private void Keep(RetireStep step)
        {
            if (!_kept.Add(step)) return;
            foreach (var entry in Entries.Where(e => step.Items.Contains(e.Item.Id)))
                Issue.Add(entry.Issues, new Issue(IssueLevel.Warning, "ypcOriginalKept", "The original component could not be turned off or removed"));
        }

        /// <summary>All of one list at once, from the end, because every removal moves what comes after it.</summary>
        private bool RemoveElements(ObjectRef component, string path, List<RemoveElement> operations, List<RetireStep> steps)
        {
            var on = Writable(component);
            var indices = operations.Select(o => o.Index).Distinct().OrderByDescending(i => i).ToArray();
            int count = operations[0].Count;
            using (var before = new SerializedObject(on))
            using (var changed = new SerializedObject(on))
            {
                var list = changed.FindProperty(path);
                if (list == null || !list.isArray) return false;
                _appended.TryGetValue((on, path), out int added);
                if (list.arraySize - added != count || operations.Exists(o => o.Count != count) || indices[0] >= count) return false;
                int size = list.arraySize - indices.Length;

                foreach (int index in indices)
                {
                    int left = list.arraySize - 1;
                    list.DeleteArrayElementAtIndex(index);
                    // An element that refers to an object may only be emptied the first time.
                    if (list.arraySize > left) list.DeleteArrayElementAtIndex(index);
                    if (list.arraySize != left) return false;
                }
                _target.Commit(changed);
                MoveWrites(on, path, indices);

                using (var after = new SerializedObject(on))
                {
                    SerializedProperty old = before.FindProperty(path), now = after.FindProperty(path);
                    if (now.arraySize != size) return false;
                    for (int from = 0, to = 0; from < old.arraySize; from++)
                        if (Array.IndexOf(indices, from) < 0 && !SerializedProperty.DataEquals(old.GetArrayElementAtIndex(from), now.GetArrayElementAtIndex(to++))) return false;
                }
                foreach (var step in steps) _retired.Add((step, on, o => SizeOf(o, path) == size));
                return true;
            }
        }

        private static int SizeOf(UnityEngine.Object on, string path)
        {
            using (var fields = new SerializedObject(on)) return fields.FindProperty(path)?.arraySize ?? -1;
        }

        /// <summary>New elements come after the old ones, so they have moved as well.</summary>
        private void MoveWrites(UnityEngine.Object on, string path, int[] removed)
        {
            string elements = path + ".Array.data[";
            var moved = new Dictionary<(UnityEngine.Object on, string path), Write>();
            foreach (var write in _writes)
            {
                string at = write.Key.path;
                if (write.Key.on == on && at == path)
                    write.Value.Value = FieldValue.Size(write.Value.Value.Int - removed.Length);
                else if (write.Key.on == on && at.StartsWith(elements, StringComparison.Ordinal))
                {
                    int end = at.IndexOf(']', elements.Length), index = int.Parse(at.Substring(elements.Length, end - elements.Length));
                    if (Array.IndexOf(removed, index) >= 0) continue;
                    at = elements + (index - removed.Count(r => r < index)) + at.Substring(end);
                }
                moved.Add((write.Key.on, at), write.Value);
            }
            _writes = moved;
        }

        private bool ChangeOriginal(RetireStep step, Operation operation)
        {
            string path;
            FieldValue value;
            ObjectRef component;
            if (operation is SetEnabled set) (component, path, value) = (set.Component, Enabled, FieldValue.Of(set.Enabled));
            else if (operation is SetField field) (component, path, value) = (field.Component, field.Path, field.Value);
            else throw new NotSupportedException(operation.GetType().Name + " is not for the originals");

            var on = Writable(component);
            var reference = value.Kind == ValueKind.Reference ? Resolve(value.Reference) : null;
            using (var changed = new SerializedObject(on))
            {
                if (!FieldIO.Write(changed.FindProperty(path), value, reference)) return false;
                _target.Commit(changed);
            }
            bool IsDone(UnityEngine.Object o)
            {
                using (var fields = new SerializedObject(o)) return FieldIO.Same(fields.FindProperty(path), value, reference);
            }
            // References are to other objects once the file has been loaded again.
            if (value.Kind != ValueKind.Reference) _retired.Add((step, on, IsDone));
            return IsDone(on);
        }

        private bool TurnOff(UnityEngine.Object on)
        {
            using (var changed = new SerializedObject(on))
            {
                if (!FieldIO.Write(changed.FindProperty(Enabled), FieldValue.Of(false), null)) return false;
                _target.Commit(changed);
                return true;
            }
        }

        private bool Remove(RetireStep step, Component component)
        {
            var on = component.gameObject;
            var type = component.GetType();
            int Count(UnityEngine.Object o) => ((GameObject)o).GetComponents<Component>().Count(c => c && c.GetType() == type);
            _target.Remove(component);
            if (component) return false;
            // Another one of the type may still have to go.
            _retired.Add((step, on, o => Count(o) <= _left[(on, type)]));
            _left[(on, type)] = Count(on);
            return true;
        }

        private readonly Dictionary<(GameObject on, Type type), int> _left = new Dictionary<(GameObject on, Type type), int>();

        // ── Saving ──

        private void Save()
        {
            var places = new Dictionary<UnityEngine.Object, int>();
            var used = new List<UnityEngine.Object>();
            void Use(UnityEngine.Object o)
            {
                if (ReferenceEquals(o, null) || places.ContainsKey(o)) return;
                places.Add(o, used.Count);
                used.Add(o);
            }
            foreach (var root in _session.Roots) Use(_map.Map(root.Root));
            foreach (var entry in Entries) entry.Created.ForEach(Use);
            foreach (var write in _writes)
            {
                Use(write.Key.on);
                Use(write.Value.Reference);
            }
            foreach (var retired in _retired) Use(retired.on);

            var saved = _target.Save(used);
            UnityEngine.Object Now(UnityEngine.Object o) => ReferenceEquals(o, null) ? null : saved[places[o]];
            var copy = _session.IsAsset ? Now(_map.Map(_session.Roots[0].Root)) : null;
            foreach (var entry in Entries)
                for (int i = 0; i < entry.Created.Count; i++) entry.Created[i] = Now(entry.Created[i]);

            // In a scene everything is still the same object that has been checked already.
            if (!ReferenceEquals(saved, used))
            {
                var writes = new Dictionary<(UnityEngine.Object on, string path), Write>();
                foreach (var write in _writes)
                {
                    var on = Now(write.Key.on);
                    var reference = Now(write.Value.Reference);
                    // Without this the field would be expected to be empty.
                    if (!ReferenceEquals(write.Value.Reference, null) && !reference)
                        Fail(write.Value.By, new Issue(IssueLevel.Error, "ypcReadBack", "{0}: wrote {1}, read {2}", write.Key.path, write.Value.Value.ToString(), "None"));
                    write.Value.Reference = reference;
                    if (!on) Fail(write.Value.By, new Issue(IssueLevel.Error, "ypcUnexpected", "{0}", "The new component was not saved"));
                    else writes[(on, write.Key.path)] = write.Value;
                }
                _writes = writes;
                ReadBack();
                foreach (var (step, on, isDone) in _retired)
                    if (!Try(() => isDone(Now(on)))) Keep(step);
            }
            if (copy) NewFiles.Add(AssetDatabase.GetAssetPath(copy));
            foreach (var asset in _assets) NewFiles.Add(AssetDatabase.GetAssetPath(asset));
        }

        /// <summary>What an item has added, together with what it shares with others.</summary>
        public List<UnityEngine.Object> CreatedFor(Entry entry)
        {
            var of = Entries.ToDictionary(e => e.Item.Id);
            var seen = new HashSet<int>();
            var created = new List<UnityEngine.Object>();
            void Take(Entry from)
            {
                if (!seen.Add(from.Item.Id)) return;
                created.AddRange(from.Created.Where(o => o));
                foreach (int id in from.Item.Needs)
                    if (of.TryGetValue(id, out var need)) Take(need);
            }
            Take(entry);
            return created;
        }
    }
}
