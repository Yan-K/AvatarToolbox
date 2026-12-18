namespace YanK.PhysicsConverter
{
    /// <summary>
    /// Finds better values than <see cref="ChainFit"/> by simulating every chain. Not done yet: both give back what they get.
    /// </summary>
    public static class ExactFit
    {
        /// <summary>For adapters, right after <see cref="ChainFit.Fit"/>. Only when the user wants it and bending adds up along the chain in one of the two systems only.</summary>
        public static FitResult Apply(ChainSet set, FitTarget target, FitResult start) => start;

        /// <summary>The same for a single path.</summary>
        public static FitResult Refine(ForceRun source, FitTarget target, FitResult start) => start;
    }
}
