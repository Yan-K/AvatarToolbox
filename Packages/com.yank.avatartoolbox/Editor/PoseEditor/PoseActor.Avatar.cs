using System;

namespace YanK.PoseEditor
{
    /// <summary>A pose that was made on another avatar.</summary>
    internal sealed partial class PoseActor
    {
        /// <summary>
        /// The character has another avatar than the one its pose was made on: all that was measured there is measured on this one.
        /// What is pinned stays pinned, where this avatar has it, and a mix goes on. The pose itself stays, and so does whether it is
        /// saved.
        /// </summary>
        internal void Fit()
        {
            var data = Data;
            bool reset = data.reset;
            var pins = (Pin[])data.pins.Clone();
            var mix = data.mix;
            if (mix.on)
            {
                Fit(mix.from, mix.pins);
                mix.hips = Rig.Hips.position;
                mix.hipsTurn = Rig.Hips.rotation;
                foreach (var layer in mix.layers)
                {
                    layer.source.unknown.RemoveAll(path => Rig.Find(path) == null);
                    MakeGoal(layer);
                }
            }
            if (data.lost.on) Fit(data.lost.pose, data.lost.pins);
            // Last: its pins stay in the document, and the copy in this pose.
            Fit(data.pose, pins);
            data.reset = reset;
        }

        /// <summary>Puts pins where a pose has the hands and feet. The copy then stands in it.</summary>
        private void Fit(PoseData pose, Pin[] pins)
        {
            var data = Data;
            Array.Copy(pins, data.pins, 4);
            Rig.Set(pose);
            Prepare(-1, kLimbs);
            SolvePins();
            Array.Copy(data.pins, pins, 4);
        }
    }
}
