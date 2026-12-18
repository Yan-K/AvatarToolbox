using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>The places the Scene view can look from at once.</summary>
    internal enum PoseLook { Front, Back, Left, Right, Top, Face, LeftHand, RightHand }

    /// <summary>Turns the Scene view's camera to a character: which way is the avatar's own, not the scene's.</summary>
    internal static class PoseCamera
    {
        private static readonly HumanBodyBones[] kEnds =
        {
            HumanBodyBones.Hips, HumanBodyBones.Head, HumanBodyBones.LeftHand, HumanBodyBones.RightHand, HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot, HumanBodyBones.LeftToes, HumanBodyBones.RightToes,
        };

        /// <param name="view">Null: the Scene view used last.</param>
        public static void Look(PoseActor actor, PoseLook look, SceneView view = null)
        {
            if (view == null) view = SceneView.lastActiveSceneView;
            if (view == null || actor == null || !actor.Rig.IsValid) return;
            Bounds all = BoundsOf(new[] { actor });
            float unit = actor.Rig.Scale;
            switch (look)
            {
                case PoseLook.Face:
                    // Above the bone, which is where the neck ends; from where the head looks.
                    var head = actor.Rig[HumanBodyBones.Head];
                    Quaternion turned = head.rotation * Quaternion.Inverse(RestOf(actor, head));
                    view.LookAt(actor.ToWorld(head.position + turned * Vector3.up * (0.08f * unit)), From(actor, turned * Vector3.forward, turned * Vector3.up), 0.2f * unit * Size(actor));
                    return;
                case PoseLook.LeftHand:
                case PoseLook.RightHand:
                    var hand = actor.Rig[look == PoseLook.LeftHand ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand];
                    Vector3 at = actor.ToWorld(hand.position);
                    if (actor.Rig[look == PoseLook.LeftHand ? HumanBodyBones.LeftMiddleProximal : HumanBodyBones.RightMiddleProximal] is Transform middle && middle != null) at = actor.ToWorld(middle.position);
                    view.LookAt(at, view.rotation, 0.14f * unit * Size(actor));
                    return;
                case PoseLook.Back: view.LookAt(all.center, From(actor, Vector3.back, Vector3.up), Radius(all)); return;
                case PoseLook.Left: view.LookAt(all.center, From(actor, Vector3.left, Vector3.up), Radius(all)); return;
                case PoseLook.Right: view.LookAt(all.center, From(actor, Vector3.right, Vector3.up), Radius(all)); return;
                case PoseLook.Top: view.LookAt(all.center, From(actor, Vector3.up, Vector3.back), Radius(all)); return;
                default: view.LookAt(all.center, From(actor, Vector3.forward, Vector3.up), Radius(all)); return;
            }
        }

        /// <summary>All characters in the picture, from where it looks now.</summary>
        public static void Frame(IReadOnlyList<PoseActor> actors)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null || actors.Count == 0) return;
            Bounds all = BoundsOf(actors);
            view.LookAt(all.center, view.rotation, Radius(all));
        }

        /// <summary>The camera's rotation when it stands in a direction of the avatar's and looks back at it.</summary>
        private static Quaternion From(PoseActor actor, Vector3 side, Vector3 up) => actor.ToWorld(Quaternion.LookRotation(-side, up));

        /// <summary>A bone's rotation in the T-pose, where the body faces the avatar's front.</summary>
        private static Quaternion RestOf(PoseActor actor, Transform bone)
        {
            actor.Rig.Set(actor.Rig.TPose());
            Quaternion rest = bone.rotation;
            actor.Rig.Set(actor.Pose);
            return rest;
        }

        private static float Size(PoseActor actor) => actor.Rig.Animator.transform.lossyScale.y;

        private static float Radius(Bounds bounds) => Mathf.Max(0.2f, bounds.extents.magnitude * 0.85f);

        /// <summary>Round the ends of the limbs and the top of the head, as they are posed.</summary>
        private static Bounds BoundsOf(IReadOnlyList<PoseActor> actors)
        {
            Bounds? all = null;
            foreach (var actor in actors)
                foreach (var bone in kEnds)
                {
                    if (!(actor.Rig[bone] is Transform copy) || copy == null) continue;
                    // The bones end inside the body: a palm's width more.
                    var part = new Bounds(actor.ToWorld(copy.position), Vector3.one * (bone == HumanBodyBones.Head ? 0.45f : 0.2f) * actor.Rig.Scale * Size(actor));
                    if (all is Bounds so)
                    {
                        so.Encapsulate(part);
                        all = so;
                    }
                    else all = part;
                }
            return all ?? new Bounds(Vector3.zero, Vector3.one);
        }
    }
}
