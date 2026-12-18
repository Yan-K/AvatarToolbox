using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Edits with another pose: mixing parts of it in, pasting and resetting them, going further away from the start. They all
    /// are one function, <see cref="Blend"/>. Arms and legs it changes take their pins along; the others stay where they are
    /// pinned, or exactly as they are.
    /// </summary>
    internal sealed partial class PoseActor
    {
        internal const string kMix = "mix", kMixSource = "mix source";
        /// <summary>Limbs as bits that a <see cref="Blend"/> neither changed nor carried along: their pins need no solving.</summary>
        private int _still;
        /// <summary>Per muscle the one whose strength counts for it: of bones the avatar lacks, that of the bone Unity folds them into.</summary>
        private int[] _like;
        /// <summary>The start pose, for the time of a drag (<see cref="Exaggerate"/>).</summary>
        private PoseGoal _start;

        /// <summary>After an edit of this character, its Undo step made: what went on before it is done.</summary>
        internal void Edited(bool mixing)
        {
            var data = Data;
            if (!mixing) data.mix.on = false;
            data.lost.on = false;
        }

        // ── Mix ──

        /// <summary>Whether a mix is under way: <see cref="Mix(BodyPart, float)"/> works. Any other edit of the character ends it.</summary>
        public bool IsMixing => Data.mix.on;
        public bool IsMixMirrored => Data.mix.mirrored;
        /// <summary>How much of the source each part has. Only to read; Undo puts another one in its place.</summary>
        public PoseMask MixStrength => Data.mix.strength;
        /// <summary>Which source is mixed in. Undo and a script reload bring the right one back.</summary>
        public SourceTag MixSource => Data.mix.tag;

        /// <summary>
        /// Begins a mix with a source, all strengths at 0. Nothing changes yet, and there is nothing to undo. A mix that was
        /// under way is kept as it is. False without a source.
        /// </summary>
        public bool StartMix(PoseSource source, bool mirrored = false)
        {
            if (source == null) return false;
            Stage.End();
            var data = Data;
            var mix = data.mix;
            mix.on = true;
            mix.mirrored = mirrored;
            mix.strength.Clear();
            mix.from.CopyFrom(data.pose);
            Array.Copy(data.pins, mix.pins, 4);
            mix.aimEyes = data.aimEyes;
            mix.edited = data.edited;
            mix.tag = source.Tag;
            MakeReady(mix.source, source, data.pose);
            MakeGoal(mix);
            Rig.Set(data.pose);
            mix.hips = Rig.Hips.position;
            mix.hipsTurn = Rig.Hips.rotation;
            return true;
        }

        /// <summary>
        /// Takes another source for the mix under way, or another frame of its clip: the strengths stay, left ↔ right too, and it is
        /// worked out anew from the pose the mix began on. One Undo step, also while a frame is dragged, until
        /// <see cref="PoseStage.End"/>. False, and nothing changes, without a source or a mix.
        /// </summary>
        public bool ChangeSource(PoseSource source)
        {
            if (source == null || !Data.mix.on) return false;
            Begin(kMixSource, 0, "Mix Source");
            var mix = Data.mix;
            mix.tag = source.Tag;
            MakeReady(mix.source, source, mix.from);
            MakeGoal(mix);
            if (!mix.strength.IsEmpty)
            {
                Mixed();
                return true;
            }
            // Nothing of it shows yet, so it makes nothing unsaved either.
            Rig.Set(Pose);
            Stage.Repaint();
            return true;
        }

        /// <summary>How much of the source some parts get: 0 none … 1 all. Other parts keep their strength. One Undo step per drag.</summary>
        public void Mix(BodyPart parts, float strength)
        {
            if (!Data.mix.on) return;
            Begin(kMix, (int)parts, "Mix Pose");
            Data.mix.strength.Set(parts, strength);
            Mixed();
        }

        /// <summary>The same for single bones and the like: for all that <paramref name="parts"/> is about.</summary>
        public void Mix(PoseMask parts, float strength)
        {
            if (!Data.mix.on) return;
            Begin(kMix, 0, "Mix Pose");
            Data.mix.strength.Set(parts, strength);
            Mixed();
        }

        /// <summary>Takes the source left ↔ right, or as it is again. The strengths stay with the parts of this character.</summary>
        public void MirrorMix(bool on)
        {
            var mix = Data.mix;
            if (!mix.on || mix.mirrored == on) return;
            Stage.End();
            // Without any strength it changes no pose.
            bool shows = !mix.strength.IsEmpty;
            if (shows) Begin(kMix, 0, "Mirror Mix");
            mix = Data.mix;
            mix.mirrored = on;
            MakeGoal(mix);
            if (shows) Mixed();
            else Rig.Set(Pose);
            Stage.End();
        }

        /// <summary>Done with the mix: the pose stays as it is. No Undo step.</summary>
        public void EndMix()
        {
            Stage.End();
            Data.mix.on = false;
        }

        /// <summary>Back to what the character was like before the mix: a drag under way leaves nothing, the steps before it stay in Undo.</summary>
        public void CancelMix()
        {
            if (Stage.IsUnderWay(this, kMix) || Stage.IsUnderWay(this, kMixSource)) Stage.Cancel();
            if (!Data.mix.on) return;
            if (!Data.mix.strength.IsEmpty)
            {
                Begin(kMix, 0, "Cancel Mix");
                Data.mix.strength.Clear();
                Mixed();
                Stage.End();
                Data.edited = Data.mix.edited;
            }
            Data.mix.on = false;
            Stage.Repaint();
        }

        /// <summary>The pose by the mix's strengths, within an edit.</summary>
        private void Mixed()
        {
            var data = Data;
            var mix = data.mix;
            Array.Copy(mix.pins, data.pins, 4);
            data.aimEyes = mix.aimEyes;
            if (Stage.ShouldersFollow > 0f)
            {
                // The collarbones go on from how they leaned before the mix, not before this drag.
                Rig.Set(mix.from);
                MeasureLean();
            }
            Finish(-1, Blend(mix.from, mix.hips, mix.hipsTurn, mix.goal, mix.strength, 1f));
        }

        // ── Less and more ──

        /// <summary>
        /// Takes parts of the pose toward the one it was loaded in or away from it: −1 is that pose, 0 as it was when the drag
        /// began, 1 as far again the other way. Within one drag call it with the whole amount; the next one starts at 0 anew. With
        /// Symmetry the other side does the same, unless parts of both sides are in it.
        /// </summary>
        public void Exaggerate(PoseMask parts, float amount)
        {
            if (parts.IsEmpty) return;
            bool first = !Stage.GoesOn(this, "more", 0);
            Begin("more", 0, "Exaggerate Pose");
            Vector3 hips = Rig.Hips.position;
            Quaternion turn = Rig.Hips.rotation;
            if (first)
            {
                _start = _start ?? new PoseGoal();
                MakeReady(_start, PoseSource.Of(this, PoseOrigin.Start), _from);
                Measure(_start);
            }
            Data.aimEyes = _restFrom.aims;
            int moved = Blend(_from, hips, turn, _start, parts, -amount), side = parts.Side;
            // What Symmetry copies to the other side isn't known yet.
            if (Stage.Symmetry && side >= 0) _still = 0;
            Finish(side, moved);
        }

        // ── Paste and reset: parts of another pose at once ──

        /// <summary>Takes parts of a source over, mirrored if asked (the parts are this character's): an edit of its own.</summary>
        public void Take(PoseSource source, PoseMask parts, bool mirrored, string undo)
        {
            var goal = new PoseGoal();
            MakeReady(goal, source, Pose);
            if (mirrored) Mirror(goal);
            Measure(goal);
            Whole(undo, () =>
            {
                Rig.Set(Pose);
                return Blend(_from, Rig.Hips.position, Rig.Hips.rotation, goal, parts, 1f);
            });
        }

        /// <summary>Puts parts back to how they were loaded, to the T-pose, the bind pose or the scene.</summary>
        public void Reset(PoseMask parts, PoseOrigin to = PoseOrigin.Start, string undo = "Reset Pose") => Take(PoseSource.Of(this, to), parts, false, undo);

        /// <summary>The selected bone as it was loaded.</summary>
        public void Reset(Link link)
        {
            var parts = new PoseMask();
            parts.Set(link, 1f);
            Reset(parts, PoseOrigin.Start, "Reset " + link.Label);
        }

        // ── Left and right ──

        /// <summary>Copies the parts a side (0 left, 1 right) has to the other one, with the extra bones among them. They may be given for either side.</summary>
        public void CopySide(int from, PoseMask parts)
        {
            Whole(from == 0 ? "Copy Left to Right" : "Copy Right to Left", () =>
            {
                Rig.Set(Pose);
                Vector3 hips = Rig.Hips.position;
                Quaternion turn = Rig.Hips.rotation;
                int moved = 0, carried = 0;
                for (int m = 0; m < Humanoid.MuscleCount; m++)
                {
                    int partner = Humanoid.Partner(m);
                    if (Humanoid.SideOf(m) != from || parts[m] == 0f && parts[partner] == 0f) continue;
                    Pose.muscles[partner] = Pose.muscles[m];
                    moved |= PoseMask.Parts.Bends[partner];
                    carried |= PoseMask.Parts.Carries[partner];
                }
                CopyExtras(from, parts);
                Rig.Set(Pose);
                Rig.Settle(Pose, hips, turn);
                LeaveStill(moved | carried);
                return moved;
            });
        }

        /// <summary>Of each pair one bone becomes the mirror image of the other, which the copy stands in; one at rest brings the other to rest.</summary>
        private void CopyExtras(int from, PoseMask parts)
        {
            var pose = Pose;
            foreach (var extra in pose.extras.ToArray())
            {
                if (!(Rig.Find(extra.path) is Link link) || link.IsHuman || link.Chain == null || !(Rig.PartnerOf(link) is Link partner)) continue;
                int side = Rig.SideOf(link);
                if (Rig.SideOf(partner) != 1 - side || parts.Extra(link.Path) == 0f && parts.Extra(partner.Path) == 0f) continue;
                if (side != from)
                {
                    if (pose.IndexOf(partner.Path) < 0) pose.RemoveExtra(link.Path);
                }
                else if (Rig.MirrorExtra(link, out _, out var rotation)) pose.SetExtra(partner.Path, rotation);
            }
        }

        // ── The pose another one was loaded over ──

        /// <summary>Whether an unsaved pose was loaded over and nothing was edited since: <see cref="BringBack"/> has it.</summary>
        public bool HasLost => Data.lost.on;
        /// <summary>The user doesn't want it back.</summary>
        public void ForgetLost() => Data.lost.on = false;

        /// <summary>The pose that was loaded over, with its clip, its start and its pins; what was loaded instead goes.</summary>
        public void BringBack()
        {
            if (!HasLost) return;
            Stage.Record("Bring Back Pose");
            var data = Data;
            data.mix.on = false;
            data.lost.GiveTo(data);
            Stage.Refresh(this);
        }

        // ── How it is worked out ──

        /// <summary>Copies a source for this character, with the extra bones turned in <paramref name="from"/> that it has unturned. The hips are measured later.</summary>
        private void MakeReady(PoseGoal goal, PoseSource source, PoseData from)
        {
            goal.pose.CopyFrom(source.Pose);
            goal.has.CopyFrom(source.Has);
            goal.listed = goal.pose.extras.Count;
            foreach (var extra in from.extras)
            {
                if (!(Rig.Find(extra.path) is Link link)) continue;
                Rest(goal, link, source);
                // It is the one needed when mirrored.
                if (Rig.PartnerOf(link) is Link partner) Rest(goal, partner, source);
            }
        }

        private static void Rest(PoseGoal goal, Link link, PoseSource source)
        {
            if (goal.pose.IndexOf(link.Path) < 0 && source.Rests(link.Path)) goal.pose.SetExtra(link.Path, link.Rotation);
        }

        /// <summary>The mix's goal from its source: mirrored if that is on, and measured. The copy then stands in it.</summary>
        private void MakeGoal(PoseMix mix)
        {
            mix.goal.pose.CopyFrom(mix.source.pose);
            mix.goal.has.CopyFrom(mix.source.has);
            mix.goal.listed = mix.source.listed;
            if (mix.mirrored) Mirror(mix.goal);
            Measure(mix.goal);
        }

        private void Mirror(PoseGoal goal)
        {
            var extras = goal.pose.extras;
            var rest = extras.GetRange(goal.listed, extras.Count - goal.listed);
            extras.RemoveRange(goal.listed, extras.Count - goal.listed);
            Mirror(goal.pose);
            goal.has.Mirror(Rig);
            goal.listed = extras.Count;
            // Both sides of a pair are among them.
            foreach (var extra in rest)
                if (goal.pose.IndexOf(extra.path) < 0) extras.Add(extra);
        }

        /// <summary>Left ↔ right, with the hips across from where they were. The copy then stands in it.</summary>
        private void Mirror(PoseData pose)
        {
            Rig.Set(pose);
            Vector3 hips = Rig.Hips.position;
            pose.Mirror();
            Rig.MirrorExtras(pose);
            Rig.Set(pose);
            // Mecanim's centre of mass isn't quite in the middle; the hips are.
            Rig.Settle(pose, new Vector3(-hips.x, hips.y, hips.z), Rig.Hips.rotation);
        }

        private void Measure(PoseGoal goal)
        {
            Rig.Set(goal.pose);
            goal.hips = Rig.Hips.position;
            goal.hipsTurn = Rig.Hips.rotation;
        }

        /// <summary>
        /// Poses the character between <paramref name="from"/>, which has its hips where they are given, and a goal: each part as
        /// much of the way as its strength times <paramref name="by"/> says, also back past the first or on past the second. What
        /// has none keeps its exact values. Returns the limbs changed, as bits.
        /// </summary>
        private int Blend(PoseData from, Vector3 hips, Quaternion turn, PoseGoal goal, PoseMask strength, float by)
        {
            var data = Data;
            var pose = data.pose;
            pose.CopyFrom(from);
            _like = _like ?? Likes();
            int moved = 0, carried = 0;
            // All of it all the way: then it is the goal, and not just close to it.
            bool any = false, all = true, eyes = false;
            for (int m = 0; m < Humanoid.MuscleCount; m++)
            {
                int like = _like[m];
                float share = strength[like] * goal.has[like] * by;
                all &= share == 1f;
                if (share == 0f) continue;
                any = true;
                float was = from.muscles[m], to = goal.pose.muscles[m], value = share == 1f ? to : was + (to - was) * share;
                if (Stage.Limits)
                {
                    // Neither of the two poses is cut off, as loading doesn't either.
                    float within = Mathf.Clamp(value, Mathf.Min(-1f, Mathf.Min(was, to)), Mathf.Max(1f, Mathf.Max(was, to)));
                    all &= within == value;
                    value = within;
                }
                pose.muscles[m] = value;
                moved |= PoseMask.Parts.Bends[m];
                carried |= PoseMask.Parts.Carries[m];
                eyes |= PoseMask.Parts.OfMuscle[m] == BodyPart.Eyes;
            }
            BlendLed(pose, from, goal, strength, by);
            float place = strength.HipsPosition * goal.has.HipsPosition * by, way = strength.HipsRotation * goal.has.HipsRotation * by;
            if (place != 0f) hips = place == 1f ? goal.hips : Vector3.LerpUnclamped(hips, goal.hips, place);
            if (way != 0f) turn = way == 1f ? goal.hipsTurn : Between(turn, goal.hipsTurn, way);
            if (place != 0f || way != 0f)
            {
                any = true;
                carried = kLimbs;
            }
            any |= BlendExtras(pose, from, goal, strength, by);
            if (eyes) data.aimEyes = false;

            Rig.Set(pose);
            LeaveStill(moved | carried);
            if (!any) return 0;
            if (all && place == 1f && way == 1f)
            {
                pose.bodyPosition = goal.pose.bodyPosition;
                pose.bodyRotation = goal.pose.bodyRotation;
                Rig.Set(pose);
            }
            else Rig.Settle(pose, hips, turn);
            return moved;
        }

        /// <summary>How much of the head comes from the eyes' target goes the same way as the head itself.</summary>
        private void BlendLed(PoseData pose, PoseData from, PoseGoal goal, PoseMask strength, float by)
        {
            if (!from.IsLed && !goal.pose.IsLed) return;
            for (int i = 0; i < PoseSolver.LedMuscles.Length; i++)
            {
                if (PoseSolver.LedMuscles[i] < 0) continue;
                int like = _like[PoseSolver.LedMuscles[i]];
                float share = strength[like] * goal.has[like] * by;
                if (share != 0f) pose.SetLed(i, share == 1f ? goal.pose.Led(i) : from.Led(i) + (goal.pose.Led(i) - from.Led(i)) * share);
            }
        }

        private bool BlendExtras(PoseData pose, PoseData from, PoseGoal goal, PoseMask strength, float by)
        {
            bool any = false;
            var extras = goal.pose.extras;
            for (int i = 0; i < extras.Count; i++)
            {
                string path = extras[i].path;
                float share = strength.Extra(path) * goal.has.Extra(path) * by;
                if (share == 0f || !(Rig.Find(path) is Link link) || link.IsHuman) continue;
                any = true;
                if (share == 1f)
                {
                    if (i < goal.listed) pose.SetExtra(path, extras[i].rotation);
                    else pose.RemoveExtra(path);
                    continue;
                }
                int at = from.IndexOf(path);
                pose.SetExtra(path, Between(at >= 0 ? from.extras[at].rotation : link.Rotation, extras[i].rotation, share));
            }
            return any;
        }

        private static Quaternion Between(Quaternion a, Quaternion b, float share)
        {
            // The short way round.
            if (Quaternion.Dot(a, b) < 0f) b = new Quaternion(-b.x, -b.y, -b.z, -b.w);
            return Quaternion.SlerpUnclamped(a, b, share).normalized;
        }

        /// <summary>The limbs not among these stay exactly as they are; but a pin on a bone is looked after, as that may have moved.</summary>
        private void LeaveStill(int touched)
        {
            _still = 0;
            for (int limb = 0; limb < 4; limb++)
                if ((touched & Bit(limb)) == 0 && !HeldOn(limb, out _, out _)) _still |= Bit(limb);
        }

        private int[] Likes()
        {
            var like = new int[Humanoid.MuscleCount];
            for (int m = 0; m < like.Length; m++)
            {
                var bone = PoseMask.Parts.BoneOf[m];
                if (bone == HumanBodyBones.UpperChest && Rig[bone] == null) bone = HumanBodyBones.Chest;
                if (bone == HumanBodyBones.Chest && Rig[bone] == null) bone = HumanBodyBones.Spine;
                if (bone == HumanBodyBones.Neck && Rig[bone] == null) bone = HumanBodyBones.Head;
                like[m] = bone == PoseMask.Parts.BoneOf[m] ? m : Array.IndexOf(PoseMask.Parts.BoneOf, bone);
            }
            return like;
        }
    }
}
