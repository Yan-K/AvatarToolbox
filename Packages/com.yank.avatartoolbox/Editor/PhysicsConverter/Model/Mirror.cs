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
        /// <summary>PhysBone and ImitatedPhysics, components and colliders, without the forces.</summary>
        public const string PhysBone = "PhysBone";
        /// <summary>VRM 0.x and 1.0: the forces of every joint.</summary>
        public const string Vrm = "Vrm";

        private const string CurveSuffix = "Curve";

        public readonly string Family;
        /// <summary>By the family's name of the field; a curve is under that name with "Curve" added.</summary>
        public readonly Dictionary<string, FieldValue> Values = new Dictionary<string, FieldValue>();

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
                bool curved = curve.Kind == ValueKind.Curve && curve.Curve.length > 0;
                if (curved && !rule.SameAxis) continue;

                var value = fields.Peek(rule.Path);
                Values[rule.Key] = rule.Read != null ? rule.Read(value) : value;
                if (curved) Values[rule.Key + CurveSuffix] = curve;
            }
        }

        /// <summary>Writes what a source of the same family has to a component, and tells which keys it wrote. Nothing when there is no source or it is of another family.</summary>
        public static HashSet<string> Copy(Mirror source, string family, IReadOnlyList<MirrorRule> rules, ObjectRef component, OpWriter ops)
        {
            var written = new HashSet<string>();
            if (source == null || source.Family != family) return written;
            foreach (var rule in rules)
            {
                if (!source.Values.TryGetValue(rule.Key, out var value)) continue;
                bool curved = source.Values.TryGetValue(rule.Key + CurveSuffix, out var curve);
                if (curved && rule.CurvePath == null) continue;

                // Fields that only newer versions have may be in the table; the needed ones are checked before anything is planned.
                ops.Set(component, rule.Path, rule.Write != null ? rule.Write(value) : value, optional: true);
                if (rule.CurvePath != null) ops.Set(component, rule.CurvePath, curved ? curve : FieldValue.Of((AnimationCurve)null), optional: true);
                written.Add(rule.Key);
            }
            return written;
        }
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
        /// <summary>The curve runs along the same axis in both systems. If not, a source with a curve leaves the key out.</summary>
        public readonly bool SameAxis;
        /// <summary>Given a function for the component's other fields; null = always.</summary>
        public readonly Func<Func<string, FieldValue>, bool> ReadWhen;
        /// <summary>From this system to the family's meaning and back; null = as it is.</summary>
        public readonly Func<FieldValue, FieldValue> Read, Write;

        public MirrorRule(string key, string path, string curvePath = null, bool sameAxis = false,
            Func<Func<string, FieldValue>, bool> readWhen = null,
            Func<FieldValue, FieldValue> read = null, Func<FieldValue, FieldValue> write = null)
        {
            Key = key;
            Path = path;
            CurvePath = curvePath;
            SameAxis = sameAxis;
            ReadWhen = readWhen;
            Read = read;
            Write = write;
        }
    }
}
