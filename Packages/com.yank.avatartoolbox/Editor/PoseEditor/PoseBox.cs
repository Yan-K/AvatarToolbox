using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>Selecting with a box, the same in the Scene view and in the figure: what counts is the middle of a joint or an area.</summary>
    internal static class PoseBox
    {
        /// <summary>The mouse has gone far enough to mean a box and not a click.</summary>
        public static bool Began(Vector2 from, Vector2 to) => (to - from).sqrMagnitude > 9f;

        public static Rect Of(Vector2 from, Vector2 to) => Rect.MinMaxRect(Mathf.Min(from.x, to.x), Mathf.Min(from.y, to.y), Mathf.Max(from.x, to.x), Mathf.Max(from.y, to.y));

        /// <summary>With its edges.</summary>
        public static bool Has(Rect box, Vector2 point) => point.x >= box.xMin && point.x <= box.xMax && point.y >= box.yMin && point.y <= box.yMax;

        /// <summary>
        /// What is selected after it, the primary one last. That stays the one it was as long as it is selected; else it is the
        /// topmost new one. Links have higher indices than those above them.
        /// </summary>
        public static List<int> Pick(IReadOnlyList<int> now, IReadOnlyList<int> boxed, Picking how)
        {
            var kept = now.Where(i => i >= 0 && (how == Picking.Only ? boxed.Contains(i) : how == Picking.Add || !boxed.Contains(i)));
            return boxed.Where(i => !now.Contains(i)).OrderByDescending(i => i).Concat(kept).ToList();
        }
    }
}
