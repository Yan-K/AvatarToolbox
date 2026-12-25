using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.MaterialConverter
{
    /// <summary>What lilToon does to the UV before it samples a texture (q3 §3.1).</summary>
    internal enum LilSlot
    {
        Main,        // the main UV; the tiling of the texture itself does nothing
        MainSt,      // the main UV, then its own tiling
        MainStill,   // the tiling of the main texture without its motion: what the vertex stage samples with
        RawSt,       // UV0–3 with its own tiling
        RawMotion,   // the same plus _ScrollRotate: tiled, then turned
        Layer        // the 2nd and 3rd main color: turned, then tiled
    }

    /// <summary>The same UV transform written in another way, and one after the other as a single one.</summary>
    internal static class LilUv
    {
        static readonly Vector2 Middle = new Vector2(0.5f, 0.5f);

        public static UvTransform St(UvTransform t) => new UvTransform { tiling = t.tiling, offset = t.offset };
        /// <summary>The main UV of a material that is written already: the tiling of its main texture and, in lilToon, the motion.</summary>
        public static UvTransform Of(IMaterialAccess target, string property)
        {
            var t = new UvTransform();
            target.GetTiling(property, out t.tiling, out t.offset);
            var v = target.GetVector(property + "_ScrollRotate", Vector4.zero);
            t.scroll = new Vector2(v.x, v.y); t.rotation = v.z * Mathf.Rad2Deg; t.rotationSpeed = v.w * Mathf.Rad2Deg;
            return t;
        }

        static bool Turns(UvTransform t) => t.rotation != 0f || t.rotationSpeed != 0f;

        /// <summary>In this order and turning around the middle; null = there is no such transform.</summary>
        public static UvTransform As(UvTransform t, UvOrder order)
        {
            var r = t.Clone(); r.order = order; r.pivot = Middle;
            if (!Turns(t) || t.order == order && t.pivot == Middle) return r;
            if (t.rotationSpeed == 0f) return FromMatrix(BakeJobs.Matrix(t), t.scroll, order);
            // It keeps turning, so the point it turns around has to be the middle in the other order too.
            if (t.order == order || !Near(t.tiling.x, t.tiling.y) || t.tiling.x == 0f) return null;
            var pivot = order == UvOrder.TileThenRotate ? t.pivot * t.tiling.x + t.offset : (t.pivot - t.offset) / t.tiling.x;
            return Near(pivot.x, 0.5f) && Near(pivot.y, 0.5f) ? r : null;
        }

        /// <summary>First one, then the other; null = it can't be done in one.</summary>
        public static UvTransform Then(UvTransform first, UvTransform second, UvOrder order)
        {
            if (first.IsIdentity) return As(second, order);
            if (second.IsIdentity) return As(first, order);
            if (first.rotationSpeed != 0f || second.rotationSpeed != 0f) return null;
            var m = BakeJobs.Matrix(second);
            var scroll = new Vector2(m.m00 * first.scroll.x + m.m01 * first.scroll.y, m.m10 * first.scroll.x + m.m11 * first.scroll.y) + second.scroll;
            if (Turns(first) || Turns(second)) return FromMatrix(BakeJobs.Then(BakeJobs.Matrix(first), m), scroll, order);
            return new UvTransform { tiling = Vector2.Scale(first.tiling, second.tiling), offset = Vector2.Scale(first.offset, second.tiling) + second.offset, scroll = scroll, order = order };
        }

        /// <summary>Null when the matrix shears.</summary>
        static UvTransform FromMatrix(Matrix4x4 m, Vector2 scroll, UvOrder order)
        {
            bool tileFirst = order == UvOrder.TileThenRotate;
            // Tiled first, the tiling is in the columns: x · (cos, sin) and y · (−sin, cos). Turned first, it is in the rows.
            Vector2 a = tileFirst ? new Vector2(m.m00, m.m10) : new Vector2(m.m00, -m.m01), b = tileFirst ? new Vector2(-m.m01, m.m11) : new Vector2(m.m10, m.m11);
            float x = a.magnitude;
            if (x < 1e-6f) return null;
            float cos = a.x / x, sin = a.y / x, y = b.x * sin + b.y * cos;
            if ((b - new Vector2(sin, cos) * y).magnitude > 1e-4f * Mathf.Max(1f, Mathf.Abs(y))) return null;
            Vector2 Turn(Vector2 p, float s) => new Vector2(p.x * cos - p.y * s, p.x * s + p.y * cos);
            var t = new UvTransform { tiling = new Vector2(x, y), rotation = Mathf.Atan2(sin, cos) * Mathf.Rad2Deg, scroll = scroll, order = order };
            var moved = new Vector2(m.m02, m.m12);
            t.offset = tileFirst ? Turn(moved - Middle, -sin) + Middle : moved - Vector2.Scale(t.tiling, Middle - Turn(Middle, sin));
            return t;
        }

        /// <summary>What to write for this texture in its slot. exact = it looks the same; still = it does as long as nothing moves. With neither the result only comes close.</summary>
        public static UvTransform Own(TexInput tex, LilSlot slot, UvTransform main, out bool exact, out bool still)
        {
            bool onMain = slot == LilSlot.Main || slot == LilSlot.MainSt || slot == LilSlot.MainStill;
            bool tiles = slot != LilSlot.Main && slot != LilSlot.MainStill, moves = slot == LilSlot.RawMotion || slot == LilSlot.Layer;
            var order = slot == LilSlot.Layer ? UvOrder.RotateThenTile : UvOrder.TileThenRotate;
            var before = !onMain ? new UvTransform() : slot == LilSlot.MainStill ? St(main) : main;
            UvTransform own;
            if (tex.uvBase == UvBase.Main && onMain && (slot != LilSlot.MainStill || Same(before, main))) own = As(tex.transform, order);
            else
            {
                var whole = tex.uvBase == UvBase.Main ? Then(main, tex.transform, order) : tex.transform;
                own = whole == null ? null : onMain ? After(before, whole) : As(whole, order);
            }
            exact = still = own != null;
            if (own == null) { own = Rough(tex, main, before); own.order = order; return tiles ? own : new UvTransform(); }
            if (!tiles && !IsOne(own) || !moves && own.rotation != 0f) exact = still = false;
            else if (!moves && own.HasMotion) exact = false;
            return !tiles ? new UvTransform() : moves ? own : St(own);
        }

        /// <summary>What has to come after before to get whole.</summary>
        static UvTransform After(UvTransform before, UvTransform whole)
        {
            if (Same(before, whole)) return new UvTransform();
            if (Turns(before) || Turns(whole) || before.tiling.x == 0f || before.tiling.y == 0f) return null;
            var tiling = new Vector2(whole.tiling.x / before.tiling.x, whole.tiling.y / before.tiling.y);
            return new UvTransform { tiling = tiling, offset = whole.offset - Vector2.Scale(before.offset, tiling), scroll = whole.scroll - Vector2.Scale(before.scroll, tiling) };
        }

        /// <summary>Without what turns and moves.</summary>
        static UvTransform Rough(TexInput tex, UvTransform main, UvTransform before)
        {
            var whole = tex.uvBase == UvBase.Main ? Then(St(main), St(tex.transform), UvOrder.TileThenRotate) : St(tex.transform);
            return After(St(before), whole) ?? new UvTransform();
        }

        static bool IsOne(UvTransform t) => Near(t.tiling.x, 1f) && Near(t.tiling.y, 1f) && Near(t.offset.x, 0f) && Near(t.offset.y, 0f);

        static bool Same(UvTransform a, UvTransform b)
        {
            a = As(a, UvOrder.TileThenRotate); b = As(b, UvOrder.TileThenRotate);
            return a != null && b != null && Near(a.tiling.x, b.tiling.x) && Near(a.tiling.y, b.tiling.y) && Near(a.offset.x, b.offset.x) && Near(a.offset.y, b.offset.y)
                && Near(a.scroll.x, b.scroll.x) && Near(a.scroll.y, b.scroll.y) && Near(a.rotation, b.rotation) && Near(a.rotationSpeed, b.rotationSpeed);
        }

        static bool Near(float a, float b) => Mathf.Abs(a - b) <= 1e-4f * Mathf.Max(1f, Mathf.Abs(b));
    }

    /// <summary>MaterialModel.darkEmission in the toon families: how one is read that would be read like any other if it gave light, and what a writer asks before it takes one over.</summary>
    internal static class DarkReader
    {
        /// <param name="setUp">Whether somebody has set it up; null = it is on, so it counts whatever is in it.</param>
        /// <param name="read">Adds the emission to the list, from where it is taken again.</param>
        /// <param name="toggle">The property that switches it on; null = there is none.</param>
        public static void Read(IMaterialAccess source, MaterialModel m, List<ReportEntry> report, bool off, Func<EmissionBlock, bool> setUp, Action read, string toggle = null)
        {
            var missing = (source as MaterialAccess)?.MissingTextures;
            var known = missing?.Keys.ToList();
            int lines = report.Count, notes = m.extra.unsupported.Count;
            read();
            var e = m.emissions[0];
            m.emissions.Clear();
            bool counts = setUp == null || setUp(e);
            // Nothing of it is seen, so nothing of it is lost. Only the names stay in the report, for the animation that lights it (AnimationScan).
            for (int i = report.Count - 1; i >= lines; i--)
                if (!counts || report[i].kind != ReportKind.Field || report[i].grade != Grade.Exact) report.RemoveAt(i); else report[i].index = 0;
            m.extra.unsupported.RemoveRange(notes, m.extra.unsupported.Count - notes);
            if (missing != null) foreach (string property in missing.Keys.Except(known).ToList()) missing.Remove(property);
            if (!counts) return;
            m.darkEmission = e; e.off = off;
            if (toggle != null) report.Add(new ReportEntry { field = ModelField.Emission, index = 0, member = nameof(EmissionBlock.off), property = toggle, isDefault = source.IsDefault(toggle) });
        }

        /// <summary>It has a texture, or a color that is neither black nor the shader's own.</summary>
        /// <param name="usual">The default color, for a material that can't be asked: its shader is gone or locked.</param>
        public static bool IsSetUp(EmissionBlock e, IMaterialAccess source, string color, ColorValue usual) =>
            e.map?.texture != null || !e.color.IsBlack && !e.color.Equals(usual) && !source.IsDefault(color);

        /// <summary>It has a mask with a texture. Where there is no place for one it would shine all over once it is lit.</summary>
        public static bool IsMasked(EmissionBlock e) { for (var v = e.mask; v != null; v = v.times) if (v.tex?.texture != null) return true; return false; }

        /// <summary>What a mask without a texture leaves of it.</summary>
        public static float Part(EmissionBlock e) => e.mask != null && e.mask.IsConstant ? e.mask.Constant : 1f;

        /// <summary>The alpha of its texture does the same as in the source. used = the target multiplies by it.</summary>
        public static bool SameAlpha(EmissionBlock e, bool used) => e.useMapAlpha == used || !NonToon.HasHoles(e.map);
    }
}
