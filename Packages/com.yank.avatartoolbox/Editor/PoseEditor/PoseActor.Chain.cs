using System.Collections.Generic;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>Pulling on a strand of extra bones (hair, a tail, a ribbon): those above the joint that is pulled bend along.</summary>
    internal sealed partial class PoseActor
    {
        /// <summary>What pulling on an extra bone turns, and by what point it is pulled.</summary>
        private sealed class Pull
        {
            /// <summary>The bones that turn, the one nearest to the body first.</summary>
            public readonly List<Link> Turns = new List<Link>();
            /// <summary>Their indices.</summary>
            public readonly List<int> Own = new List<int>();
            /// <summary>The last one of them is the strand's end: it is pulled by its tip, which is this far from it, in its own space.</summary>
            public bool ByTip;
            public Vector3 Tip;
            public bool Works;
            /// <summary>The part of the body it hangs on, or null, and the parts that one goes on to.</summary>
            public Link Body;
            public readonly List<Link> Limbs = new List<Link>();
            /// <summary>Each strand has its own: it remembers what it did since it was taken hold of.</summary>
            public readonly PoseChain Chain = new PoseChain();
        }

        /// <summary>By the link's index. A rig's strands never change.</summary>
        private readonly Dictionary<int, Pull> _pulls = new Dictionary<int, Pull>();

        /// <summary>
        /// Whether the Move tool does something with a joint. Of the extra bones: the end of a strand, and each joint that has
        /// another one of its strand above it. Not a strand of a single bone without anything that shows where it ends.
        /// </summary>
        public bool CanMove(Link link) => link != null && (link.IsHuman ? CanMove(link.Bone) : link.Chain != null && !link.IsBody && PullOf(link).Works);

        /// <summary>Where a joint's Move handle sits (avatar space): at the end of a strand its tip.</summary>
        public Vector3 HandleOf(Link link)
        {
            if (link.IsHuman) return HandleOf(link.Bone);
            if (link.Chain == null || link.IsBody) return link.Copy.position;
            return HandleOf(link, PullOf(link));
        }

        private static Vector3 HandleOf(Link link, Pull pull) => pull.ByTip ? link.Copy.TransformPoint(pull.Tip) : link.Copy.position;

        /// <summary>
        /// Moves a joint's handle to a point (avatar space). Extra bones: the strand bends from its root on, its bones stay as
        /// long as they are, and <see cref="PoseStage.Softness"/> says how it does so; further away than it is long, it points there.
        /// A strand that branches off another one bends by itself, and what hangs on the bones that turn goes along. With Symmetry
        /// for the extra bones the strand on the other side bends like its mirror image. With <see cref="PoseStage.ChainsFollow"/> those
        /// beside it go along.
        /// </summary>
        public void Move(Link link, Vector3 target)
        {
            if (!CanMove(link)) return;
            if (link.IsHuman)
            {
                Move(link.Bone, target);
                return;
            }
            var pull = PullOf(link);
            bool goesOn = Stage.GoesOn(this, "bend", link.Index);
            Begin("bend", link.Index);
            if (!goesOn)
            {
                pull.Chain.Release();
                FindNeighbours(link, pull);
            }
            if ((HandleOf(link) - target).sqrMagnitude > 1e-12f)
            {
                BendNeighbours(pull, target);
                Bend(link, pull, target);
            }
            Finish(-1, 0);
        }

        /// <summary>Bends any strand, as it stands, so that the handle of its last joint comes to a target, and with Symmetry the one on the other side. Part of the edit under way.</summary>
        private void Bend(Link link, Pull pull, Vector3 target, bool mirrors = true)
        {
            var chain = pull.Chain;
            chain.Clear();
            foreach (var each in pull.Turns) chain.Add(each.Copy.position);
            chain.Add(HandleOf(link, pull));
            chain.Reach(target, BodyBy(pull), Stage.Softness);
            for (int i = 0; i < pull.Turns.Count; i++)
            {
                var each = pull.Turns[i];
                if (i == 0)
                {
                    var turn = chain.First;
                    if (turn.x * turn.x + turn.y * turn.y + turn.z * turn.z > 1e-14f) Put(each, turn * each.Copy.rotation);
                    continue;
                }
                // The ones above have turned it along already.
                Vector3 next = i + 1 < pull.Turns.Count ? pull.Turns[i + 1].Copy.position : HandleOf(link, pull);
                Vector3 was = (next - each.Copy.position).normalized, way = (chain[i + 1] - chain[i]).normalized;
                if (was == Vector3.zero || way == Vector3.zero || (was - way).sqrMagnitude < 1e-13f) continue;
                Put(each, Quaternion.FromToRotation(was, way) * each.Copy.rotation);
            }
            if (!mirrors || !Stage.Symmetry || !Stage.SymmetryExtras) return;
            foreach (var each in pull.Turns)
                if (Pose.IndexOf(each.Path) >= 0) TurnPartner(each, pull.Own);
        }

        private Pull PullOf(Link link)
        {
            if (!_pulls.TryGetValue(link.Index, out var pull)) _pulls.Add(link.Index, pull = FindPull(link));
            return pull;
        }

        /// <param name="top">Where the strand begins, or null: as high up as it goes.</param>
        private Pull FindPull(Link link, Link top = null)
        {
            var pull = new Pull();
            var strand = Rig.ChainOf(link);
            for (var each = link; each != null && strand.Contains(each.Index); each = each == top ? null : each.Parent) pull.Turns.Add(each);
            pull.Turns.Reverse();
            pull.ByTip = !strand.Exists(i => Rig.Links[i].Parent == link);
            if (pull.ByTip) pull.Works = FindTip(link, pull.Turns.Count > 1, out pull.Tip);
            else
            {
                pull.Turns.RemoveAt(pull.Turns.Count - 1);
                pull.Works = pull.Turns.Count > 0;
            }
            foreach (var each in pull.Turns) pull.Own.Add(each.Index);
            pull.Body = pull.Turns.Count > 0 ? pull.Turns[0].Parent : null;
            while (pull.Body != null && !pull.Body.IsBody) pull.Body = pull.Body.Parent;
            if (pull.Body != null) pull.Limbs.AddRange(LimbsOf(pull.Body));
            return pull;
        }

        /// <summary>The parts a part of the body goes on to: along an arm or a leg, or up the middle; not out to a leg from the hips, where a skirt hangs. The head ends there.</summary>
        private List<Link> LimbsOf(Link body)
        {
            var limbs = new List<Link>();
            if (body.Bone != HumanBodyBones.Head)
                foreach (var each in Rig.Links)
                    if (each.IsBody && each.Parent == body && Rig.SideOf(each) == Rig.SideOf(body)) limbs.Add(each);
            return limbs;
        }

        /// <summary>The middle of the body where a strand hangs on it: of the bones there the point nearest to its root.</summary>
        private Vector3 BodyBy(Pull pull)
        {
            Vector3 root = pull.Turns[0].Copy.position;
            if (pull.Body == null) return root;
            Vector3 from = pull.Body.Copy.position, nearest = from;
            foreach (var each in pull.Limbs)
            {
                Vector3 bone = each.Copy.position - from, on = from + bone * Mathf.Clamp01(Vector3.Dot(root - from, bone) / Mathf.Max(bone.sqrMagnitude, 1e-12f));
                if ((on - root).sqrMagnitude < (nearest - root).sqrMagnitude) nearest = on;
            }
            return nearest;
        }

        /// <summary>Where the last bone of a strand ends, in its own space: at what hangs on it, or else as far on as makes sense after the bone before.</summary>
        private static bool FindTip(Link link, bool hasBefore, out Vector3 tip)
        {
            float before = link.Position.magnitude, longest = 0f;
            tip = Vector3.zero;
            for (int i = 0; i < link.Copy.childCount; i++)
            {
                Vector3 end = link.Copy.GetChild(i).localPosition;
                float length = end.magnitude;
                // Not something put on it that is far off.
                if (length <= longest || hasBefore && length > before * 3f) continue;
                longest = length;
                tip = end;
            }
            if (longest > (hasBefore ? before * 0.05f : 0f)) return true;
            if (!hasBefore) return false;
            tip = Quaternion.Inverse(link.Rotation) * link.Position * 0.8f;
            return tip != Vector3.zero;
        }
    }
}
