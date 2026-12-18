using System;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>Its part in what several characters do together: moving as one, and taking each other's places.</summary>
    internal sealed partial class PoseActor
    {
        /// <summary>
        /// Moves and turns the body with all that belongs to the arrangement: its pins and the point its eyes look at. Nobody
        /// moves against the others, so no hand or foot has to be solved. World space: <paramref name="from"/> goes to
        /// <paramref name="to"/>, turned around it.
        /// </summary>
        internal void Carry(Vector3 from, Vector3 to, Quaternion turn)
        {
            Vector3 Go(Vector3 point) => ToAvatar(to + turn * (ToWorld(point) - from));
            Quaternion Turn(Quaternion rotation) => ToAvatar(turn * ToWorld(rotation)).normalized;
            var data = Data;
            for (int i = 0; i < 4; i++)
            {
                if (!data.pins[i].on) continue;
                data.pins[i].position = Go(data.pins[i].position);
                data.pins[i].rotation = Turn(data.pins[i].rotation);
            }
            // An edit goes back to the pose and the pins it started on by itself, but not to this.
            data.eyeTarget = Go(_restFrom.target);
            Rig.Settle(data.pose, Go(Rig.Hips.position), Turn(Rig.Hips.rotation));
            _still = kLimbs;
            Prepare(-1, 0);
        }

        /// <summary>What a character is in an arrangement, for another one to take it over.</summary>
        internal sealed class Role
        {
            public PoseSource Source;
            /// <summary>As they stand now, in world space.</summary>
            public Pin[] Pins;
            public PoseRig Rig;
            /// <summary>Under its hips on the ground it stands on, and the way that ground lies and points. World space.</summary>
            public Vector3 Place, Eyes;
            public Quaternion Ground;
            public bool AimEyes, Gazed;
            public EyeAim EyeAim;
            public Transform EyeObject;
            public int EyeActor;
        }

        internal Role TellRole()
        {
            var data = Data;
            Rig.Set(data.pose);
            var pins = new Pin[4];
            for (int i = 0; i < 4; i++)
            {
                pins[i] = PinOf(i);
                pins[i].position = ToWorld(pins[i].position);
                pins[i].rotation = ToWorld(pins[i].rotation);
            }
            return new Role
            {
                Source = PoseSource.Of(this), Pins = pins, Rig = Rig, Place = ToWorld(BodyPoint), Ground = ToWorld(Quaternion.identity), AimEyes = data.aimEyes, Gazed = data.gazed,
                EyeAim = data.eyeAim, EyeObject = data.eyeObject, EyeActor = data.eyeActor, Eyes = ToWorld(data.eyeTarget),
            };
        }

        /// <summary>
        /// Takes a role over: the pose in its own size, at the place of the one who had it. Pins in free space go where the hands
        /// and feet come to be; those on a bone stay on it, and are solved later. Who hangs on whom is sorted out afterwards
        /// (<see cref="Reassign"/>).
        /// </summary>
        internal void TakeRole(Role role)
        {
            var data = Data;
            var goal = new PoseGoal();
            MakeReady(goal, role.Source);
            Measure(goal);
            Rig.Set(data.pose);
            Vector3 hips = Rig.Hips.position;
            Quaternion turn = Rig.Hips.rotation;
            Blend(data.pose.Clone(), ref hips, ref turn, goal, PoseMask.All, 1f);
            float size = (ToWorld(Vector3.up) - ToWorld(Vector3.zero)).magnitude;
            Vector3 at = role.Place + role.Ground * Vector3.up * (Rig.Hips.position.y * size);
            Rig.Settle(data.pose, ToAvatar(at), ToAvatar(role.Ground * Rig.Hips.rotation).normalized);
            (data.aimEyes, data.eyeAim, data.eyeObject, data.eyeActor, data.eyeTarget, data.gazed) = (role.AimEyes, role.EyeAim, role.EyeObject, role.EyeActor, ToAvatar(role.Eyes), role.Gazed);
            _moved = 0;
            for (int i = 0; i < 4; i++)
            {
                var pin = role.Pins[i];
                if (pin.on)
                {
                    // Its own hand or foot has axes of its own.
                    var end = Humanoid.Limbs[i].End;
                    Quaternion axes = AxesOf(role.Rig, end) * Quaternion.Inverse(AxesOf(Rig, end));
                    pin.position = ToAvatar(pin.position);
                    pin.rotation = (ToAvatar(pin.rotation) * axes).normalized;
                    if (pin.held) pin.localRotation = (pin.localRotation * axes).normalized;
                    else _moved |= Bit(i);
                }
                data.pins[i] = pin;
            }
        }

        /// <summary>After two changed their roles: what hung on one, or looked at it, does so on the other; as far from the bone as its size asks for.</summary>
        internal void Reassign(PoseActor one, PoseActor two)
        {
            var data = Data;
            PoseActor Other(int id) => id == one.Id ? two : id == two.Id ? one : null;
            if (Other(data.eyeActor) is PoseActor seen) data.eyeActor = seen.Id;
            for (int i = 0; i < 4; i++)
            {
                ref Pin pin = ref data.pins[i];
                if (!pin.held || !(Other(pin.actor) is PoseActor on)) continue;
                var was = pin.actor == one.Id ? one : two;
                if ((pin.bone != HumanBodyBones.LastBone ? on.Rig.LinkOf(pin.bone) : on.Rig.Find(pin.path)) == null)
                {
                    // It hasn't got that bone: the hand stays where the pose has it.
                    pin = pin.Free();
                    if (this == one || this == two) _moved |= Bit(i);
                    continue;
                }
                pin.actor = on.Id;
                pin.localPosition *= on.Rig.Scale / was.Rig.Scale;
                if (pin.bone == HumanBodyBones.LastBone) continue;
                Quaternion turn = AxesOf(on.Rig, pin.bone) * Quaternion.Inverse(AxesOf(was.Rig, pin.bone));
                pin.localPosition = turn * pin.localPosition;
                pin.localRotation = (turn * pin.localRotation).normalized;
            }
        }

        /// <summary>After all roles are given: which pins go to the hands and feet, which take them along.</summary>
        internal void PrepareRole()
        {
            MeasureLean();
            _still = 0;
            Prepare(-1, _moved);
        }

        /// <summary>How Mecanim's axes lie on a bone; every avatar's bones are turned differently.</summary>
        private static Quaternion AxesOf(PoseRig rig, HumanBodyBones bone) =>
            rig.Frame(bone) is Quaternion frame ? Quaternion.Inverse(rig[bone].rotation) * frame : Quaternion.identity;
    }
}
