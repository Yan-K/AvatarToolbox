using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // MagicaCloth2 has no list of exclusions. Without marks it moves everything under a root: clothes, effects and the objects this
    // tool adds. The marks are kept by position, and at the start every object takes the one of the nearest.
    public sealed partial class MagicaCloth2Adapter
    {
        private enum Mark { Invalid, Fixed, Move }

        private const int kInvalid = 0, kFixed = 1, kMove = 2, kNoCollision = 0x10;
        // In the space of the component. Closer than this, marks can't be told apart.
        private const float kSamePlace = 1e-5f;

        // PlannedChains has the component, but not where it goes.
        private readonly ConditionalWeakTable<Chain, Transform> _places = new ConditionalWeakTable<Chain, Transform>();

        /// <summary>What a component has stored about the bones under its roots.</summary>
        private sealed class Marks
        {
            private Matrix4x4 _toLocal;
            /// <summary>Null when the user has marked nothing: then roots are fixed and all the rest moves.</summary>
            private Vector3[] _positions;
            private int[] _values;
            private float _reach;

            public static Marks Read(Fields fields, Transform own) => Read(fields.Peek, own);

            public static Marks Read(Func<string, FieldValue> read, Transform own)
            {
                var marks = new Marks { _toLocal = own.worldToLocalMatrix };
                int count = read(Selection + "positions").Int;
                if (count == 0 || count != read(Selection + "attributes").Int || !read(Selection + "userEdit").Bool) return marks;
                marks._positions = new Vector3[count];
                marks._values = new int[count];
                for (int i = 0; i < count; i++)
                {
                    marks._positions[i] = read(Element("positions", i)).Vector3;
                    marks._values[i] = read(Element("attributes", i) + ".Value").Int;
                }
                marks._reach = Mathf.Max(read(Selection + "maxConnectionDistance").Float, kSamePlace);
                return marks;
            }

            public int ValueOf(Transform t, bool isRoot)
            {
                if (_positions == null) return isRoot ? kFixed : kMove;
                var at = _toLocal.MultiplyPoint3x4(t.position);
                float nearest = float.MaxValue;
                int value = kInvalid;
                for (int i = 0; i < _positions.Length; i++)
                {
                    float distance = (_positions[i] - at).sqrMagnitude;
                    if (distance < nearest) (nearest, value) = (distance, _values[i]);
                }
                return nearest <= _reach * _reach ? value : kInvalid;
            }

            public Mark Of(Transform t, bool isRoot)
            {
                int value = ValueOf(t, isRoot);
                return (value & kFixed) != 0 ? Mark.Fixed : (value & kMove) != 0 ? Mark.Move : Mark.Invalid;
            }

            public bool Collides(Transform t) => _positions == null || !t || (ValueOf(t, false) & kNoCollision) == 0;
        }

        private static string Element(string list, int index) => Selection + list + ".Array.data[" + index + "]";

        /// <summary>An object under a root, or one that will be there.</summary>
        private struct Spot
        {
            public Vector3 Position;
            public int Mark;
            /// <summary>For the user: the object, or the name of a new one.</summary>
            public object Who;
        }

        public void PlanExclusions(PlannedChains chains, IReadOnlyList<ObjectRef> helpers, PlanContext context)
        {
            var added = helpers.Select(h => new Spot { Position = context.PositionOf(h), Mark = kInvalid, Who = ChainWalk.ColliderName });
            if (chains.Component.NewId == 0) MarkExisting(chains.Component, added, context);
            else MarkNew(chains, added, context);
        }

        private void MarkNew(PlannedChains chains, IEnumerable<Spot> added, PlanContext context)
        {
            if (!_places.TryGetValue(chains.Chains[0], out var place)) throw new InvalidOperationException("These chains are not from this adapter.");
            var toLocal = place.worldToLocalMatrix;
            var spots = new List<Spot>();
            float reach = 0f;
            void Add(Vector3 position, Vector3? parent, int mark, object who)
            {
                var at = toLocal.MultiplyPoint3x4(position);
                if (parent.HasValue) reach = Mathf.Max(reach, Vector3.Distance(at, toLocal.MultiplyPoint3x4(parent.Value)));
                spots.Add(new Spot { Position = at, Mark = mark, Who = who });
            }

            bool collides = chains.Chains.Any(c => c.Bones.Exists(b => b.Radius > 0f));
            int MarkOf(BoneSample bone) => collides && bone.Radius <= 0f ? kMove | kNoCollision : kMove;
            foreach (var chain in chains.Chains)
            {
                var bones = chain.Bones.Where(b => b.Bone).ToDictionary(b => b.Bone);
                foreach (var t in chain.Root.GetComponentsInChildren<Transform>(true))
                    Add(t.position, t != chain.Root ? t.parent.position : (Vector3?)null, t == chain.Root ? kFixed : bones.TryGetValue(t, out var bone) ? MarkOf(bone) : kInvalid, t.gameObject);
                foreach (var end in chain.Bones)
                    if (!end.Bone) Add(end.Position, chain.Bones[end.Parent].Position, MarkOf(end), ChainWalk.EndName);
            }
            foreach (var spot in added.Concat(OnExcluded(chains, context))) Add(spot.Position, null, spot.Mark, spot.Who);

            // What would come out without any marks needs none.
            if (spots.TrueForAll(s => s.Mark == kFixed || s.Mark == kMove)) return;
            WriteMarks(chains.Component, spots, reach, context);
        }

        /// <summary>New objects on bones that this component leaves out. The planner only tells about those on the bones of the chains.</summary>
        private IEnumerable<Spot> OnExcluded(PlannedChains chains, PlanContext context)
        {
            if (!context.Options.ConvertColliders) yield break;
            var bones = new HashSet<Transform>(chains.Chains.SelectMany(c => c.Bones).Select(b => b.Bone).Where(b => b));
            foreach (var collider in context.Items.Select(i => i.Model).OfType<ChainSet>().SelectMany(s => s.Colliders).Distinct())
                if (!collider.Inside && !bones.Contains(collider.Bone) && chains.Chains.Any(c => collider.Bone.IsChildOf(c.Root)) && context.CanWrite(collider.Bone))
                {
                    var fitted = Fit(collider, context);
                    if (fitted != null && fitted.OwnObject) yield return new Spot { Position = fitted.Position, Mark = kInvalid, Who = ChainWalk.ColliderName };
                }
        }

        /// <summary>
        /// For a component that is not converted and now gets more objects under its bones. The editor keeps what it has worked out
        /// about the bones and would not look at new ones, so that has to go, and the marks with it: all of them are written anew.
        /// </summary>
        private static void MarkExisting(ObjectRef component, IEnumerable<Spot> added, PlanContext context)
        {
            var own = ((Component)component.Existing).transform;
            var toLocal = own.worldToLocalMatrix;
            var spots = new List<Spot>();
            float reach = 0f;
            using (var fields = new SerializedObject(component.Existing))
            {
                FieldValue Read(string path)
                {
                    var property = fields.FindProperty(path);
                    return property != null ? FieldIO.Read(property) : default;
                }
                if (Read(PreBuilt).Bool)
                {
                    context.Report(On(own.gameObject, PreBuild()));
                    return;
                }

                var marks = Marks.Read(Read, own);
                var roots = new HashSet<Transform>();
                for (int i = 0, count = Read(Data + "rootBones").Int; i < count; i++)
                    if (Read(Data + "rootBones.Array.data[" + i + "]").Reference.Existing is Transform root && root) roots.Add(root);
                foreach (var t in roots.SelectMany(r => r.GetComponentsInChildren<Transform>(true)).Distinct())
                {
                    bool isRoot = roots.Contains(t);
                    var at = toLocal.MultiplyPoint3x4(t.position);
                    if (!isRoot) reach = Mathf.Max(reach, Vector3.Distance(at, toLocal.MultiplyPoint3x4(t.parent.position)));
                    spots.Add(new Spot { Position = at, Mark = marks.ValueOf(t, isRoot), Who = t.gameObject });
                }
            }
            foreach (var spot in added) spots.Add(new Spot { Position = toLocal.MultiplyPoint3x4(spot.Position), Mark = spot.Mark, Who = spot.Who });

            foreach (string hash in new[] { "initVersion", "localHash", "globalHash" }) context.Ops.Set(component, Init + hash, FieldValue.Of(0));
            context.Ops.Set(component, Init + "clothSetupDataList", FieldValue.Size(0));
            WriteMarks(component, spots, reach, context);
        }

        private static void WriteMarks(ObjectRef component, List<Spot> spots, float reach, PlanContext context)
        {
            WarnOfSamePlace(spots, context);
            context.Ops.SetArray(component, Selection + "positions", spots.ConvertAll(s => FieldValue.Of(s.Position)));
            context.Ops.Set(component, Selection + "attributes", FieldValue.Size(spots.Count));
            for (int i = 0; i < spots.Count; i++) context.Ops.Set(component, Element("attributes", i) + ".Value", FieldValue.Of(spots[i].Mark));
            context.Ops.Set(component, Selection + "maxConnectionDistance", FieldValue.Of(reach));
            // Otherwise the editor makes its own and writes over these.
            context.Ops.Set(component, Selection + "userEdit", FieldValue.Of(true));
        }

        private static void WarnOfSamePlace(List<Spot> spots, PlanContext context)
        {
            var sorted = spots.OrderBy(s => s.Position.x).ToList();
            for (int i = 0; i < sorted.Count; i++)
                for (int j = i + 1; j < sorted.Count && sorted[j].Position.x - sorted[i].Position.x <= kSamePlace; j++)
                {
                    if (sorted[i].Mark == sorted[j].Mark || Vector3.Distance(sorted[i].Position, sorted[j].Position) > kSamePlace) continue;
                    var issue = new Issue(IssueLevel.Warning, "ypcSamePosition", "{0} and {1} are at the same position, so {2} may mix them up", sorted[i].Who, sorted[j].Who, SystemId.MagicaCloth2);
                    context.Report(On(sorted[j].Who as GameObject, On(sorted[i].Who as GameObject, issue)));
                }
        }
    }
}
