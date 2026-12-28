using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // Several sources in one component. Each keeps a plan item of its own, with what there is to say about it, its animations and
    // its original; the component is an item that all of them need, as they do a collider.
    internal sealed partial class Planning
    {
        /// <summary>Sources that are planned together, of one session.</summary>
        internal sealed class Merge
        {
            public readonly List<Draft> Drafts;
            /// <summary>By the user, in this order.</summary>
            public readonly bool Picked;
            /// <summary>The common components, once planned.</summary>
            public readonly List<Draft> Components = new List<Draft>();
            /// <summary>Puts each of the <see cref="Drafts"/> back to how it was before.</summary>
            private readonly List<Action> _undo;

            public Merge(List<Draft> drafts, bool picked)
            {
                Drafts = drafts;
                Picked = picked;
                _undo = drafts.ConvertAll(d => d.Remember());
            }

            public void Undo(Predicate<Draft> of)
            {
                for (int i = 0; i < Drafts.Count; i++)
                    if (of(Drafts[i])) _undo[i]();
            }
        }

        /// <summary>Of the session that is being planned.</summary>
        private readonly List<Merge> _merges = new List<Merge>();

        private void PlanItems(SessionDraft session)
        {
            FindMerges(session);
            foreach (var draft in session.Converted)
            {
                if (draft.Planned) continue;
                var merge = _merges.Find(m => m.Drafts.Contains(draft));
                if (merge == null) PlanItem(draft);
                else PlanTogether(merge);
            }
        }

        // ── What goes together ──

        private void FindMerges(SessionDraft session)
        {
            _merges.Clear();
            var left = session.Converted.FindAll(d => d.Source.Model is ChainSet);
            foreach (var picked in Request.Merged)
            {
                var drafts = picked.Select(i => left.Find(d => d.Source == i)).Where(d => d != null).Distinct().ToList();
                // They stay as the user wants them, also when only one is left.
                left.RemoveAll(drafts.Contains);
                if (drafts.Count == 0) continue;
                if (_sessions.Exists(s => s != session && s.Converted.Exists(d => picked.Contains(d.Source))))
                    foreach (var draft in drafts) draft.Tell(new Issue(IssueLevel.Warning, "ypcMergeFiles", "Not in one component with what is in another file"));
                if (drafts.Count < 2) continue;
                if (TakesSeveralRoots(drafts[0].Item.Target)) _merges.Add(new Merge(drafts, true));
                else
                    foreach (var draft in drafts) draft.Tell(new Issue(IssueLevel.Note, "ypcMergeOneRoot", "{0} takes one root per component, so these stay separate", draft.Item.Target));
            }

            if (!Request.Options.MergeSameSettings) return;
            var alike = new List<List<Draft>>();
            using (var settings = new SourceSettings())
                foreach (var draft in left)
                {
                    if (!TakesSeveralRoots(draft.Item.Target)) continue;
                    var same = alike.Find(a => AreAlike(a[0], draft, settings));
                    if (same != null) same.Add(draft);
                    else alike.Add(new List<Draft> { draft });
                }
            _merges.AddRange(alike.Where(a => a.Count > 1).Select(a => new Merge(a, false)));
        }

        private bool TakesSeveralRoots(SystemId target) => AdapterOf(target) is IMergingAdapter adapter && adapter.TakesSeveralRoots(Types);

        /// <summary>Whether two sources have the same settings and always run at the same time. How they swing in the target is for its adapter to say.</summary>
        private bool AreAlike(Draft a, Draft b, SourceSettings settings) =>
            a.Source.System == b.Source.System && a.Root == b.Root && a.Source.Model.Enabled == b.Source.Model.Enabled
            && SwitchesOf(a).SetEquals(SwitchesOf(b)) && !IsAnimated(a) && !IsAnimated(b) && settings.AreSame(a.Source, b.Source, AdapterOf(a.Source.System));

        /// <summary>The objects with which an animation turns the source on and off.</summary>
        private HashSet<GameObject> SwitchesOf(Draft draft)
        {
            var switches = new HashSet<GameObject>();
            var host = draft.Source.Model.Host ? draft.Source.Model.Host : draft.Source.Component.gameObject;
            for (var t = host.transform; t; t = t.parent)
                if (Animations.TurnsOnOrOff(new[] { t.gameObject })) switches.Add(t.gameObject);
            return switches;
        }

        /// <summary>An animation turns only this component on, or changes its settings.</summary>
        private bool IsAnimated(Draft draft) => Animations.Has(draft.Source.Component.gameObject, draft.Source.Component.GetType());

        // ── Planning them ──

        private void PlanTogether(Merge merge)
        {
            var session = merge.Drafts[0].Session;
            foreach (var draft in merge.Drafts) draft.Planned = true;
            Issue reason = null;
            try { ((IMergingAdapter)AdapterOf(merge.Drafts[0].Item.Target)).PlanTogether(new MergeContext(this, merge)); }
            catch (Exception e) when (!(e is OperationCanceledException)) { reason = Scanner.Unexpected(e); }
            reason ??= WhyNot(merge);
            if (reason != null)
            {
                PlanApart(merge, reason);
                return;
            }

            foreach (var draft in merge.Drafts) draft.Absorb();
            var blocked = merge.Drafts.FindAll(d => d.Blocked);
            if (blocked.Count == 0) return;
            bool within = blocked.Exists(d => d.Merged.Any());
            foreach (var draft in blocked) draft.Drop();
            session.UpdateItems();
            if (within) PlanWithout(merge, blocked);
        }

        /// <summary>What is wrong with a common component itself; null when nothing is.</summary>
        private static Issue WhyNot(Merge merge) => merge.Components.SelectMany(c => c.Told).FirstOrDefault(i => i.Level == IssueLevel.Error);

        /// <summary>Whether it could not be converted without the common component either.</summary>
        private static bool IsBlockedAlone(Draft draft)
        {
            var seen = new HashSet<Draft>();
            bool Fails(Draft d) => seen.Add(d) && (d.Told.Exists(i => i.Level == IssueLevel.Error) || d.Needs.Exists(n => n.Item.Merges.Count == 0 && Fails(n)));
            return Fails(draft);
        }

        /// <summary>Each on its own after all. For those the user has picked the list says why.</summary>
        private void PlanApart(Merge merge, Issue reason)
        {
            _merges.Remove(merge);
            var left = merge.Drafts.FindAll(d => !d.Blocked || d.Merged.Any());
            foreach (var draft in merge.Drafts.Except(left)) draft.Drop();
            merge.Drafts[0].Session.UpdateItems();
            merge.Undo(left.Contains);
            foreach (var draft in left)
            {
                if (merge.Picked)
                {
                    draft.Tell(new Issue(IssueLevel.Warning, "ypcMergeFailed", "Could not go into one component with the others"));
                    var why = new Issue(IssueLevel.Warning, reason.Key, reason.Fallback, reason.Args);
                    why.Objects.AddRange(reason.Objects);
                    draft.Tell(why);
                }
                PlanItem(draft);
            }
        }

        /// <summary>The others together once more, when some of them can't be converted.</summary>
        private void PlanWithout(Merge merge, List<Draft> gone)
        {
            _merges.Remove(merge);
            var left = merge.Drafts.FindAll(d => !gone.Contains(d) && (!d.Blocked || d.Merged.Any()));
            merge.Undo(left.Contains);
            if (left.Count == 1) PlanItem(left[0]);
            if (left.Count < 2) return;
            var next = new Merge(left, merge.Picked);
            _merges.Add(next);
            PlanTogether(next);
        }
    }
}
