using System;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// The fingers, as the hands' sliders move them. Their values are the muscles' own, −1 bent in … 1 straight; only
    /// <see cref="Curl(int, int)"/> counts the other way round.
    /// </summary>
    internal sealed partial class PoseActor
    {
        /// <summary>Where a slider of a hand (0 left, 1 right) stands.</summary>
        public float HandValue(int side, HandSlider slider)
        {
            if (slider == HandSlider.ThumbSpread) return Finger(side, 0, 3);
            return slider == HandSlider.Spread ? Spread(side) : -Curl(side, (int)slider);
        }

        /// <summary>
        /// Moves several sliders together, on one hand or both, in one edit. <paramref name="value"/> tells where each of them
        /// goes; the joints of a finger keep their differences. With Symmetry the other hand does the same.
        /// </summary>
        public void SetHands(HandPart part, Func<int, HandSlider, float> value)
        {
            int which = 0;
            for (int i = 0; i < part.Sliders.Count; i++) which |= 1 << (int)part.Sliders[i];
            if (which == 0) return;
            Begin("hands", which << 2 | (part.Both ? 2 : 0) | part.Side, "Fingers");
            for (int side = 0; side < 2; side++)
            {
                if (side != part.Side && !part.Both) continue;
                for (int i = 0; i < part.Sliders.Count; i++)
                {
                    var slider = part.Sliders[i];
                    float to = value(side, slider);
                    if (slider == HandSlider.ThumbSpread) PutFinger(side, 0, 3, to);
                    else if (slider == HandSlider.Spread) PutSpread(side, to);
                    else PutCurl(side, (int)slider, -to);
                }
            }
            FingersDone(part.Both ? -1 : part.Side);
        }

        /// <summary>One part of a finger (0 the thumb … 4): its base, middle and tip joint (0 … 2), or how far it is spread (3).</summary>
        public float Finger(int side, int finger, int part) => Pose.muscles[Humanoid.FingerMuscle(side, finger, part)];

        /// <summary>Moves one part of a finger; with <paramref name="both"/> the other hand's goes to the same value.</summary>
        public void SetFinger(int side, int finger, int part, float value, bool both = false)
        {
            Begin("finger", ((side * 5 + finger) * 4 + part) * 2 + (both ? 1 : 0), part == 3 ? "Finger Spread" : "Finger");
            PutFinger(side, finger, part, value);
            if (both) PutFinger(1 - side, finger, part, value);
            FingersDone(both ? -1 : side);
        }

        /// <summary>
        /// Gives a hand (0 left, 1 right), or with −1 both, the fingers of a source: of its hand on the same side, or when
        /// <paramref name="flipped"/> of the other one. A source with the fingers of one hand only has them for either. All else
        /// stays, the other hand too, whatever Symmetry says. False, and nothing changes, when there are no fingers in it.
        /// </summary>
        public bool TakeFingers(PoseSource source, int side, bool flipped)
        {
            if (source == null) return false;
            bool left = source.Has.Get(BodyPart.LeftFingers) > 0f, right = source.Has.Get(BodyPart.RightFingers) > 0f;
            if (!left && !right) return false;
            var pose = Pose.Clone();
            var parts = new PoseMask();
            for (int hand = 0; hand < 2; hand++)
            {
                if (side >= 0 && hand != side) continue;
                int from = left && right ? flipped ? 1 - hand : hand : left ? 0 : 1;
                for (int finger = 0; finger < 5; finger++)
                    for (int part = 0; part < 4; part++)
                    {
                        // Bent is bent on either side: the values go over as they are.
                        int m = Humanoid.FingerMuscle(from, finger, part), to = Humanoid.FingerMuscle(hand, finger, part);
                        if (source.Has[m] == 0f) continue;
                        pose.muscles[to] = source.Pose.muscles[m];
                        parts[to] = 1f;
                    }
            }
            Take(new PoseSource(pose, parts, path => false), parts, false, "Finger Clip");
            return true;
        }

        private void PutFinger(int side, int finger, int part, float value)
        {
            int m = Humanoid.FingerMuscle(side, finger, part);
            Pose.muscles[m] = Within(m, value);
        }

        /// <summary>From where the edit started: the three joints go as far.</summary>
        private void PutCurl(int side, int finger, float value)
        {
            float change = value - Curl(_from, side, finger);
            for (int part = 0; part < 3; part++)
            {
                int m = Humanoid.FingerMuscle(side, finger, part);
                Pose.muscles[m] = Within(m, _from.muscles[m] - change);
            }
        }

        /// <summary>From where the edit started: the four fingers go as far. The thumb's spread is another movement.</summary>
        private void PutSpread(int side, float value)
        {
            float change = value - Spread(_from, side);
            for (int finger = 1; finger < 5; finger++)
            {
                int m = Humanoid.FingerMuscle(side, finger, 3);
                Pose.muscles[m] = Within(m, _from.muscles[m] + change);
            }
        }

        private static float Spread(PoseData pose, int side)
        {
            float sum = 0f;
            for (int finger = 1; finger < 5; finger++) sum += pose.muscles[Humanoid.FingerMuscle(side, finger, 3)];
            return sum / 4f;
        }
    }
}
