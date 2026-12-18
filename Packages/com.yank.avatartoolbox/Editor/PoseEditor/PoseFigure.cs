using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PoseEditor
{
    internal enum PoseKind { Body, Finger, Eye, Extra }

    /// <summary>One joint as the Scene handles know it: what it is, and where it shows in the event at hand.</summary>
    internal sealed class PoseNode
    {
        public Link Link;
        public HumanBodyBones Bone;
        public PoseKind Kind;
        /// <summary>0 left, 1 right, −1 neither.</summary>
        public int Side;
        /// <summary>0 … 3, or −1.</summary>
        public int Limb;
        /// <summary>The same with all that belongs to an arm or leg: also the collarbone and the fingers.</summary>
        public int Whole;
        /// <summary>A hand or foot.</summary>
        public bool End;
        /// <summary>The Move tool does something with it.</summary>
        public bool Movable;
        /// <summary>One of the seven that say enough of a pose: hips, chest, head, hands, feet.</summary>
        public bool Key;
        /// <summary>The bone it bends next, where its own shape ends; null for the last one.</summary>
        public PoseNode Next;
        /// <summary>The joint a line comes from. Extra bones have none: their lines are those of <see cref="Strand"/>.</summary>
        public PoseNode Above;
        /// <summary>What an extra bone is part of; null for the others.</summary>
        public PoseStrand Strand;
        /// <summary>About as thick as the body is there, metres in the avatar's space.</summary>
        public float Thick;
        public string Label;

        // As measured for the event at hand.
        /// <summary>The joint, where its bone ends, and where its handle sits (a fingertip's is not at its joint). In the scene.</summary>
        public Vector3 At, Tail, Handle;
        /// <summary><see cref="Thick"/> in the scene, at the joint and where its bone ends.</summary>
        public float Wide, TailWide;
        public Vector2 Gui;
        public float Depth;
        /// <summary>0 = not there.</summary>
        public float Alpha;
        /// <summary>An extra bone's: how large its dot is, pixels.</summary>
        public float Dot;
    }

    /// <summary>
    /// A chain of extra bones as one thing: hair, a ribbon, a tail. Its line goes from its first joint to the tip it is pulled by, and
    /// never to the bone it hangs on: from there the lines of a whole head of hair would all come from one point.
    /// </summary>
    internal sealed class PoseStrand
    {
        public readonly ExtraChain Chain;
        /// <summary>Its joints, the one nearest to the body first.</summary>
        public readonly PoseNode[] Nodes;
        /// <summary>The line: the joints, and after them the tip where there is one.</summary>
        public readonly Vector3[] Points;
        public int Count { get; private set; }
        /// <summary>In the scene.</summary>
        public float Length { get; private set; }

        // As measured for the event at hand.
        /// <summary>The points in the view; not a number where the camera can't see them.</summary>
        public readonly Vector2[] Gui;
        public readonly float[] Depths;
        /// <summary>It is one of those to show.</summary>
        public bool Here;
        /// <summary>How much of it shows by its size on the screen, and its line by that and by how near the mouse is.</summary>
        public float Room, Alpha;
        /// <summary>How far the mouse is from its line, pixels, and how far from the camera the line is there (<see cref="PoseFigure.StrandAt"/>).</summary>
        public float Off, Depth;

        private int _version, _place;
        private bool _known;

        public PoseStrand(ExtraChain chain, PoseNode[] nodes)
        {
            Chain = chain;
            Nodes = nodes;
            Points = new Vector3[nodes.Length + 1];
            Gui = new Vector2[nodes.Length + 1];
            Depths = new float[nodes.Length + 1];
            foreach (var node in nodes) node.Strand = this;
        }

        public PoseNode First => Nodes[0];
        public PoseNode Last => Nodes[Nodes.Length - 1];

        /// <summary>The line in the scene. Kept until the pose (<paramref name="version"/>) or the avatar's place in the scene is another one.</summary>
        public void Measure(PoseActor actor, PoseFigure figure, int version)
        {
            if (_version == version && _place == figure.Place) return;
            _version = version;
            _place = figure.Place;
            Last.Movable = actor.CanMove(Last.Link);
            for (int i = 0; i < Nodes.Length; i++)
            {
                var node = Nodes[i];
                Points[i] = node.At = node.Tail = figure.ToWorld(node.Link.Copy.position);
                // By its tip is pulled what Unity's hierarchy has as an end: the last one, seldom also one where it branches.
                if (node.Movable || node == Last) node.Tail = figure.ToWorld(actor.HandleOf(node.Link));
            }
            Count = Nodes.Length;
            if ((Last.Tail - Last.At).sqrMagnitude > 1e-12f) Points[Count++] = Last.Tail;
            Length = 0f;
            for (int i = 1; i < Count; i++) Length += (Points[i] - Points[i - 1]).magnitude;
        }

        /// <summary>Finds out which of its joints the Move tool can do something with; of the last one it is always known. It takes a while, once.</summary>
        public void Know(PoseActor actor)
        {
            if (_known) return;
            _known = true;
            foreach (var node in Nodes) node.Movable = actor.CanMove(node.Link);
            // Where those are pulled by is still to be measured.
            _version = -1;
        }

        /// <summary>Finds its place in the view. <paramref name="moves"/>: the Move tool has the last joint by the tip.</summary>
        public void Look(bool moves, in GizmoCamera camera)
        {
            for (int i = 0; i < Count; i++)
            {
                Depths[i] = camera.DepthOf(Points[i]);
                Gui[i] = InView(Points[i], camera);
            }
            for (int i = 0; i < Nodes.Length; i++)
            {
                var node = Nodes[i];
                bool tip = moves && node.Movable && !node.Tail.Equals(node.At);
                node.Handle = tip ? node.Tail : node.At;
                node.Gui = tip ? InView(node.Tail, camera) : Gui[i];
                node.Depth = tip ? camera.DepthOf(node.Tail) : Depths[i];
            }
        }

        private static Vector2 InView(Vector3 point, in GizmoCamera camera) => camera.Sees(point) ? camera.ToGui(point) : new Vector2(float.NaN, float.NaN);

        /// <summary>How far a place in the view is from the line, and how deep the line lies there.</summary>
        public float From(Vector2 place, out float depth)
        {
            float nearest = float.MaxValue;
            depth = 0f;
            for (int i = Count > 1 ? 1 : 0; i < Count; i++)
            {
                int from = Mathf.Max(0, i - 1);
                Vector2 a = Gui[from], way = Gui[i] - a;
                float square = way.sqrMagnitude, t = square < 1e-6f ? 0f : Mathf.Clamp01(Vector2.Dot(place - a, way) / square), off = (place - a - way * t).magnitude;
                // Nothing is nearer than what the camera can't see: that is no number.
                if (!(off < nearest)) continue;
                nearest = off;
                depth = Mathf.Lerp(Depths[from], Depths[i], t);
            }
            return nearest;
        }

        /// <summary>The joint a click there means: the nearest one, with the Move tool (<paramref name="moves"/>) of those it can move. Null without any in view.</summary>
        public PoseNode NodeAt(Vector2 place, bool moves)
        {
            PoseNode near = null;
            float least = float.MaxValue;
            bool only = moves && Last.Movable;
            foreach (var node in Nodes)
            {
                float off = (node.Gui - place).sqrMagnitude;
                if (only && !node.Movable || !(off < least)) continue;
                least = off;
                near = node;
            }
            return near;
        }

        /// <summary>The one joint that has a dot while nothing else of it does: the one the tool does most with. Pulled it is the end, turned the first, which takes all others along.</summary>
        public PoseNode Main(bool moves) => moves && Last.Movable ? Last : First;
    }

    /// <summary>The joints of one character, sorted out once: asking the rig about every bone in every event would be slow.</summary>
    internal sealed class PoseFigure
    {
        private static readonly HumanBodyBones[] kTrunk =
        {
            HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.Neck, HumanBodyBones.Head,
        };

        public readonly PoseRig Rig;
        /// <summary>The humanoid bones; parents come before children.</summary>
        public readonly PoseNode[] Human;
        public readonly PoseNode[] Extras;
        public readonly PoseStrand[] Strands;
        public readonly PoseNode[] Limbs = new PoseNode[4];
        public readonly PoseNode Head, Hips;
        private readonly PoseNode[] _byLink;

        private Vector3 _origin, _x, _y, _z;
        /// <summary>What a metre of the avatar's space is in the scene.</summary>
        public float Unit { get; private set; }
        /// <summary>Another number whenever the avatar stands elsewhere in the scene than before.</summary>
        public int Place { get; private set; }

        private readonly LimbPointer[] _pointers = new LimbPointer[4];
        private readonly bool[] _points = new bool[4];
        private readonly Vector3[] _pointerOf = new Vector3[12];
        private int _pointed;

        public PoseFigure(PoseActor actor)
        {
            Rig = actor.Rig;
            _byLink = new PoseNode[Rig.Links.Count];
            var human = new List<PoseNode>();
            for (int b = 0; b < Humanoid.BoneCount; b++)
                if (Rig.LinkOf((HumanBodyBones)b) is Link link) human.Add(Make(actor, link));
            human.Sort((a, b) => a.Link.Index.CompareTo(b.Link.Index));
            Human = human.ToArray();
            foreach (var node in Human)
                if (node.Link.Parent != null && node.Link.Parent.IsHuman) node.Above = NodeOf(node.Link.Parent.Index);

            PoseNode last = null;
            foreach (var bone in kTrunk)
            {
                if (!(NodeOf(bone) is PoseNode node)) continue;
                if (last != null) last.Next = node;
                last = node;
            }
            for (int side = 0; side < 2; side++)
            {
                Chain(HumanBodyBones.LeftShoulder + side, HumanBodyBones.LeftUpperArm + side, HumanBodyBones.LeftLowerArm + side, HumanBodyBones.LeftHand + side, Humanoid.Finger(side, 2, 0));
                Chain(HumanBodyBones.LeftUpperLeg + side, HumanBodyBones.LeftLowerLeg + side, HumanBodyBones.LeftFoot + side, HumanBodyBones.LeftToes + side);
                for (int finger = 0; finger < 5; finger++) Chain(Humanoid.Finger(side, finger, 0), Humanoid.Finger(side, finger, 1), Humanoid.Finger(side, finger, 2));
            }
            foreach (var limb in Humanoid.Limbs) Limbs[limb.Index] = NodeOf(limb.End);
            Head = NodeOf(HumanBodyBones.Head);
            Hips = NodeOf(HumanBodyBones.Hips);

            Extras = new PoseNode[Rig.Extras.Count];
            for (int i = 0; i < Extras.Length; i++) Extras[i] = Make(actor, Rig.Extras[i]);
            var chains = Rig.Groups.Chains;
            Strands = new PoseStrand[chains.Count];
            for (int i = 0; i < Strands.Length; i++) Strands[i] = new PoseStrand(chains[i], Array.ConvertAll(chains[i].Bones, NodeOf));
        }

        private void Chain(params HumanBodyBones[] bones)
        {
            PoseNode last = null;
            foreach (var bone in bones)
            {
                var node = NodeOf(bone);
                if (last != null && node != null) last.Next = node;
                last = node;
            }
        }

        private PoseNode Make(PoseActor actor, Link link)
        {
            var bone = link.Bone;
            bool human = link.IsHuman, finger = human && Humanoid.IsFinger(bone);
            int limb = human ? Humanoid.LimbOf(bone) : -1;
            bool end = limb >= 0 && bone == Humanoid.Limbs[limb].End;
            bool movable = human && actor.CanMove(bone);
            bool trunk = bone == HumanBodyBones.Spine || bone == HumanBodyBones.Chest || bone == HumanBodyBones.UpperChest;
            return _byLink[link.Index] = new PoseNode
            {
                Link = link, Bone = bone, Side = human ? Humanoid.SideOf(bone) : -1, Limb = limb, Whole = human ? Rig.LimbOf(link) : -1, End = end, Movable = movable,
                Kind = !human ? PoseKind.Extra : finger ? PoseKind.Finger : Humanoid.IsEye(bone) ? PoseKind.Eye : PoseKind.Body,
                Key = end || bone == HumanBodyBones.Hips || bone == HumanBodyBones.Head || trunk && movable,
                Thick = (finger ? 0.009f : ThickOf(bone)) * Rig.Scale,
            };
        }

        /// <summary>For an avatar whose hips are 1 m up.</summary>
        private static float ThickOf(HumanBodyBones bone)
        {
            switch (bone)
            {
                case HumanBodyBones.Hips: return 0.105f;
                case HumanBodyBones.Spine: return 0.095f;
                case HumanBodyBones.Chest:
                case HumanBodyBones.UpperChest: return 0.11f;
                case HumanBodyBones.Neck: return 0.04f;
                case HumanBodyBones.Head: return 0.1f;
                case HumanBodyBones.LeftUpperLeg:
                case HumanBodyBones.RightUpperLeg: return 0.065f;
                case HumanBodyBones.LeftLowerLeg:
                case HumanBodyBones.RightLowerLeg: return 0.048f;
                case HumanBodyBones.LeftFoot:
                case HumanBodyBones.RightFoot:
                case HumanBodyBones.LeftUpperArm:
                case HumanBodyBones.RightUpperArm: return 0.038f;
                case HumanBodyBones.LeftLowerArm:
                case HumanBodyBones.RightLowerArm:
                case HumanBodyBones.LeftHand:
                case HumanBodyBones.RightHand: return 0.032f;
                case HumanBodyBones.LeftShoulder:
                case HumanBodyBones.RightShoulder: return 0.035f;
            }
            return 0.022f;
        }

        public PoseNode NodeOf(int link) => link >= 0 && link < _byLink.Length ? _byLink[link] : null;
        public PoseNode NodeOf(HumanBodyBones bone) => Rig.LinkOf(bone) is Link link ? _byLink[link.Index] : null;

        // ── Where everything is now ──

        public Vector3 ToWorld(Vector3 point) => _origin + _x * point.x + _y * point.y + _z * point.z;

        /// <summary>Finds the avatar's place in the scene and that of the humanoid joints.</summary>
        public void Measure(PoseActor actor, bool moves, in GizmoCamera camera)
        {
            // Through the actor, whose space needn't be the avatar's transform.
            Vector3 origin = actor.ToWorld(Vector3.zero), x = actor.ToWorld(Vector3.right) - origin, y = actor.ToWorld(Vector3.up) - origin, z = actor.ToWorld(Vector3.forward) - origin;
            if (!origin.Equals(_origin) || !x.Equals(_x) || !y.Equals(_y) || !z.Equals(_z)) Place++;
            _origin = origin;
            _x = x;
            _y = y;
            _z = z;
            Unit = (_x.magnitude + _y.magnitude + _z.magnitude) / 3f;
            foreach (var node in Human)
            {
                node.At = node.Handle = ToWorld(node.Link.Copy.position);
                node.Wide = node.Thick * Unit;
            }
            foreach (var node in Human)
            {
                node.Tail = node.Next != null ? node.Next.At : TailOf(actor, node);
                node.TailWide = node.Next != null ? Mathf.Min(node.Next.Wide, node.Wide) : node.Wide * 0.8f;
                if (moves && node.Kind == PoseKind.Finger && node.Movable) node.Handle = node.Tail;
                Project(node, camera);
            }
        }

        // ── The strand under the mouse ──

        /// <summary>Pixels: so near the mouse a strand may be the one that is meant.</summary>
        public const float StrandNear = 18f;

        /// <summary>
        /// The strand a place in the view means, or null: of those near it the nearest one, where one that lies farther back than
        /// another has to be much nearer. The one that is lit already and one with something selected have a start, so it doesn't
        /// flicker between two. Behind the body there is none, unless one sees <paramref name="through"/> it.
        /// </summary>
        public PoseStrand StrandAt(Vector2 place, PoseStrand lit, bool through, in GizmoCamera camera)
        {
            float front = float.MaxValue, least = float.MaxValue, reach = 0.12f * Rig.Scale * Unit;
            foreach (var strand in Strands)
            {
                strand.Off = float.MaxValue;
                if (!strand.Here || strand.Alpha <= 0f) continue;
                strand.Off = strand.From(place, out strand.Depth);
                if (strand.Off <= StrandNear) front = Mathf.Min(front, strand.Depth);
            }
            PoseStrand best = null;
            foreach (var strand in Strands)
            {
                if (strand.Off > StrandNear) continue;
                // One that is open is seen through everything.
                bool open = strand.Chain.Open;
                float score = HandleMath.StrandScore(strand.Off, open ? 0f : (strand.Depth - front) / reach, open || strand == lit);
                if (score >= least) continue;
                least = score;
                best = strand;
            }
            return best == null || through || best.Chain.Open || !BodyBefore(place, best.Depth, camera) ? best : null;
        }

        /// <summary>Whether a part of the body lies there, nearer to the camera than this. Fingers are too thin to count.</summary>
        private bool BodyBefore(Vector2 place, float depth, in GizmoCamera camera)
        {
            foreach (var node in Human)
            {
                if (node.Kind != PoseKind.Body || node.Bone == HumanBodyBones.Jaw || !camera.Sees(node.At) || !camera.Sees(node.Tail)) continue;
                float tail = camera.DepthOf(node.Tail);
                if (node.Depth >= depth && tail >= depth) continue;
                Vector2 a = camera.ToGui(node.At), way = camera.ToGui(node.Tail) - a;
                float square = way.sqrMagnitude, t = square < 1e-6f ? 0f : Mathf.Clamp01(Vector2.Dot(place - a, way) / square);
                if (Mathf.Lerp(node.Depth, tail, t) < depth && (place - a - way * t).magnitude <= Mathf.Lerp(node.Wide / camera.PixelAt(node.At), node.TailWide / camera.PixelAt(node.Tail), t)) return true;
            }
            return false;
        }

        private static void Project(PoseNode node, in GizmoCamera camera)
        {
            node.Depth = camera.DepthOf(node.Handle);
            node.Gui = camera.ToGui(node.Handle);
            node.Alpha = 0f;
        }

        /// <summary>Where the last bone of a chain ends.</summary>
        private Vector3 TailOf(PoseActor actor, PoseNode node)
        {
            if (node.Kind == PoseKind.Finger) return node.Movable ? ToWorld(actor.HandleOf(node.Bone)) : node.At;
            if (node.Kind != PoseKind.Body || node.Above == null) return node.At;
            float length = node == Head ? 0.2f : node.End ? 0.1f : node.Bone == HumanBodyBones.Jaw ? 0f : 0.05f;
            return node.At + (node.At - node.Above.At).normalized * (length * Rig.Scale * Unit);
        }

        /// <summary>
        /// The pointer of a limb. Working it out poses the copy twice, so it is kept until the stage says something changed
        /// (<paramref name="version"/>) or the limb stands elsewhere.
        /// </summary>
        public bool PointerOf(PoseActor actor, int limb, int version, out LimbPointer pointer)
        {
            var l = Humanoid.Limbs[limb];
            Transform upper = Rig[l.Upper], lower = Rig[l.Lower], end = Rig[l.End];
            pointer = default;
            if (upper == null || lower == null || end == null) return false;
            if (_pointed != version)
            {
                _pointed = version;
                for (int i = 0; i < _pointerOf.Length; i++) _pointerOf[i] = Vector3.positiveInfinity;
            }
            int at = limb * 3;
            if (_pointerOf[at] != upper.position || _pointerOf[at + 1] != lower.position || _pointerOf[at + 2] != end.position)
            {
                _pointerOf[at] = upper.position;
                _pointerOf[at + 1] = lower.position;
                _pointerOf[at + 2] = end.position;
                _points[limb] = actor.PointerOf(limb, out _pointers[limb]);
            }
            pointer = _pointers[limb];
            return _points[limb];
        }
    }
}
