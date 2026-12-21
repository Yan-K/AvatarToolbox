using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// Fields that systems of one family can copy from each other as they are. Only what is in <see cref="Values"/> is copied; the
    /// rest is calculated from the model, as for any other source.
    /// </summary>
    public sealed class Mirror
    {
        /// <summary>PhysBone, ImitatedPhysics and others that read the same settings, components and colliders. The forces only as a group, see <see cref="MirrorRule.Group"/>.</summary>
        public const string PhysBone = "PhysBone";
        /// <summary>VRM 0.x and 1.0: the forces of every joint.</summary>
        public const string Vrm = "Vrm";

        private const string CurveSuffix = "Curve";

        public readonly string Family;
        /// <summary>By the family's name of the field; a curve is under that name with "Curve" added.</summary>
        public readonly Dictionary<string, FieldValue> Values = new Dictionary<string, FieldValue>();
        /// <summary>Along what a curve in <see cref="Values"/> runs, for rules that say so.</summary>
        private readonly Dictionary<string, CurveAxis> _axes = new Dictionary<string, CurveAxis>();

        public Mirror(string family) { Family = family; }

        /// <summary>
        /// Takes in what can be copied, once the model has been read. It does not count as reading: a field the adapter forgot is
        /// still found.
        /// </summary>
        public void Fill(Fields fields, IReadOnlyList<MirrorRule> rules)
        {
            var decided = new HashSet<string>();
            foreach (var rule in rules)
            {
                if (decided.Contains(rule.Key) || !fields.Has(rule.Path)) continue;
                if (rule.ReadWhen != null && !rule.ReadWhen(fields.Peek)) continue;
                decided.Add(rule.Key);

                var curve = rule.CurvePath != null ? fields.Peek(rule.CurvePath) : default;
                bool curved = curve.Kind == ValueKind.Curve && curve.Curve.length > 0 && (rule.UsePath == null || fields.Peek(rule.UsePath).Bool);
                if (curved && !rule.SameAxis && rule.Axis == CurveAxis.None) continue;

                var value = fields.Peek(rule.Path);
                Values[rule.Key] = rule.Read != null ? rule.Read(value) : value;
                if (!curved) continue;
                Values[rule.Key + CurveSuffix] = curve;
                if (rule.Axis != CurveAxis.None) _axes[rule.Key] = rule.Axis;
            }
        }

        /// <summary>
        /// Writes what a source of the same family has to a component, and tells which keys it wrote. Nothing when there is no source or
        /// it is of another family.
        /// </summary>
        /// <param name="noCurve">What a curve field gets when the source has no curve; null = an empty curve.</param>
        /// <param name="groups">The groups of rules to copy as well; rules without a group are always copied.</param>
        public static HashSet<string> Copy(Mirror source, string family, IReadOnlyList<MirrorRule> rules, ObjectRef component, OpWriter ops,
            FieldValue? noCurve = null, ICollection<string> groups = null)
        {
            var written = new HashSet<string>();
            if (source == null || source.Family != family) return written;
            foreach (var rule in rules)
            {
                if (rule.Group != null && (groups == null || !groups.Contains(rule.Group))) continue;
                if (!source.Values.TryGetValue(rule.Key, out var value)) continue;
                bool curved = source.Values.TryGetValue(rule.Key + CurveSuffix, out var curve);
                if (curved && (rule.CurvePath == null || !rule.SameAxis && !source.IsAlong(rule.Key, rule.Axis))) continue;

                // Fields that only newer versions have may be in the table; the needed ones are checked before anything is planned.
                ops.Set(component, rule.Path, rule.Write != null ? rule.Write(value) : value, optional: true);
                if (rule.CurvePath != null) ops.Set(component, rule.CurvePath, curved ? curve : noCurve ?? FieldValue.Of((AnimationCurve)null), optional: true);
                if (rule.UsePath != null) ops.Set(component, rule.UsePath, FieldValue.Of(curved), optional: true);
                written.Add(rule.Key);
            }
            return written;
        }

        /// <summary>Whether the curve of the key was read along this axis.</summary>
        private bool IsAlong(string key, CurveAxis axis) => axis != CurveAxis.None && _axes.TryGetValue(key, out var own) && own == axis;
    }

    /// <summary>One row of a family's table. Only for a field that says it all by itself and means the same in both systems.</summary>
    public sealed class MirrorRule
    {
        /// <summary>The family's name of the field. Several rows can have the same: the first whose <see cref="ReadWhen"/> holds is read, and all are written.</summary>
        public readonly string Key;
        /// <summary>The serialized path in this system.</summary>
        public readonly string Path;
        /// <summary>The curve that multiplies the field; null = none.</summary>
        public readonly string CurvePath;
        /// <summary>The switch without which the curve does nothing; null = a curve with keys always counts.</summary>
        public readonly string UsePath;
        /// <summary>The curve runs along the same axis in all systems of the family. If not, and no <see cref="Axis"/> is given, a source with a curve leaves the key out.</summary>
        public readonly bool SameAxis;
        /// <summary>Along what the curve runs in this system. A curve is copied only between rows with the same axis.</summary>
        public readonly CurveAxis Axis;
        /// <summary>Rows of a group are copied only when the group is asked for; null = always.</summary>
        public readonly string Group;
        /// <summary>Given a function for the component's other fields; null = always.</summary>
        public readonly Func<Func<string, FieldValue>, bool> ReadWhen;
        /// <summary>From this system to the family's meaning and back; null = as it is.</summary>
        public readonly Func<FieldValue, FieldValue> Read, Write;

        public MirrorRule(string key, string path, string curvePath = null, bool sameAxis = false,
            Func<Func<string, FieldValue>, bool> readWhen = null,
            Func<FieldValue, FieldValue> read = null, Func<FieldValue, FieldValue> write = null,
            string usePath = null, CurveAxis axis = CurveAxis.None, string group = null)
        {
            Key = key;
            Path = path;
            CurvePath = curvePath;
            SameAxis = sameAxis;
            ReadWhen = readWhen;
            Read = read;
            Write = write;
            UsePath = usePath;
            Axis = axis;
            Group = group;
        }

        /// <summary>A row for a number with a curve, as a system's names give it.</summary>
        public MirrorRule(string key, CurveSlot slot, CurveAxis axis = CurveAxis.None, bool sameAxis = false, string group = null,
            Func<Func<string, FieldValue>, bool> readWhen = null, Func<FieldValue, FieldValue> write = null)
            : this(key, slot.Value, slot.Curve, sameAxis, readWhen, null, write, slot.Use, axis, group) { }
    }
}
