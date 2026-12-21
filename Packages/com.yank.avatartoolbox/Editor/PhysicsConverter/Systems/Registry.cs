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
            new YaspAdapter(),
            new UnityConstraintAdapter(),
            new VrcConstraintAdapter(),
            new ImitatedConstraintAdapter(),
            new YaspConstraintAdapter(),
        };

        /// <summary>In the order of <see cref="SystemId"/>.</summary>
        public static IReadOnlyList<ISystemAdapter> Adapters { get; } = s_all.OrderBy(a => a.Id).ToArray();

        /// <summary>Null when there is no adapter for the system.</summary>
        public static ISystemAdapter Of(SystemId id) => Adapters.FirstOrDefault(a => a.Id == id);
    }
}
