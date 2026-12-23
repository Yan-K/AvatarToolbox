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
        /// <summary>The edits of a mix; any other one ends it.</summary>
        internal const string kMix = "mix", kMixSource = "mix source", kMixWeight = "mix weight", kMixList = "mix list";
        /// <summary>Limbs as bits that a <see cref="Blend"/> neither changed nor carried along: their pins need no solving.</summary>
        private int _still;
        /// <summary>What the layers of a mix before the next one have made.</summary>
        private readonly PoseData _between = new PoseData();
        /// <summary>Per muscle the one whose strength counts for it: of bones the avatar lacks, that of the bone Unity folds them into.</summary>
        private int[] _like;
        /// <summary>The start pose, for the time of a drag (<see cref="Exaggerate"/>).</summary>
        private PoseGoal _start;

        /// <summary>After an edit of this character, its Undo step made: what went on before it is done.</summary>
        internal void Edited(bool mixing)
        {
            var data = Data;
            if (!mixing) data.mix.End();
            data.lost.on = false;
        }

        // ── Mix ──

        internal static bool IsMix(string act) => act != null && act.StartsWith(kMix, StringComparison.Ordinal);

        /// <summary>Whether a mix is under way. Any other edit of the character ends it.</summary>
        public bool IsMixing => Data.mix.on;
        /// <summary>What is mixed in, one after the other; none without a mix. Only to read, and anew each time: Undo and a script reload put others in their place.</summary>
        public IReadOnlyList<MixLayer> MixLayers => Data.mix.on ? Data.mix.layers : (IReadOnlyList<MixLayer>)Array.Empty<MixLayer>();
        /// <summary>Of the first one: whether it is mirrored, how much of it each part has, and which source it is.</summary>
        public bool IsMixMirrored => Data.mix.layers[0].mirrored;
        public PoseMask MixStrength => Data.mix.layers[0].strength;
        public SourceTag MixSource => Data.mix.layers[0].tag;

        private MixLayer LayerAt(int i) => i >= 0 && i < MixLayers.Count ? MixLayers[i] : null;

        /// <summary>
        /// Begins a mix with one source, all strengths at 0. Nothing changes yet, and there is nothing to undo. A mix that was
        /// under way is kept as it is. False without a source.
        /// </summary>
        public bool StartMix(PoseSource source, bool mirrored = false)
        {
            if (source == null) return false;
            Stage.End();
            BeginMix();
            Data.mix.layers.Add(LayerOf(source, mirrored));
            Rig.Set(Pose);
            return true;
        }

        /// <summary>Mixes sources in on top of those that are there, all of each; the first ones begin the mix. One Undo step. False without any.</summary>
        public bool AddMix(IReadOnlyList<PoseSource> sources)
        {
            if (sources.Count == 0) return false;
            Stage.End();
            Begin(kMixList, 0, "Add to Mix");
            if (!Data.mix.on) BeginMix();
            for (int i = 0; i < sources.Count; i++)
            {
                var layer = LayerOf(sources[i], false);
                layer.strength.Set(BodyPart.All, 1f);
                Data.mix.layers.Add(layer);
            }
            Mixed();
            Stage.End();
            return true;
        }

        /// <summary>Takes a source out again. Without the last one the mix is over, and all as before it.</summary>
        public void RemoveMix(int layer)
        {
            if (LayerAt(layer) == null) return;
            Stage.End();
            Begin(kMixList, 0, "Remove from Mix");
            Data.mix.layers.RemoveAt(layer);
            Mixed();
            Stage.End();
            if (Data.mix.layers.Count > 0) return;
            Data.mix.End();
            Stage.Repaint();
        }

        /// <summary>Puts a source in another place of the order.</summary>
        public void MoveMix(int from, int to)
        {
            if (from == to || LayerAt(from) == null || LayerAt(to) == null) return;
            Stage.End();
            Begin(kMixList, 0, "Reorder Mix");
            var layers = Data.mix.layers;
            var moved = layers[from];
            layers.RemoveAt(from);
            layers.Insert(to, moved);
            Mixed();
            Stage.End();
        }

        /// <summary>How much of a source its parts get, all alike: 0 none … 1 all. One Undo step per drag.</summary>
        public void SetMixWeight(int layer, float weight)
        {
            if (LayerAt(layer) == null) return;
            Begin(kMixWeight, layer, "Mix Strength");
            LayerAt(layer).weight = weight;
            Mixed();
        }

        /// <summary>Which parts a source is for.</summary>
        public void SetMixParts(int layer, PoseMask parts)
        {
            if (LayerAt(layer) == null) return;
            Stage.End();
            Begin(kMix, layer, "Mix Parts");
            LayerAt(layer).strength.CopyFrom(parts);
            Mixed();
            Stage.End();
        }

        /// <summary>
        /// Takes another source in place of one, or another frame of its clip: the strengths stay, left ↔ right too, and it is
        /// worked out anew from the pose the mix began on. One Undo step, also while a frame is dragged, until
        /// <see cref="PoseStage.End"/>. False, and nothing changes, without a source or a mix.
        /// </summary>
        public bool ChangeSource(PoseSource source, int layer = 0)
        {
            if (source == null || LayerAt(layer) == null) return false;
            Begin(kMixSource, layer, "Mix Source");
            var changed = LayerAt(layer);
            changed.tag = source.Tag;
            MakeReady(changed.source, source);
            MakeGoal(changed);
            if (changed.Shows)
            {
                Mixed();
                return true;
            }
            // Nothing of it shows yet, so it makes nothing unsaved either.
            Rig.Set(Pose);
            Stage.Repaint();
            return true;
        }

        /// <summary>How much of a source some parts get: 0 none … 1 all. Other parts keep their strength. One Undo step per drag.</summary>
        public void Mix(BodyPart parts, float strength, int layer = 0)
        {
            if (LayerAt(layer) == null) return;
            Begin(kMix, unchecked((int)parts + layer * 397), "Mix Pose");
            LayerAt(layer).strength.Set(parts, strength);
            Mixed();
        }

        /// <summary>The same for single bones and the like: for all that <paramref name="parts"/> is about.</summary>
        public void Mix(PoseMask parts, float strength, int layer = 0)
        {
            if (LayerAt(layer) == null) return;
            Begin(kMix, layer, "Mix Pose");
            LayerAt(layer).strength.Set(parts, strength);
            Mixed();
        }

        /// <summary>Takes a source left ↔ right, or as it is again. The strengths stay with the parts of this character.</summary>
        public void MirrorMix(bool on, int layer = 0)
        {
            if (LayerAt(layer) == null || LayerAt(layer).mirrored == on) return;
            Stage.End();
            // Without any strength it changes no pose.
            bool shows = LayerAt(layer).Shows;
            if (shows) Begin(kMix, layer, "Mirror Mix");
            var turned = LayerAt(layer);
            turned.mirrored = on;
            MakeGoal(turned);
            if (shows) Mixed();
            else
            {
                Rig.Set(Pose);
                Stage.Repaint();
            }
            Stage.End();
        }

        /// <summary>Done with the mix: the pose stays as it is. One Undo step, which brings the mix back to go on with.</summary>
        public void ApplyMix()
        {
            if (!IsMixing) return;
            Stage.Record("Apply Mix");
            Data.mix.End();
            if (Data.edited) Stage.Due(this);
            Stage.Repaint();
        }

        /// <summary>The same without an Undo step, where something else has settled it.</summary>
        public void EndMix()
        {
            Stage.End();
            Data.mix.End();
        }

        /// <summary>Back to what the character was like before the mix: a drag under way leaves nothing, the steps before it stay in Undo.</summary>
        public void CancelMix()
        {
            if (Stage.IsMixing(this)) Stage.Cancel();
            if (!Data.mix.on) return;
            if (Data.mix.Shows)
            {
                Begin(kMixList, 0, "Cancel Mix");
                Data.mix.layers.Clear();
                Mixed();
            }
            EndMix();
            Stage.Repaint();
        }

        private void BeginMix()
        {
            var data = Data;
            var mix = data.mix;
            mix.End();
            mix.on = true;
            mix.from.CopyFrom(data.pose);
            Array.Copy(data.pins, mix.pins, 4);
            mix.aimEyes = data.aimEyes;
            mix.gazed = data.gazed;
            mix.edited = data.edited;
            Rig.Set(data.pose);
            mix.hips = Rig.Hips.position;
            mix.hipsTurn = Rig.Hips.rotation;
        }

        private MixLayer LayerOf(PoseSource source, bool mirrored)
        {
            var layer = new MixLayer { tag = source.Tag, mirrored = mirrored };
            MakeReady(layer.source, source);
            MakeGoal(layer);
            return layer;
        }

        /// <summary>The pose by all of the mix, within an edit. Always from what it began on, so nothing adds up.</summary>
        private void Mixed()
        {
            var data = Data;
            var mix = data.mix;
            Array.Copy(mix.pins, data.pins, 4);
            data.aimEyes = mix.aimEyes;
            data.gazed = mix.gazed;
            if (Stage.ShouldersFollow > 0f)
            {
                // The collarbones go on from how they leaned before the mix, not before this drag.
                Rig.Set(mix.from);
                MeasureLean();
            }
            data.pose.CopyFrom(mix.from);
            Vector3 hips = mix.hips;
            Quaternion turn = mix.hipsTurn;
            int moved = 0, touched = 0;
            bool shows = false;
            foreach (var layer in mix.layers)
            {
                if (!layer.Shows) continue;
                shows = true;
                _between.CopyFrom(data.pose);
                var (bent, also) = Blend(_between, ref hips, ref turn, layer.goal, layer.strength, layer.weight);
                moved |= bent;
                touched |= also;
            }
            if (!shows) Rig.Set(data.pose);
            LeaveStill(touched);
            Finish(-1, moved);
            if (shows) return;
            // All is as it was before the mix.
            data.edited = mix.edited;
            Stage.Repaint();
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
                MakeReady(_start, PoseSource.Of(this, PoseOrigin.Start));
                Measure(_start);
            }
            Data.aimEyes = _restFrom.aims;
            Data.gazed = _restFrom.gazed;
            var (moved, touched) = Blend(_from, ref hips, ref turn, _start, parts, -amount);
            int side = parts.Side;
            // What Symmetry copies to the other side isn't known yet.
            LeaveStill(Stage.Symmetry && side >= 0 ? kLimbs : touched);
            Finish(side, moved);
        }

        // ── Paste and reset: parts of another pose at once ──

        /// <summary>Takes parts of a source over, mirrored if asked (the parts are this character's): an edit of its own.</summary>
        public void Take(PoseSource source, PoseMask parts, bool mirrored, string undo)
        {
            var goal = GoalOf(source, mirrored);
            Whole(undo, () => TakeOver(goal, parts));
        }

        /// <summary>
        /// Puts parts back to how they were loaded, to the T-pose, the bind pose or the scene. The clip and the start stay. What
        /// comes out as it was loaded or saved last isn't unsaved, nor is one without a clip that stands as in the scene. While a clip
        /// is animated in the Animation window or the Timeline only what that has isn't. An unsaved pose that all of it goes over stays
        /// at hand (<see cref="BringBack"/>), also through more resets.
        /// </summary>
        public void Reset(PoseMask parts, PoseOrigin to = PoseOrigin.Start, string undo = "Reset Pose")
        {
            var source = PoseSource.Of(this, to);
            var goal = GoalOf(source, false);
            bool whole = parts.IsWhole, lost = false;
            Whole(undo, () =>
            {
                if (whole) Data.KeepLost();
                lost = whole && HasLost;
                int moved = TakeOver(goal, parts);
                // Eyes put back take back what they have turned the head.
                if (_restFrom.gazed && !Data.gazed) Solver.Unlead(Pose);
                return moved;
            }, () =>
            {
                var data = Data;
                data.lost.on = lost && !IsIn(data.lost.pose);
                data.reset = whole;
                data.edited = IsKeyed(data.saved) is bool keyed ? !keyed : !IsIn(data.saved) && !(data.clip == null && (to == PoseOrigin.Scene && IsIn(source.Pose) || Rig.StandsAsInScene()));
            });
        }

        private PoseGoal GoalOf(PoseSource source, bool mirrored)
        {
            var goal = new PoseGoal();
            MakeReady(goal, source);
            if (mirrored) Mirror(goal);
            Measure(goal);
            return goal;
        }

        /// <summary>Within an edit: parts of a goal, all of the way. Returns the limbs it changes, as bits.</summary>
        private int TakeOver(PoseGoal goal, PoseMask parts)
        {
            Rig.Set(Pose);
            Vector3 hips = Rig.Hips.position;
            Quaternion turn = Rig.Hips.rotation;
            var (moved, touched) = Blend(_from, ref hips, ref turn, goal, parts, 1f);
            LeaveStill(touched);
            return moved;
        }

        /// <summary>Whether the character is in a pose, but for rounding. An extra bone that a pose doesn't list is at rest in it.</summary>
        private bool IsIn(PoseData pose)
        {
            return Pose.IsClose(pose) && Covers(Pose, pose) && Covers(pose, Pose);

            bool Covers(PoseData a, PoseData b)
            {
                foreach (var extra in a.extras)
                {
                    if (!(Rig.Find(extra.path) is Link link) || link.IsHuman) continue;
                    int at = b.IndexOf(extra.path);
                    if (Quaternion.Angle(extra.rotation, at >= 0 ? b.extras[at].rotation : link.Rotation) >= 0.2f) return false;
                }
                return true;
            }
        }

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

        /// <summary>Whether another pose was loaded over an unsaved one, or all of it reset, and nothing was edited since: <see cref="BringBack"/> has it.</summary>
        public bool HasLost => Data.lost.on;
        /// <summary>The user doesn't want it back.</summary>
        public void ForgetLost() => Data.lost.on = false;

        /// <summary>The pose that was loaded over, with its clip, its start and its pins; what was loaded instead goes.</summary>
        public void BringBack()
        {
            if (!HasLost) return;
            Stage.Record("Bring Back Pose");
            var data = Data;
            data.mix.End();
            data.lost.GiveTo(data);
            data.saved.CopyFrom(data.lostSaved);
            data.reset = false;
            // Its clip may have been written since.
            Stage.Doc.Settle();
            Stage.Refresh(this);
            Stage.Due();
        }

        // ── How it is worked out ──

        /// <summary>Copies a source for this character. The hips are measured later.</summary>
        private void MakeReady(PoseGoal goal, PoseSource source)
        {
            goal.pose.CopyFrom(source.Pose);
            goal.has.CopyFrom(source.Has);
            goal.rests = false;
            goal.unknown.Clear();
            foreach (var link in Rig.Links)
            {
                if (link.IsHuman) continue;
                if (source.Rests(link.Path)) goal.rests = true;
                else goal.unknown.Add(link.Path);
            }
            if (!goal.rests) goal.unknown.Clear();
        }

        /// <summary>A layer's goal from its source: mirrored if that is on, and measured. The copy then stands in it.</summary>
        private void MakeGoal(MixLayer layer)
        {
            layer.goal.CopyFrom(layer.source);
            if (layer.mirrored) Mirror(layer.goal);
            Measure(layer.goal);
        }

        private void Mirror(PoseGoal goal)
        {
            Mirror(goal.pose);
            goal.has.Mirror(Rig);
            for (int i = 0; i < goal.unknown.Count; i++)
                if (Rig.PartnerOf(Rig.Find(goal.unknown[i])) is Link partner) goal.unknown[i] = partner.Path;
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
        /// has none keeps its exact values. The hips given are where they are then. Returns limbs as bits: those changed, and with
        /// them those that were only carried along (<see cref="LeaveStill"/>).
        /// </summary>
        private (int moved, int touched) Blend(PoseData from, ref Vector3 hips, ref Quaternion turn, PoseGoal goal, PoseMask strength, float by)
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
            if (eyes) data.aimEyes = data.gazed = false;

            Rig.Set(pose);
            if (!any) return default;
            if (all && place == 1f && way == 1f)
            {
                pose.bodyPosition = goal.pose.bodyPosition;
                pose.bodyRotation = goal.pose.bodyRotation;
                Rig.Set(pose);
            }
            else Rig.Settle(pose, hips, turn);
            return (moved, moved | carried);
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
                int at = from.IndexOf(path);
                pose.SetExtra(path, share == 1f ? extras[i].rotation : Between(at >= 0 ? from.extras[at].rotation : link.Rotation, extras[i].rotation, share));
            }
            // Those turned here that stand as in the scene there.
            for (int i = 0; goal.rests && i < from.extras.Count; i++)
            {
                string path = from.extras[i].path;
                float share = strength.Extra(path) * goal.has.Extra(path) * by;
                if (share == 0f || goal.pose.IndexOf(path) >= 0 || goal.unknown.Contains(path) || !(Rig.Find(path) is Link link) || link.IsHuman) continue;
                any = true;
                if (share == 1f) pose.RemoveExtra(path);
                else pose.SetExtra(path, Between(from.extras[i].rotation, link.Rotation, share));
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
