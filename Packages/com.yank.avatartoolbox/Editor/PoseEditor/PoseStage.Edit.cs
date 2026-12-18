namespace YanK.PoseEditor
{
    /// <summary>Copying and pasting, by what is selected.</summary>
    internal sealed partial class PoseStage
    {
        /// <summary>Whether the last edit was this one, and nothing has ended it.</summary>
        internal bool IsUnderWay(PoseActor actor, string act) => _act == act && _editing == actor && Lasts;

        /// <summary>The selected joints, or the whole body when none are.</summary>
        public PoseMask SelectedParts => _selection.Count > 0 ? PoseMask.Of(Active, _selection) : PoseMask.All;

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
