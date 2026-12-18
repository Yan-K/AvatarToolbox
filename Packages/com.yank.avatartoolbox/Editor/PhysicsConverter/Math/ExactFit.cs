using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// Finds better values than <see cref="ChainFit"/> by simulating every chain in both systems. The formulas make a chain hang
    /// as it should, but a long one still swings differently when bending adds up in one of the two systems only. When the user
    /// stops it or something goes wrong the values of the formulas are used.
    /// </summary>
    public static class ExactFit
    {
        // Converting again after something failed, or with another chain ticked, asks for the same ones.
        private const int kMostKept = 1000;
        private static readonly Dictionary<float[], PathFit> s_done = new Dictionary<float[], PathFit>(new ExactFitPath.SameKey());
        private static readonly Stopwatch s_sinceShown = new Stopwatch();
        private static Func<string, float, bool> s_progress = ShowProgress;
        private static bool s_stopped;

        /// <summary>How many paths have been fitted since the scripts were loaded, without those that were known already.</summary>
        public static int Fitted { get; private set; }

        /// <summary>Gets a name and a share of 0–1, and gives back true to stop. Tests replace it.</summary>
        public static Func<string, float, bool> Progress
        {
            get => s_progress;
            set
            {
                s_progress = value;
                s_stopped = false;
            }
        }

        /// <summary>For adapters, right after <see cref="ChainFit.Fit"/>. Only when the user wants it and bending adds up along the chain in one of the two systems only.</summary>
        /// <returns>The start itself when nothing better was found, when the user stopped it and when it went wrong.</returns>
        public static FitResult Apply(ChainSet set, FitTarget target, FitResult start)
        {
            if (set.Accumulates == target.Accumulates) return start;
            if ((set.Step & SourceStep.Unknown) != 0)
            {
                start.Issues.Add(NotFor(set.System));
                return start;
            }

            var fitted = OrStart(start, () =>
            {
                var root = set.Chains[0].Root;
                var result = Find(ChainFit.Runs(set), set.System == SystemId.ImitatedPhysics, target, start, root ? root.name : string.Empty);
                if (result != start) AddShort(set, start, result);
                return result;
            }, out bool failed);
            if (failed) start.Issues.Add(NotFor(set.System));
            return fitted;
        }

        private static Issue NotFor(SystemId system) => new Issue(IssueLevel.Warning, "ypcNoExactFit", "Exact Fit does not work for this {0}. Uses the normal conversion", system);

        /// <summary>Converting goes on without it, whatever happens.</summary>
        private static FitResult OrStart(FitResult start, Func<FitResult> fit, out bool failed)
        {
            failed = false;
            try { return fit(); }
            catch (OperationCanceledException)
            {
                // Meant for all the chains that are still to come, not only for this one. A conversion runs without letting the Editor go on.
                if (!s_stopped) EditorApplication.delayCall += () => s_stopped = false;
                s_stopped = true;
            }
            catch (Exception e)
            {
                failed = true;
                UnityEngine.Debug.LogException(e);
            }
            return start;
        }

        /// <summary>The same for a single path. The other segments stay as they are.</summary>
        public static FitResult Refine(ForceRun source, FitTarget target, FitResult start)
        {
            if (source.Bones == null || source.Accumulates == target.Accumulates || (source.Step & SourceStep.Unknown) != 0) return start;
            // A run does not know its system, but only in ImitatedPhysics falloff looks at the bone itself.
            var result = OrStart(start, () => Find(new List<ForceRun> { source }, source.Basis == FalloffBasis.Bone, target, start, string.Empty), out _);
            if (result == start) return start;
            foreach (var segment in start.Segments)
                if (!result.Segments.ContainsKey(segment.Key)) result.Segments.Add(segment.Key, segment.Value);
            return result;
        }

        /// <summary>The start itself when nothing better was found.</summary>
        private static FitResult Find(List<ForceRun> runs, bool imitated, FitTarget target, FitResult start, string name)
        {
            var paths = runs.ConvertAll(run => new ExactFitPath(run, imitated, target, start));
            var fits = new List<PathFit>();
            try
            {
                foreach (var path in paths) fits.Add(FitOf(path, share => Progress(name, (fits.Count + share) / paths.Count)));
            }
            finally
            {
                if (!Application.isBatchMode) EditorUtility.ClearProgressBar();
            }
            if (!fits.Exists(f => f.IsBetter)) return start;

            var result = Combine(runs, fits, target, start);
            if (runs.Count == 1) return result;
            // Bones before a branch have to do for all the paths, so together they can be worse than one by one.
            double before = 0.0, after = 0.0;
            for (int i = 0; i < runs.Count; i++)
            {
                float length = runs[i].Length.Sum();
                before += fits[i].StartError * length;
                after += paths[i].ErrorOf(result) * length;
            }
            return after < before ? result : start;
        }

        private static PathFit FitOf(ExactFitPath path, Func<float, bool> progress)
        {
            var key = path.Key();
            if (s_done.TryGetValue(key, out var known)) return known;
            if (s_stopped) throw new OperationCanceledException();
            var fit = path.Find(progress);
            Fitted++;
            if (s_done.Count >= kMostKept) s_done.Clear();
            s_done.Add(key, fit);
            return fit;
        }

        private static bool ShowProgress(string name, float share)
        {
            // The bar takes longer than a round of fitting.
            if (Application.isBatchMode || share > 0f && s_sinceShown.ElapsedMilliseconds < 50) return false;
            s_sinceShown.Restart();
            return EditorUtility.DisplayCancelableProgressBar(PhysicsConverterText.L("ypcFitting", "Fitting chains"), name, share);
        }

        #region Putting paths together

        /// <summary>The average by the length of the paths, for the bones that are in several of them and for the one force.</summary>
        private static FitResult Combine(List<ForceRun> runs, List<PathFit> fits, FitTarget target, FitResult start)
        {
            var result = new FitResult { Down = start.Down };
            result.Issues.AddRange(start.Issues);

            var sums = new Dictionary<BoneSample, (float length, float strength, float keep, float pull, float falloff)>();
            float all = 0f, scale = 0f;
            for (int r = 0; r < runs.Count; r++)
            {
                float length = runs[r].Length.Sum();
                all += length;
                scale += fits[r].Scale * length;
                for (int i = 0; i < runs[r].Bones.Length; i++)
                {
                    var bone = runs[r].Bones[i];
                    var segment = SegmentOf(fits[r], i, start.Segments[bone]);
                    sums.TryGetValue(bone, out var sum);
                    // A bone that goes all the way back does so in every path, and stays infinite here.
                    float strength = segment.Return < 1f ? segment.Return / (1f - segment.Return) : float.PositiveInfinity;
                    sums[bone] = (sum.length + length, sum.strength + strength * length, sum.keep + segment.Keep * length, sum.pull + segment.Pull * length, sum.falloff + segment.Falloff * length);
                }
            }
            scale /= all;
            result.AlwaysStep = start.AlwaysStep * scale;
            result.FalloffStep = start.FalloffStep * scale;
            float force = result.AlwaysStep + result.FalloffStep;

            foreach (var entry in sums)
            {
                var sum = entry.Value;
                float strength = sum.strength / sum.length, weight = Mathf.Max(Mathf.Min(strength, 1e6f), 1e-9f) * entry.Key.Length;
                float pull = target.OneForce ? force / weight : sum.pull / sum.length;
                result.Segments.Add(entry.Key, new SegmentForce
                {
                    Return = float.IsInfinity(strength) ? 1f : strength / (1f + strength),
                    Keep = sum.keep / sum.length,
                    Pull = pull,
                    Acceleration = 3600f * pull * weight,
                    Falloff = sum.falloff / sum.length,
                });
            }

            if (target.OneForce && force != 0f && !result.Issues.Exists(i => i.Key == "ypcGravityRuns"))
            {
                float most = fits.Max(f => f.Scale);
                if (most - fits.Min(f => f.Scale) >= 0.25f * most)
                    result.Issues.Add(new Issue(IssueLevel.Approximate, "ypcGravityRuns", "One gravity value for branches that hang differently"));
            }
            return result;
        }

        private static SegmentForce SegmentOf(PathFit fit, int i, SegmentForce start) => !fit.IsBetter ? start : new SegmentForce
        {
            Return = fit.Return[i],
            Keep = fit.Keep[i],
            Pull = fit.Pull[i],
            Falloff = fit.Falloff[i],
        };

        // Segments too short for a path do nothing. They get the values next to them, so that curves don't jump there.
        private static void AddShort(ChainSet set, FitResult start, FitResult result)
        {
            foreach (var chain in set.Chains)
            {
                var bones = chain.Bones;
                foreach (var bone in bones)
                    if (!bone.Anchored && !result.Segments.ContainsKey(bone) && result.Segments.TryGetValue(bones[bone.Parent], out var before)) result.Segments.Add(bone, before);
                for (int i = bones.Count - 1; i > 0; i--)
                {
                    if (bones[i].Anchored) continue;
                    var parent = bones[bones[i].Parent];
                    if (!parent.Anchored && !result.Segments.ContainsKey(parent) && result.Segments.TryGetValue(bones[i], out var after)) result.Segments.Add(parent, after);
                }
                foreach (var bone in bones)
                    if (!bone.Anchored && !result.Segments.ContainsKey(bone)) result.Segments.Add(bone, start.Segments[bone]);
            }
        }

        #endregion
    }
}
