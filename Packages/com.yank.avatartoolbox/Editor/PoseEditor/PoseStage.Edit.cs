namespace YanK.PoseEditor
{
    /// <summary>Copying and pasting, by what is selected.</summary>
    internal sealed partial class PoseStage
    {
        /// <summary>Whether the last edit was this one, and nothing has ended it.</summary>
        internal bool IsUnderWay(PoseActor actor, string act) => _act == act && _editing == actor && Lasts;

        /// <summary>The selected joints, or the whole body when none are.</summary>
        public PoseMask SelectedParts => _selection.Count > 0 ? PoseMask.Of(Active, _selection) : PoseMask.All;

        private static readonly BodyPart[] kLimbs = { BodyPart.WholeLeftArm, BodyPart.WholeRightArm, BodyPart.WholeLeftLeg, BodyPart.WholeRightLeg };

        /// <summary>
        /// What <see cref="PoseActor.CopySide"/> is to copy: the selected joints, or everything when none are. With
        /// <paramref name="reach"/>, for IK, each stands for all that moves with it: a hand or an elbow for the arm from the
        /// shoulder to the hand, a joint of a finger for the finger, one of a strand for the strand down to there.
        /// </summary>
        public PoseMask SideParts(bool reach)
        {
            if (_selection.Count == 0) return PoseMask.All;
            var parts = new PoseMask();
            foreach (int index in _selection)
            {
                // The eyes' target is on no side.
                if (index < 0) continue;
                var link = Active.Rig.Links[index];
                int limb = link.IsHuman && reach ? Active.Rig.LimbOf(link) : -1;
                if (limb >= 0) parts.Set(Humanoid.IsFinger(link.Bone) ? PoseMask.PartOf(link.Bone) : kLimbs[limb], 1f);
                else parts.Set(link, 1f);
                if (link.IsHuman || !reach || !Active.CanMove(link)) continue;
                var strand = Active.Rig.ChainOf(link);
                for (var each = link.Parent; each != null && strand.Contains(each.Index); each = each.Parent) parts.Set(each, 1f);
            }
            return parts;
        }

        /// <summary>Whether something selected has another side to go to: not the head or the spine alone. Without a selection everything goes.</summary>
        public bool HasSides => _selection.Count == 0 || _selection.Exists(i => i >= 0 && Active.Rig.SideOf(Active.Rig.Links[i]) >= 0);

        /// <summary>Copies the selected joints of the active character, or its whole pose.</summary>
        public void Copy() => Copy(SelectedParts);

        /// <summary>Copies parts of the active character's pose, a hand for example.</summary>
        public void Copy(PoseMask parts)
        {
            if (Active != null) PoseClipboard.Copy(Active, parts);
        }

        /// <summary>
        /// Pastes onto the active character, left ↔ right with <paramref name="mirrored"/>. Of a whole pose only the selected
        /// joints, if any are. Of parts all that was copied: there the selection tells where to, so that a left hand goes to the
        /// right one when that is selected. False when there is no pose to paste.
        /// </summary>
        public bool Paste(bool mirrored = false)
        {
            var actor = Active;
            var source = actor != null ? PoseClipboard.Read(actor) : null;
            if (source == null) return false;
            var parts = PoseMask.All;
            if (_selection.Count > 0)
            {
                var selected = PoseMask.Of(actor, _selection);
                if (source.Has.IsWhole) parts = selected;
                else mirrored |= IsAcross(actor, source.Has, selected);
            }
            actor.Take(source, parts, mirrored, mirrored ? "Paste Mirrored Pose" : "Paste Pose");
            return true;
        }

        /// <summary>Pastes all that was copied onto a character, whatever is selected.</summary>
        public bool PasteTo(PoseActor actor, bool mirrored = false)
        {
            var source = PoseClipboard.Read(actor);
            if (source == null) return false;
            actor.Take(source, PoseMask.All, mirrored, mirrored ? "Paste Mirrored Pose" : "Paste Pose");
            return true;
        }

        /// <summary>Gives parts of the active character's pose to another one, past the clipboard.</summary>
        public void GiveTo(PoseActor actor, PoseMask parts, bool mirrored = false)
        {
            if (Active == null || actor == Active) return;
            var source = PoseSource.Of(Active);
            actor.Take(new PoseSource(source.Pose, parts, source.Rests), PoseMask.All, mirrored, "Paste Pose");
        }

        /// <summary>Whether something copied fits what is selected only after it is mirrored.</summary>
        private static bool IsAcross(PoseActor actor, PoseMask copied, PoseMask selected)
        {
            int from = copied.Limbs, to = selected.Limbs;
            if (copied.Overlaps(selected) || (from & to) != 0) return false;
            if ((((from & 5) << 1 | (from & 10) >> 1) & to) != 0) return true;
            var mirrored = copied.Clone();
            mirrored.Mirror(actor.Rig);
            return mirrored.Overlaps(selected);
        }
    }
}
