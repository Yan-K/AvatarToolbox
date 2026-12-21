using System.Collections.Generic;
using System.Linq;

namespace YanK.PhysicsConverter
{
    /// <summary>All adapters. The window, the scanner and the planner take them from here.</summary>
    public static class Registry
    {
        // One line for each adapter, in any order.
        private static readonly ISystemAdapter[] s_all =
        {
            new PhysBoneAdapter(),
            new DynamicBoneAdapter(),
            new SpringBone10Adapter(),
            new SpringBone0Adapter(),
            new MagicaCloth2Adapter(),
            new ImitatedPhysicsAdapter(),
            new JigglePhysicsAdapter(),
            new UnityConstraintAdapter(),
            new VrcConstraintAdapter(),
            new ImitatedConstraintAdapter(),
        };

        /// <summary>In the order of <see cref="SystemId"/>.</summary>
        public static IReadOnlyList<ISystemAdapter> Adapters { get; } = s_all.OrderBy(a => a.Id).ToArray();

        /// <summary>
        /// Systems that the window lists as targets before there is an adapter for them, so that users know they are coming. Each
        /// one goes from here when its adapter is added above.
        /// </summary>
        public static IReadOnlyList<ListedSystem> Upcoming { get; } = new[]
        {
            new ListedSystem("YASP", Category.Physics, "YanK.Yasp.YaspChain"),
            new ListedSystem("YASP Constraints", Category.Constraint, "YanK.Yasp.YaspParentConstraint", "YanK.Yasp.YaspPositionConstraint",
                "YanK.Yasp.YaspRotationConstraint", "YanK.Yasp.YaspScaleConstraint", "YanK.Yasp.YaspAimConstraint", "YanK.Yasp.YaspLookAtConstraint"),
        };

        /// <summary>Null when there is no adapter for the system.</summary>
        public static ISystemAdapter Of(SystemId id) => Adapters.FirstOrDefault(a => a.Id == id);
    }

    /// <summary>A system that can't be converted to yet, known by name only.</summary>
    public sealed class ListedSystem
    {
        /// <summary>The name of the product, which is not translated.</summary>
        public readonly string DisplayName;
        public readonly Category Category;
        /// <summary>Its component types, with the namespace.</summary>
        public readonly string[] Types;

        public ListedSystem(string displayName, Category category, params string[] types)
        {
            DisplayName = displayName;
            Category = category;
            Types = types;
        }

        public bool IsInstalled(ITypeFinder finder) => Types.Any(t => finder.Find(t).Count > 0);
    }
}
