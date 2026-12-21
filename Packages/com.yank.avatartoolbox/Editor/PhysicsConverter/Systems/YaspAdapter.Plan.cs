using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // Writing. YASP has no filters for who may collide or grab: a chain that may do it with some does it with everyone.
    public sealed partial class YaspAdapter
    {
        private static readonly string[] kForces = { ForceGroup };

        /// <summary>The settings of PhysBone 1.1 move the same here, so they are taken as they are, Simplified mode and curves included.</summary>
        protected override ICollection<string> CopiedGroups(ChainSet set) =>
            set.System == SystemId.PhysBone && set.Mirror != null && set.Mirror.Values.TryGetValue("version", out var version) && version.Int == 1 ? kForces : null;

        protected override IReadOnlyList<string> SpringNames { get; } = new[] { "inertia", "spring" };

        protected override void Adding(System.Type type) => _names = Names.Of(type);

        // As the Inspector of YASP calls them: without the unit, and Return Strength only Return.
        protected override string Label(string name)
        {
            const string unit = " Degrees";
            string own = kNumberNames.TryGetValue(name, out string renamed) ? renamed : name;
            if (own == "returnStrength") return "Return";
            string label = ObjectNames.NicifyVariableName(own);
            return label.EndsWith(unit, System.StringComparison.Ordinal) ? label.Substring(0, label.Length - unit.Length) : label;
        }

        // The same choice as for PhysBone: users don't think of them as two.
        protected override bool AddsInteraction(SystemId source, ConvertOptions options) => options.PhysBoneInteraction && source != SystemId.ImitatedPhysics;

        protected override bool CanAdd(SourceItem item, Chain chain, PlanContext context) => true;

        protected override void WriteLimitAngles(Sheet sheet, CurveParam main, CurveParam yaw)
        {
            sheet.Write("maxAngleX", main);
            sheet.Write("maxAngleZ", yaw);
        }

        protected override void WriteFilter(Sheet sheet, GlobalCollision collision)
        {
            var context = sheet.Context;
            bool filtered = collision != null && collision.Filtered, added = AddsInteraction(sheet.Set.System, context.Options);
            bool global = sheet.IsFamily && sheet.Set.Mirror.Values.TryGetValue("allowCollision", out var copied) ? copied.Int != 0 : added || collision != null;
            if (filtered && !collision.Self && !collision.Others && !added)
            {
                // Nobody is left to collide with.
                global = false;
                context.Ops.Set(sheet.Component, ChainNames.Path("allowCollision"), FieldValue.Of(false));
            }
            else if (filtered && collision.Self != collision.Others)
                sheet.Report(IssueLevel.Approximate, "ypcCollideAll", "Collision only with some players becomes collision with everyone", Feature.CollisionFilter);

            var filters = sheet.Set.Used.InUse.TryGetValue(Feature.CollisionFilter, out var paths) ? paths : new List<string>();
            if (filters.Exists(p => p.StartsWith("grabFilter.") || p.StartsWith("poseFilter.")))
                sheet.Report(IssueLevel.Approximate, "ypcGrabOther", "Grabbing only for some players becomes grabbing for everyone", Feature.CollisionFilter);
            if (filters.Exists(p => p.EndsWith("contentTypes"))) sheet.Context.Report(Lost(Feature.CollisionFilter));
            context.Handled(Feature.CollisionFilter);
        }

        protected override void WriteOwn(Sheet sheet)
        {
            var context = sheet.Context;
            sheet.Write("bonesAreAnimated", FieldValue.Of(sheet.Set.FollowsAnimation));
            sheet.Write(_names.Path("resetOnDisable"), FieldValue.Of(sheet.Set.ResetOnDisable));
            sheet.Write("settingsAreAnimated", FieldValue.Of(false));
            sheet.Write("detectTeleports", FieldValue.Of(true));
            sheet.Write("teleportSpeed", FieldValue.Of(30f));
            sheet.Write("settleSeconds", FieldValue.Of(0f));
            sheet.Write("pauseWhenInvisible", FieldValue.Of(false));
            sheet.Write("movementBase", FieldValue.Of(ObjectRef.Null));
            sheet.Write("wind", new CurveParam { Value = 1f });
            context.Handled(Feature.ResetOnDisable, Feature.Teleport);

            if (sheet.IsFamily && sheet.Set.Mirror.Values.TryGetValue("snapToHand", out var snap) && snap.Bool)
            {
                var issue = new Issue(IssueLevel.Lost, "ypcLost", "{1} has no {0}", ObjectNames.NicifyVariableName("snapToHand"), Id) { Feature = Feature.Other };
                issue.Fields.Add("snapToHand");
                context.Report(issue);
            }
        }

        private Issue Lost(Feature feature) => new Issue(IssueLevel.Lost, "ypcLost", "{1} has no {0}", feature, Id) { Feature = feature };

        protected override void WriteGlobal(ColliderSpec collider, ObjectRef component, PlanContext context)
        {
            var global = collider.Global;
            bool filtered = global != null && global.Filtered;
            context.Ops.Set(component, "isGlobal", FieldValue.Of(global != null && (!filtered || global.Self || global.Others)));
            context.Handled(Feature.GlobalCollision);

            bool kinds = collider.Used.InUse.TryGetValue(Feature.CollisionFilter, out var paths) && paths.Any(p => p.EndsWith("Flags"));
            if (kinds) context.Report(Lost(Feature.CollisionFilter));
            else if (filtered && global.Self != global.Others)
                context.Report(new Issue(IssueLevel.Approximate, "ypcCollideAll", "Collision only with some players becomes collision with everyone") { Feature = Feature.CollisionFilter });
            context.Handled(Feature.CollisionFilter);
        }
    }
}
