using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// The strands beside one that is pulled go along (<see cref="PoseStage.ChainsFollow"/>): a skirt pulled outward widens, pulled
    /// to the side all of it swings there. Those of the same clothes, of the same kind and on the same part of the body, that show.
    /// </summary>
    internal sealed partial class PoseActor
    {
        private sealed class Neighbour
        {
            /// <summary>The joint it is pulled by, as far down the strand as the one the user pulls is down theirs.</summary>
            public Link Link;
            public Pull Pull;
            public List<Link> Strand;
            /// <summary>How far it goes along, 0 … 1, and what makes its way outward of that of the pulled one, in the T-pose.</summary>
            public float Weight;
            public Vector3 Fan;
            /// <summary>From its root to that joint along the strand.</summary>
            public float Length;
            /// <summary>With Symmetry the one on the other side, when that is a neighbour too. One of them is worked out for both.</summary>
            public Neighbour Twin;
            public bool Led;
            /// <summary>With Symmetry: it has no other side, so it stays in the middle.</summary>
            public bool Middle;
            /// <summary>Symmetry turns the bones on the other side.</summary>
            public bool Mirrors;
        }

        /// <summary>Of the strand pulled now, from the press on.</summary>
        private readonly List<Neighbour> _neighbours = new List<Neighbour>();
        /// <summary>By the first link and the one it is pulled by. Other than in <see cref="_pulls"/> a strand here begins where its chain does.</summary>
        private readonly Dictionary<(int, int), Pull> _pullsBeside = new Dictionary<(int, int), Pull>();
        /// <summary>What they hang around; null without.</summary>
        private Link _ringBody;
        /// <summary>Outward where the pulled one hangs, in the T-pose.</summary>
        private Vector3 _ringOut;
        /// <summary>The pulled strand when it was taken hold of: from its root to its handle, how long it is there, and its longest bone.</summary>
        private Vector3 _pulledFrom;
        private float _pulledLength, _pulledBone;
        private StrandSwing _swing;

        /// <summary>How far a chain goes along with the one that is being pulled, 0 … 1.</summary>
        public float FollowOf(ExtraChain chain)
        {
            if (_neighbours.Count == 0 || !Stage.IsUnderWay(this, "bend")) return 0f;
            foreach (var each in _neighbours)
                foreach (var link in each.Strand)
                    if (link.Chain == chain) return each.Twin != null ? Mathf.Max(each.Weight, each.Twin.Weight) : each.Weight;
            return 0f;
        }

        // ── Who goes along ──

        /// <summary>At the press: the strands that will go along, and how far each.</summary>
        private void FindNeighbours(Link link, Pull pull)
        {
            _neighbours.Clear();
            _swing = default;
            if (Stage.ChainsFollow <= 0f || link.Chain?.Group == null) return;
            var top = pull.Turns[0];
            var own = Rig.StrandFrom(top);
            _pulledFrom = HandleOf(link, pull) - top.Copy.position;
            _pulledLength = LengthOf(link, pull, out _pulledBone);
            if (_pulledLength < 1e-6f || _pulledFrom.magnitude < 1e-6f * _pulledLength) return;

            // What turns already, by the mouse or as its mirror image, and all that hangs on it; and what the pulled one hangs on, which would take it away from the mouse.
            bool mirrors = Stage.Symmetry && Stage.SymmetryExtras;
            var moved = new HashSet<int>(pull.Own);
            var above = new HashSet<int>();
            foreach (var each in own)
            {
                moved.Add(each.Index);
                if (mirrors && Rig.PartnerOf(each) is Link other) moved.Add(other.Index);
            }
            for (var each = top.Parent; each != null && !each.IsBody; each = each.Parent) above.Add(each.Index);

            float part = pull.ByTip || !own.Contains(link) ? 1f : PartsOf(own)[own.IndexOf(link)];
            var trunk = TrunkOf(pull.Body);
            var chains = new List<ExtraChain>(link.Chain.Group.Chains);
            chains.Sort((a, b) => a.Bones[0].CompareTo(b.Bones[0]));
            var found = new List<Neighbour>();
            bool onTrunk = pull.Body == trunk;
            foreach (var chain in chains)
            {
                var first = Rig.Links[chain.Bones[0]];
                if (!chain.Shown || Hangs(first, moved)) continue;
                // On one bone made for them they are of one kind, whatever they are called; but not an ornament beside them, nor the single bones of a thing with moving parts.
                bool together = first.Parent == top.Parent && top.Parent != null && !top.Parent.IsBody && chain.Bones.Length > 1 && top.Chain.Bones.Length > 1;
                if (together ? ExtraSorter.IsTiedOn(top.Chain, chain) : !ExtraSorter.IsAlike(top.Chain, chain)) continue;
                var strand = Rig.StrandFrom(first);
                if (strand.Exists(l => above.Contains(l.Index))) continue;
                var neighbour = new Neighbour { Strand = strand, Link = JointAt(strand, part) };
                neighbour.Pull = PullBeside(first, neighbour.Link);
                if (!neighbour.Pull.Works || TrunkOf(neighbour.Pull.Body) != trunk) continue;
                neighbour.Length = LengthOf(neighbour.Link, neighbour.Pull, out _);
                onTrunk |= neighbour.Pull.Body == trunk;
                found.Add(neighbour);
                foreach (var each in strand) moved.Add(each.Index);
            }
            // The sides of a skirt may hang on the legs; ribbons around each leg are none of the other leg's.
            if (!onTrunk) found.RemoveAll(n => n.Pull.Body != pull.Body);
            if (found.Count == 0) return;
            _ringBody = found.Exists(n => n.Pull.Body != pull.Body) ? trunk : pull.Body;

            var at = new List<Vector3>(found.Count + 1) { PlaceOf(own) };
            foreach (var each in found) at.Add(PlaceOf(each.Strand));
            AxisOf(_ringBody, at[0], out var centre, out var axis);
            Link First(int i) => i == 0 ? top : found[i - 1].Strand[0];
            var row = new StrandRow(at, 0, Stage.ChainsFollow, (a, b) => Rig.PartnerOf(First(a)) == First(b), centre, axis);
            _ringOut = row.Outward;
            for (int i = 0; i < found.Count; i++)
            {
                found[i].Weight = row.Weight[i + 1];
                found[i].Fan = row.Fan[i + 1];
                Vector3 off = at[i + 1] - centre;
                off.y = 0f;
                found[i].Middle = mirrors && Mathf.Abs(off.x) < 0.25f * off.magnitude;
            }
            if (mirrors) Pair(found, moved, above, Rig.PartnerOf(top) != null);
            found.RemoveAll(n => n.Weight <= 0f && !(n.Twin?.Weight > 0f));
            foreach (var each in found) each.Pull.Chain.Release();
            _neighbours.AddRange(found);
        }

        /// <summary>With Symmetry: which of them are each other's mirror images.</summary>
        private void Pair(List<Neighbour> found, HashSet<int> moved, HashSet<int> above, bool sided)
        {
            foreach (var each in found)
            {
                var partner = Rig.PartnerOf(each.Strand[0]);
                each.Middle &= partner == null && sided;
                if (partner == null || each.Twin != null) continue;
                each.Twin = found.Find(n => n != each && n.Strand[0] == partner);
                if (each.Twin == null)
                {
                    // What is hidden stays as it is.
                    each.Mirrors = partner.Chain != null && partner.Chain.Shown && !moved.Contains(partner.Index) && !above.Contains(partner.Index);
                    continue;
                }
                each.Twin.Twin = each;
                var led = each.Twin.Weight > each.Weight ? each : each.Twin;
                led.Led = true;
                led.Twin.Mirrors = true;
            }
        }

        /// <summary>Whether a link is one of these, or hangs on one through other extra bones.</summary>
        private static bool Hangs(Link link, HashSet<int> on)
        {
            for (var each = link; each != null && !each.IsBody; each = each.Parent)
                if (on.Contains(each.Index)) return true;
            return false;
        }

        /// <summary>What a part of the body stands for: an upper leg or a shoulder for the trunk it is on, others for themselves.</summary>
        private Link TrunkOf(Link body) =>
            body?.Parent != null && body.Parent.IsBody && Rig.SideOf(body) >= 0 && Rig.SideOf(body.Parent) < 0 ? body.Parent : body;

        private Pull PullBeside(Link first, Link link)
        {
            var key = (first.Index, link.Index);
            if (!_pullsBeside.TryGetValue(key, out var pull)) _pullsBeside.Add(key, pull = FindPull(link, first));
            return pull;
        }

        /// <summary>How far along a strand its joints are, and after them its tip; parts of its length.</summary>
        private static float[] PartsOf(List<Link> strand)
        {
            var parts = new float[strand.Count + 1];
            for (int i = 1; i < strand.Count; i++) parts[i] = parts[i - 1] + (strand[i].Copy.position - strand[i - 1].Copy.position).magnitude;
            var last = strand[strand.Count - 1];
            parts[strand.Count] = parts[strand.Count - 1] + (FindTip(last, strand.Count > 1, out var tip) ? (last.Copy.TransformPoint(tip) - last.Copy.position).magnitude : 0f);
            for (int i = 1; i <= strand.Count; i++) parts[i] /= Mathf.Max(parts[strand.Count], 1e-6f);
            return parts;
        }

        /// <summary>The joint to pull a strand by that is about so far along it. The last one is pulled by its tip.</summary>
        private static Link JointAt(List<Link> strand, float part)
        {
            int last = strand.Count - 1, best = last;
            if (part >= 1f) return strand[last];
            var parts = PartsOf(strand);
            float off = 1f - part;
            for (int i = 1; i < last; i++)
            {
                if (Mathf.Abs(parts[i] - part) >= off) continue;
                off = Mathf.Abs(parts[i] - part);
                best = i;
            }
            return strand[best];
        }

        private float LengthOf(Link link, Pull pull, out float longest)
        {
            float length = longest = 0f;
            for (int i = 0; i < pull.Turns.Count; i++)
            {
                float bone = ((i + 1 < pull.Turns.Count ? pull.Turns[i + 1].Copy.position : HandleOf(link, pull)) - pull.Turns[i].Copy.position).magnitude;
                length += bone;
                longest = Mathf.Max(longest, bone);
            }
            return length;
        }

        /// <summary>Where a strand is rooted, in the T-pose: a fifth down its length, as the roots of hair may all be in one place.</summary>
        private Vector3 PlaceOf(List<Link> strand)
        {
            float length = 0f;
            for (int i = 1; i < strand.Count; i++) length += (Rig.RestOf(strand[i]) - Rig.RestOf(strand[i - 1])).magnitude;
            float left = length * 0.2f;
            for (int i = 1; i < strand.Count; i++)
            {
                Vector3 from = Rig.RestOf(strand[i - 1]), to = Rig.RestOf(strand[i]);
                float bone = (to - from).magnitude;
                if (bone >= left && bone > 0f) return Vector3.Lerp(from, to, left / bone);
                left -= bone;
            }
            return Rig.RestOf(strand[0]);
        }

        /// <summary>The line through a part of the body, in the T-pose: along an arm or a leg, up the trunk. Zero without a body.</summary>
        private void AxisOf(Link body, Vector3 near, out Vector3 centre, out Vector3 axis)
        {
            centre = axis = Vector3.zero;
            if (body == null) return;
            centre = Rig.RestOf(body);
            axis = Vector3.up;
            float least = float.MaxValue;
            foreach (var each in LimbsOf(body))
            {
                Vector3 bone = Rig.RestOf(each) - centre;
                if (bone.sqrMagnitude < 1e-8f) continue;
                float off = (centre + bone * Mathf.Clamp01(Vector3.Dot(near - centre, bone) / bone.sqrMagnitude) - near).sqrMagnitude;
                if (off >= least) continue;
                least = off;
                axis = bone.normalized;
            }
        }

        // ── How they go ──

        /// <summary>
        /// Bends the neighbours for the pulled one's handle at a point, each from how it hung at the press. They swing as that one does,
        /// by a part of the angle: toward their own outside as far as it goes outward, and else all to the same side. And they are drawn
        /// in or out by the same part of their length. Part of the edit under way.
        /// </summary>
        private void BendNeighbours(Pull pulled, Vector3 target)
        {
            if (_neighbours.Count == 0) return;
            Vector3 hand = target - pulled.Turns[0].Copy.position, from = _pulledFrom.normalized;
            _swing.Go(from, hand, _pulledLength);
            // A strand of one bone gets neither shorter nor longer, one with a long bone among short ones not by much.
            float was = _pulledFrom.magnitude / _pulledLength, now = Mathf.Clamp(hand.magnitude / _pulledLength, Mathf.Max(0f, 2f * _pulledBone / _pulledLength - 1f), 1f);
            float drawn = now < was ? now / was - 1f : Mathf.Min(1f, (now - was) / Mathf.Max(1f - was, 1e-3f));

            var turned = _ringBody != null ? Rig.SinceTPose(_ringBody) : Quaternion.identity;
            float outward = Mathf.Max(0f, Vector3.Dot(_swing.Toward, turned * _ringOut));
            Vector3 across = turned * Vector3.right;
            Vector3 Mirrored(Vector3 way) => way - across * (2f * Vector3.Dot(way, across));
            Vector3 Swung(Neighbour each)
            {
                Vector3 way = (HandleOf(each.Link, each.Pull) - each.Pull.Turns[0].Copy.position).normalized, toward = Vector3.ClampMagnitude(_swing.Toward + turned * each.Fan * outward, 1f);
                return (toward - way * Vector3.Dot(toward, way)) * (_swing.By * each.Weight);
            }
            foreach (var each in _neighbours)
            {
                if (each.Led) continue;
                Vector3 root = each.Pull.Turns[0].Copy.position, tip = HandleOf(each.Link, each.Pull), way = tip - root, swung = Swung(each);
                float length = way.magnitude, weight = each.Weight;
                if (length < 1e-6f * each.Length || each.Length <= 0f) continue;
                way /= length;
                if (each.Twin != null)
                {
                    // Pulled from its own side and, by the mirror image of the hand, from the other one: the nearer one counts more.
                    float other = each.Twin.Weight, both = weight + other;
                    swung = (swung * weight + Mirrored(Swung(each.Twin)) * other) / both;
                    weight = (weight * weight + other * other) / both;
                }
                else if (each.Middle) swung = (swung + Mirrored(swung)) * 0.5f;
                swung -= way * Vector3.Dot(swung, way);
                float by = swung.magnitude;
                if (by > 1e-7f) way = way * Mathf.Cos(by) + swung / by * Mathf.Sin(by);
                length += drawn < 0f ? drawn * weight * length : drawn * weight * Mathf.Max(0f, each.Length - length);
                Vector3 to = root + way * length;
                if ((to - tip).sqrMagnitude > 1e-12f) Bend(each.Link, each.Pull, to, each.Mirrors);
            }
        }
    }
}
