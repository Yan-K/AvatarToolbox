using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>What the eyes' target is.</summary>
    internal enum EyeAim
    {
        /// <summary>A point of the avatar's space, with a handle of its own.</summary>
        Point,
        /// <summary>The Scene view's camera, or the one given.</summary>
        Camera,
        /// <summary>An object in the scene.</summary>
        Object,
        /// <summary>Another character's eyes.</summary>
        Actor,
    }

    /// <summary>One character of the stage: its avatar, its pose and where the pose came from.</summary>
    [Serializable]
    internal sealed class PoseActorData
    {
        /// <summary>Given once and never again, so it names the same character through every Undo.</summary>
        public int id;
        public Animator animator;
        /// <summary>It has a pose. Until then the pose is to be read from the scene.</summary>
        public bool loaded;
        /// <summary>The clip the pose was read from or saved to; null when it started from the scene or the bind pose.</summary>
        public AnimationClip clip;
        public int frame;
        /// <summary>The clip was saved from here, so saving over it again needs no question.</summary>
        public bool own;
        public PoseData pose = new PoseData();
        /// <summary>The pose as it was loaded: what Reset goes back to.</summary>
        public PoseData start = new PoseData();
        public List<KeptCurve> kept = new List<KeptCurve>();
        /// <summary>Left and right hand, left and right foot (<see cref="Humanoid.Limbs"/>).</summary>
        public Pin[] pins = new Pin[4];
        public bool aimEyes;
        /// <summary>What the eyes look at, in the avatar's space. Of a target that moves by itself: where it was last.</summary>
        public Vector3 eyeTarget;
        public EyeAim eyeAim;
        /// <summary>The camera or object of <see cref="eyeAim"/>; no camera: the Scene view's.</summary>
        public Transform eyeObject;
        /// <summary>The id of the character of <see cref="eyeAim"/>.</summary>
        public int eyeActor;
        /// <summary>Changed since it was loaded or saved.</summary>
        public bool edited;
        /// <summary>No handles in the Scene view; the avatar itself still shows its pose.</summary>
        public bool hidden = false;
        /// <summary>Its handles show but can't be clicked.</summary>
        public bool locked = false;
        public PoseMix mix = new PoseMix();
        public LostPose lost = new LostPose();
    }

    /// <summary>
    /// Everything Undo brings back, of all characters at once: one Undo step covers them all. A hidden asset, so it also
    /// outlives script reloads. After an Undo the data objects are new ones: find them by id, never keep them.
    /// </summary>
    internal sealed class PoseStageDocument : ScriptableObject
    {
        public List<PoseActorData> actors = new List<PoseActorData>();
        /// <summary>The id of the character being worked on.</summary>
        public int active = -1;
        [SerializeField] private int _lastId = -1;

        public PoseActorData Find(int id)
        {
            foreach (var data in actors)
                if (data.id == id) return data;
            return null;
        }

        /// <summary>The character being worked on; null only without any.</summary>
        public PoseActorData Active => Find(active) ?? (actors.Count > 0 ? actors[0] : null);

        public bool Edited
        {
            get
            {
                foreach (var data in actors)
                    if (data.edited) return true;
                return false;
            }
        }

        /// <summary>A character to start with: its feet pinned, its pose still to be read.</summary>
        public PoseActorData Create(Animator animator)
        {
            var data = new PoseActorData { id = ++_lastId, animator = animator };
            data.pins[2].on = data.pins[3].on = true;
            return data;
        }

        /// <summary>Adds a character and makes it the active one.</summary>
        public PoseActorData Add(Animator animator)
        {
            var data = Create(animator);
            actors.Add(data);
            active = data.id;
            return data;
        }

        /// <summary>Takes characters that were saved elsewhere instead of its own (<see cref="PoseAutosave"/>).</summary>
        public void Put(List<PoseActorData> saved, int activeId)
        {
            actors = saved;
            active = activeId;
            foreach (var data in saved) _lastId = Mathf.Max(_lastId, data.id);
        }

        /// <summary>Puts a character in another's place. What hangs on the last one, or looks at it, goes over to the next.</summary>
        public void Replace(PoseActorData last, PoseActorData next)
        {
            actors[actors.IndexOf(last)] = next;
            active = next.id;
            foreach (var data in actors)
            {
                for (int i = 0; i < data.pins.Length; i++)
                    if (data.pins[i].held && data.pins[i].actor == last.id) data.pins[i].actor = next.id;
                if (data.eyeActor == last.id) data.eyeActor = next.id;
            }
        }
    }
}
