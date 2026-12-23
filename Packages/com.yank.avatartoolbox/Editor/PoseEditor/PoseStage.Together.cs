using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// What is done to several characters at once. Only their poses change, never the avatars in the scene: what is sent or saved
    /// then stands as it stood here.
    /// </summary>
    internal sealed partial class PoseStage
    {
        private const string kTogether = "together";

        /// <summary>The middle of all characters on the ground, in the scene: where the handle for all of them sits.</summary>
        public Vector3 TogetherPoint
        {
            get
            {
                var sum = Vector3.zero;
                foreach (var actor in _actors) sum += actor.ToWorld(actor.BodyPoint);
                return _actors.Count > 0 ? sum / _actors.Count : sum;
            }
        }

        /// <summary>
        /// Moves and turns all characters as one, with their pins and the points their eyes look at: they stay as they are to each
        /// other, hands on another one too. A drag like any other; world space. <paramref name="to"/>: where
        /// <see cref="TogetherPoint"/> goes; <paramref name="turn"/>: around it, since the drag began.
        /// </summary>
        public void MoveTogether(Vector3 to, Quaternion turn)
        {
            if (!IsValid) return;
            var first = _actors[0];
            if (!GoesOn(first, kTogether, 0)) Start(first, kTogether, 0, "Move Characters");
            _touched.Clear();
            _touched.AddRange(_actors);
            foreach (var actor in _touched) actor.Recall();
            Vector3 from = TogetherPoint;
            foreach (var actor in _touched) actor.Carry(from, to, turn);
            Solve();
            foreach (var actor in _touched) actor.Edited(false);
            Due();
            ShowTouched();
        }

        /// <summary>
        /// Two characters change their roles: each is in the pose and at the place of the other one, in its own size, and looks at
        /// and holds on to what that one did. Those who hold on to one of them hold on to the other then. One Undo step.
        /// </summary>
        public bool Swap(PoseActor one, PoseActor two)
        {
            if (one == null || two == null || one == two || Find(one.Id) != one || Find(two.Id) != two || !IsValid) return false;
            Record("Swap Poses");
            foreach (var actor in _actors) actor.Remember();
            PoseActor.Role ofOne = one.TellRole(), ofTwo = two.TellRole();
            one.TakeRole(ofTwo);
            two.TakeRole(ofOne);
            foreach (var actor in _actors) actor.Reassign(one, two);
            Touch(one);
            if (!_touched.Contains(two)) _touched.Add(two);
            TouchFollowers();
            foreach (var actor in _touched)
                if (actor == one || actor == two) actor.PrepareRole();
                else actor.PrepareToFollow();
            Solve();
            one.Edited(false);
            two.Edited(false);
            Due();
            ShowTouched();
            return true;
        }
    }
}
