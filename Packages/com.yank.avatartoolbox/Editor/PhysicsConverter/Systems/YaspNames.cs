using System;
using System.Collections.Generic;
using System.Linq;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// The names of the fields one type of YASP has. YASP renamed some fields before its first release without reading the old names, so a
    /// copy from before keeps the old ones in its type and in what it saved. A field is read and written under the newest name that the
    /// type has.
    /// </summary>
    internal sealed class YaspNames
    {
        // The newest name first.
        private static readonly Dictionary<string, string[]> kOlder = new Dictionary<string, string[]>
        {
            // Chains.
            ["returnStrength"] = new[] { "return", "pull" },
            ["sway"] = new[] { "spring" },
            ["inertia"] = new[] { "momentum" },
            ["angleLimitDegrees"] = new[] { "maxBendDegrees" },
            ["sideAngleLimitDegrees"] = new[] { "maxSideBendDegrees" },
            ["stretchLimit"] = new[] { "maxStretch" },
            ["squashLimit"] = new[] { "maxSquish" },
            ["stretchResponse"] = new[] { "stretchMotion" },
            ["resetOnDisable"] = new[] { "resetWhenDisabled" },
            // Animator Outputs.
            ["squashParameter"] = new[] { "squishParameter" },
            // Constraints.
            ["constrainedObject"] = new[] { "target" },
            ["objectIsAnimated"] = new[] { "targetIsAnimated" },
            ["rebakeOnRelease"] = new[] { "rebakeWhenReleased" },
        };

        private static readonly Dictionary<Type, YaspNames> s_types = new Dictionary<Type, YaspNames>();
        /// <summary>When no type is known: the newest names.</summary>
        public static readonly YaspNames Newest = new YaspNames(null);

        private readonly Type _type;
        private readonly Dictionary<string, string> _paths = new Dictionary<string, string>();

        private YaspNames(Type type) { _type = type; }

        public static YaspNames Of(Type type)
        {
            if (type == null) return Newest;
            if (!s_types.TryGetValue(type, out var names)) s_types.Add(type, names = new YaspNames(type));
            return names;
        }

        /// <summary>The path of a field by its newest name. <paramref name="parent"/>: the path it is in, with the dot.</summary>
        public string Path(string name, string parent = "")
        {
            if (_type == null || !kOlder.TryGetValue(name, out var older)) return parent + name;
            if (!_paths.TryGetValue(parent + name, out string path))
            {
                path = new[] { name }.Concat(older).Select(n => parent + n).FirstOrDefault(p => TypeCheck.Missing(_type, new[] { p }).Count == 0) ?? parent + name;
                _paths.Add(parent + name, path);
            }
            return path;
        }
    }
}
