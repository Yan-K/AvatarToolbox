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
        /// <summary>The joint a line comes from.</summary>
        public PoseNode Above;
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
        public readonly PoseNode[] Limbs = new PoseNode[4];
        public readonly PoseNode Head, Hips;
        private readonly PoseNode[] _byLink;

        private Vector3 _origin, _x, _y, _z;
        /// <summary>What a metre of the avatar's space is in the scene.</summary>
        public float Unit { get; private set; }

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
            foreach (var node in Extras)
                if (node.Link.Parent != null) node.Above = NodeOf(node.Link.Parent.Index);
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
            _origin = actor.ToWorld(Vector3.zero);
            _x = actor.ToWorld(Vector3.right) - _origin;
            _y = actor.ToWorld(Vector3.up) - _origin;
            _z = actor.ToWorld(Vector3.forward) - _origin;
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
                Place(node, camera);
            }
        }

        /// <summary>The end of a strand is pulled by its tip. <paramref name="moves"/>: by the Move tool, which only has the joints that can be pulled.</summary>
        public void MeasureExtra(PoseActor actor, PoseNode node, bool moves, in GizmoCamera camera)
        {
            node.At = node.Handle = node.Tail = ToWorld(node.Link.Copy.position);
            node.Movable = actor.CanMove(node.Link);
            if (moves && node.Movable) node.Handle = node.Tail = ToWorld(actor.HandleOf(node.Link));
            Place(node, camera);
        }

        private static void Place(PoseNode node, in GizmoCamera camera)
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
