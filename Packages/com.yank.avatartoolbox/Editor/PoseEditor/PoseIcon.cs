using UnityEngine;
using UnityEngine.UIElements;

namespace YanK.PoseEditor
{
    /// <summary>One icon from <see cref="PoseShapes.Icons"/>, in the colour of the text around it or of a side.</summary>
    internal sealed class PoseIcon : VisualElement
    {
        /// <param name="side">0 left, 1 right, −1 the middle: that side's colour. null = the text's.</param>
        public PoseIcon(string icon, float size = 14f, int? side = null)
        {
            pickingMode = PickingMode.Ignore;
            AddToClassList("pose-icon");
            style.width = size;
            style.height = size;
            generateVisualContent += context =>
            {
                float box = Mathf.Min(contentRect.width, contentRect.height);
                if (box > 1f) context.painter2D.Icon(icon, contentRect.center, box, side.HasValue ? PoseColors.Of(side.Value) : resolvedStyle.color);
            };
        }
    }
}
