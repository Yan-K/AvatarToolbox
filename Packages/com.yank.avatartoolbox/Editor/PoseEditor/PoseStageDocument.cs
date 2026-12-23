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
        /// <summary>
        /// Another number each time a pose is loaded (<see cref="PoseStageDocument.NextNumber"/>). It goes along with Undo, and so tells
        /// which of the poses loaded one after the other was saved to a clip. 0 = none yet.
        /// </summary>
        public int source;
        /// <summary>The number of the last <see cref="Writing"/> that all here goes by already. After an Undo to before it, an older one's (<see cref="PoseStageDocument.Settle"/>).</summary>
        public int writing;
        public Animator animator;
        /// <summary>It has a pose. Until then the pose is to be read from the scene.</summary>
        public bool loaded;
        /// <summary>The clip the pose was read from or saved to; null when it started from the scene or the bind pose.</summary>
        public AnimationClip clip;
        public int frame;
        /// <summary>The clip was saved from here, so saving over it again needs no question.</summary>
        public bool own;
        /// <summary>The clip was saved with the distance to the first character in it: it is right where all avatars stand on one point, not where they stand here.</summary>
        public bool apart;
        /// <summary>The clip is one that the Animation window or the Timeline had open for the avatar (<see cref="KeyTarget"/>): it is keyed, and stays as long as it is.</summary>
        public bool keyed;
        public PoseData pose = new PoseData();
        /// <summary>The pose as it was loaded: what Reset goes back to.</summary>
        public PoseData start = new PoseData();
        /// <summary>The pose when nothing was unsaved last, so as it was loaded or saved. Only good while <see cref="edited"/> is on.</summary>
        public PoseData saved = new PoseData();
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
        /// <summary>
        /// The user turned the eyes as a whole, without a target: the head may go along with them too. Not for eyes that were loaded,
        /// mixed in or turned as bones, or a head would turn that nobody asked to.
        /// </summary>
        public bool gazed;
        /// <summary>Changed since it was loaded or saved.</summary>
        public bool edited;
        /// <summary>All of it was reset, and nothing changed the pose since: a click makes it again, so it isn't worth keeping over another one.</summary>
        public bool reset;
        /// <summary>No handles in the Scene view; the avatar itself still shows its pose.</summary>
        public bool hidden = false;
        /// <summary>Its handles show but can't be clicked.</summary>
        public bool locked = false;
        public PoseMix mix = new PoseMix();
        public LostPose lost = new LostPose();
        /// <summary><see cref="saved"/> of <see cref="lost"/>.</summary>
        public PoseData lostSaved = new PoseData();

        /// <summary>Whether the head goes along with the eyes, if that is switched on.</summary>
        public bool LeadsHead => aimEyes || gazed;

        /// <summary>
        /// Whether <see cref="clip"/>, played on the avatar where it stands, is what shows here: then it can go to Idle Master as it
        /// is. Not with unsaved changes, a frame of an animation, a clip of only some parts, or one with the distances in it.
        /// </summary>
        public bool CanSend => loaded && !edited && !apart && clip != null && PoseClip.Frames(clip) == 0 && !PoseClip.IsPart(clip);

        /// <summary>Before another pose goes over this one: kept for Bring Back, if it is unsaved and more than a reset.</summary>
        public void KeepLost()
        {
            if (!loaded || !edited || reset) return;
            lost.Take(this);
            lostSaved.CopyFrom(saved);
        }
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
        /// <summary>How many times poses were put on the avatars in the scene. Goes back when that is undone, which is how <see cref="PoseStage.Sync"/> finds out.</summary>
        public int applied;
        /// <summary>The number of the last drag: gone back by one when its Undo step is taken back, also in the middle of it.</summary>
        public int drag;
        /// <summary>What was moved each time. Not part of any Undo.</summary>
        [NonSerialized] internal readonly List<SceneStep> Steps = new List<SceneStep>();
        [SerializeField] private PoseWritten _written;
        /// <summary>The same. Undo takes the reference back too, to none in the steps of a time before there was one.</summary>
        [NonSerialized] private PoseWritten _writtenHere;

        /// <summary>What was written to clips. Not part of any Undo.</summary>
        private PoseWritten Written
        {
            get
            {
                if (_written == null) _written = _writtenHere;
                if (_written == null)
                {
                    _written = CreateInstance<PoseWritten>();
                    _written.hideFlags = HideFlags.HideAndDontSave;
                }
                return _writtenHere = _written;
            }
        }

        private void OnEnable() => _writtenHere = Written;

        private void OnDestroy()
        {
            if (_writtenHere != null) DestroyImmediate(_writtenHere);
        }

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

        /// <summary>Whether one of these characters has unsaved changes. Others can have some since these were saved: those with a clip that was written over.</summary>
        public bool IsEdited(IReadOnlyList<int> ids)
        {
            foreach (int id in ids)
                if (Find(id) is PoseActorData data && data.edited) return true;
            return false;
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
            foreach (var data in saved)
            {
                _lastId = Mathf.Max(_lastId, data.id);
                // Those of another session, or of a version without them, would stand for something else here.
                data.source = NextNumber();
                data.lost.source = NextNumber();
                data.writing = 0;
                // Their clips may have been saved anew since.
                data.own = data.lost.own = false;
            }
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

        // ── What is in the clips ──

        /// <summary>For <see cref="PoseActorData.source"/>: never the same again, whatever Undo takes back.</summary>
        public int NextNumber() => Written.Next();

        /// <summary>
        /// A clip was written, and the characters go by it from now on: <paramref name="by"/> has it as its own, and any other with the
        /// same clip has lost what was in it. <paramref name="pose"/>: null when only parts of one were written.
        /// </summary>
        public void Wrote(AnimationClip clip, PoseData pose, bool apart, PoseActorData by = null)
        {
            // Its pose is from a version without them.
            if (by != null && by.source == 0) by.source = NextNumber();
            Written.Add(new Writing { number = NextNumber(), source = by != null ? by.source : 0, clip = clip, apart = apart, whole = pose != null, pose = pose != null ? pose.Clone() : new PoseData() });
            Settle();
        }

        /// <summary>
        /// Has the characters go by what is in their clips. Undo takes back what is said of a file here, but not the file: so this
        /// comes after every Undo and Redo. Where nothing was written meanwhile it changes nothing.
        /// </summary>
        public void Settle()
        {
            foreach (var data in actors) Settle(data);
        }

        private void Settle(PoseActorData data)
        {
            var last = Written.Of(data.source, data.clip);
            if (last == null || last.number == data.writing) return;
            bool mine = last.source != 0 && last.source == data.source;
            data.writing = last.number;
            data.keyed &= data.clip == last.clip;
            // One that was deleted leaves the character without a clip.
            data.clip = last.clip;
            data.frame = 0;
            data.own = mine && last.clip != null;
            data.apart = last.apart;
            data.edited = IsUnsaved(data.edited, data.pose);
            if (data.mix.on) data.mix.edited = IsUnsaved(data.mix.edited, data.mix.from);
            if (last.whole) data.saved.CopyFrom(last.pose);

            // What was unsaved doesn't become saved by what another one wrote.
            bool IsUnsaved(bool was, PoseData pose) => was && !mine || !last.Holds(pose);
        }
    }
}
