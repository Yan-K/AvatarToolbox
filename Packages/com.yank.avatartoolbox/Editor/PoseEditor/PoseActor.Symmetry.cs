using System.Collections.Generic;

namespace YanK.PoseEditor
{
    // Symmetry for the extra bones.
    internal sealed partial class PoseActor
    {
        /// <summary>
        /// The bone on the other side turns to the mirror image of this one, as the other arm does. Not when it is turned itself;
        /// one in the middle has none. Part of the edit under way.
        /// </summary>
        /// <param name="turned">The indices of all that are turned, the lowest first.</param>
        private void TurnPartner(Link link, List<int> turned = null)
        {
            if (!Stage.Symmetry || !Stage.SymmetryExtras || link.IsHuman || !Rig.MirrorExtra(link, out var partner, out var rotation)) return;
            if (turned != null && turned.BinarySearch(partner.Index) >= 0) return;
            partner.Copy.localRotation = rotation;
            Rig.Turned(partner);
            Pose.SetExtra(partner.Path, rotation);
        }
    }
}
