namespace YanK.PoseEditor
{
    /// <summary>
    /// Ready-made hands. Per finger: its three joints (−1 bent in, about 0.75 straight) and its spread (+ away from the
    /// middle finger). The thumb's first joint swings it towards the palm on −, its spread lifts it off the palm on −; across a
    /// fist it goes past its limits.
    /// </summary>
    internal static class HandShapes
    {
        public static readonly string[] Names = { "Relaxed", "Open", "Flat", "Fist", "Grip", "Point", "Peace", "OK", "Thumbs Up", "Rock", "Gun", "Claw" };

        private static readonly float[] kStraight = { 0.75f, 0.75f, 0.75f, 0f };
        private static readonly float[] kBent = { -0.85f, -0.9f, -0.8f, 0f };
        private static readonly float[] kThumbOver = { -1.6f, -0.6f, -0.6f, -1.8f };
        private static readonly float[] kThumbOut = { 0f, 0.7f, 0.7f, 0.3f };

        /// <summary>Thumb, index, middle, ring, little.</summary>
        public static float[][] Get(int shape)
        {
            switch (Names[shape])
            {
                case "Relaxed": return Hand(F(-0.5f, 0.2f, 0.2f, -0.4f), F(0.45f, 0.35f, 0.4f, 0f), F(0.35f, 0.25f, 0.35f, 0f), F(0.25f, 0.2f, 0.3f, 0f), F(0.2f, 0.15f, 0.3f, 0f));
                case "Open": return Hand(kThumbOut, F(0.75f, 0.75f, 0.75f, 0.6f), F(0.75f, 0.75f, 0.75f, 0f), F(0.75f, 0.75f, 0.75f, 0.5f), F(0.75f, 0.75f, 0.75f, 0.7f));
                case "Flat": return Hand(F(-1.4f, 0.4f, 0.4f, 1f), F(0.75f, 0.75f, 0.75f, -0.3f), kStraight, F(0.75f, 0.75f, 0.75f, -0.3f), F(0.75f, 0.75f, 0.75f, -0.3f));
                case "Fist": return Hand(kThumbOver, kBent, kBent, kBent, kBent);
                case "Grip": return Hand(F(-1f, -0.2f, 0.1f, -1.4f), F(-0.35f, -0.45f, -0.2f, 0f), F(-0.45f, -0.5f, -0.2f, 0f), F(-0.5f, -0.5f, -0.25f, 0f), F(-0.55f, -0.5f, -0.25f, 0f));
                case "Point": return Hand(kThumbOver, kStraight, kBent, kBent, kBent);
                case "Peace": return Hand(kThumbOver, F(0.75f, 0.75f, 0.75f, 0.7f), F(0.75f, 0.75f, 0.75f, 0.3f), kBent, kBent);
                case "OK": return Hand(F(-1.05f, -0.3f, -0.1f, -1.3f), F(-0.3f, -0.55f, 0.05f, 0f), F(0.45f, 0.55f, 0.6f, 0f), F(0.6f, 0.65f, 0.7f, 0.2f), F(0.7f, 0.7f, 0.75f, 0.5f));
                case "Thumbs Up": return Hand(F(0.2f, 0.8f, 0.8f, 0.6f), kBent, kBent, kBent, kBent);
                case "Rock": return Hand(kThumbOver, kStraight, kBent, kBent, kStraight);
                case "Gun": return Hand(kThumbOut, kStraight, kBent, kBent, kBent);
                default: return Hand(F(-0.4f, -0.2f, -0.2f, -0.6f), F(0.6f, -0.35f, -0.3f, 0.4f), F(0.6f, -0.35f, -0.3f, 0f), F(0.6f, -0.35f, -0.3f, 0.3f), F(0.6f, -0.35f, -0.3f, 0.5f));
            }
        }

        private static float[] F(float a, float b, float c, float spread) => new[] { a, b, c, spread };
        private static float[][] Hand(params float[][] fingers) => fingers;
    }
}
