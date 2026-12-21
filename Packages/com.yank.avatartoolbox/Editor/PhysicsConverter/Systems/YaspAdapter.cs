using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// The chains and colliders of YASP. They move by the rules of PhysBone 1.1 and keep nearly the same settings under other
    /// names, with a curve and a switch for it in every number. This part reads; writing is in YaspAdapter.Plan.cs.
    /// </summary>
    public sealed partial class YaspAdapter : PhysBoneRules
    {
        /// <summary>The number of the system.</summary>
        public const SystemId Yasp = SystemId.Yasp;

        private const string kChain = "YanK.Yasp.YaspChain", kCollider = "YanK.Yasp.YaspCollider";
        private const string kGrabber = "YanK.Yasp.YaspGrabber", kMouseGrabber = "YanK.Yasp.YaspMouseGrabber", kWind = "YanK.Yasp.YaspWind";
        private const string kOutput = "YanK.Yasp.YaspAnimatorOutput";
        // What this tool knows. Data of a newer version could mean something else.
        private const int kDataVersion = 1, kModel = 1;

        // Numbers with a curve that have another name than in PhysBone. Inertia is a name of YASP's own.
        private static readonly Dictionary<string, string> kNumberNames = new Dictionary<string, string>
        {
            ["pull"] = "returnStrength",
            ["spring"] = "sway",
            ["immobile"] = "steadiness",
            ["maxAngleX"] = "angleLimitDegrees",
            ["maxAngleZ"] = "sideAngleLimitDegrees",
            ["maxStretch"] = "stretchLimit",
            ["maxSquish"] = "squashLimit",
            ["stretchMotion"] = "stretchResponse",
        };

        // Numbers that have had the same name in every version; the others are in Names.
        private static readonly string[] kNumbers =
        {
            "stiffness", "gravity", "gravityFalloff", "steadiness", "wind", "limitPitchDegrees", "limitYawDegrees", "limitRollDegrees", "radius",
        };

        private static readonly string[] kParameters = { "angleParameter", "stretchParameter", "squashParameter", "grabbedParameter", "posedParameter" };
        /// <summary>What PhysBone puts after its Parameter for the same values, in the order of <see cref="kParameters"/>; the first three are Float, the others Bool.</summary>
        private static readonly string[] kEndings = { "_Angle", "_Stretch", "_Squish", "_IsGrabbed", "_IsPosed" };
        private const int kFloats = 3;

        private static readonly TypeSpec OutputType = new TypeSpec(kOutput)
        {
            CreateIn = new[] { "YanK.Yasp" },
            Expected = new[] { "dataVersion", "chain", "animator", "angleParameter", "stretchParameter", "grabbedParameter", "posedParameter" },
        };

        /// <summary>
        /// The names one type has. YASP renamed some fields before its first release without reading the old names, so a copy from
        /// before keeps the old ones in its type and in what it saved. A field is read and written under the newest name that the
        /// type has.
        /// </summary>
        private sealed class Names
        {
            // The newest name first.
            private static readonly Dictionary<string, string[]> kOlder = new Dictionary<string, string[]>
            {
                ["returnStrength"] = new[] { "return", "pull" },
                ["sway"] = new[] { "spring" },
                ["inertia"] = new[] { "momentum" },
                ["angleLimitDegrees"] = new[] { "maxBendDegrees" },
                ["sideAngleLimitDegrees"] = new[] { "maxSideBendDegrees" },
                ["stretchLimit"] = new[] { "maxStretch" },
                ["squashLimit"] = new[] { "maxSquish" },
                ["stretchResponse"] = new[] { "stretchMotion" },
                ["resetOnDisable"] = new[] { "resetWhenDisabled" },
                ["squashParameter"] = new[] { "squishParameter" },
            };

            private static readonly Dictionary<System.Type, Names> s_types = new Dictionary<System.Type, Names>();
            /// <summary>When no type is known: the newest names.</summary>
            public static readonly Names Newest = new Names(null);

            private readonly System.Type _type;
            private readonly Dictionary<string, string> _paths = new Dictionary<string, string>();
            /// <summary>The <see cref="ChainRules"/> with these names, made when first needed.</summary>
            public IReadOnlyList<MirrorRule> Rules;

            private Names(System.Type type) { _type = type; }

            public static Names Of(System.Type type)
            {
                if (type == null) return Newest;
                if (!s_types.TryGetValue(type, out var names)) s_types.Add(type, names = new Names(type));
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

        // Those of the component being read, or of the type being added.
        private Names _names = Names.Newest;

        private static PhysBoneNames NewChainNames() => new PhysBoneNames
        {
            Paths = new Dictionary<string, string>
            {
                ["rootTransform"] = "root",
                ["ignoreTransforms"] = "ignored",
                ["ignoreOtherPhysBones"] = "excludeOtherChains",
                ["endpointPosition"] = "tipOffset",
                ["multiChildType"] = "branchMode",
                ["version"] = "settings.model",
                ["integrationType"] = "settings.motionMode",
                ["immobileType"] = "settings.steadyMode",
                ["limitType"] = "settings.limitMode",
                ["allowCollision"] = "useGlobalColliders",
                ["allowGrabbing"] = "canBeGrabbed",
                ["allowPosing"] = "canBePosed",
                ["grabMovement"] = "settings.grabFollow",
                // A held joint always stays where it was taken.
                ["snapToHand"] = null,
            },
            Switches = new[] { "allowCollision", "allowGrabbing", "allowPosing" },
            LimitRotation = null,
            LimitAngles = new[] { "limitPitchDegrees", "limitYawDegrees", "limitRollDegrees" },
            // As in a new component: switching the curve on changes nothing until it is edited.
            NoCurve = FieldValue.Of(AnimationCurve.Constant(0f, 1f, 1f)),
        };

        private static readonly PhysBoneNames kColliderNames = new PhysBoneNames
        {
            Paths = new Dictionary<string, string>
            {
                ["rootTransform"] = "root",
                ["shapeType"] = "shape",
                ["insideBounds"] = "keepInside",
                ["rotation"] = "rotationDegrees",
            },
        };

        private CurveSlot Number(string name)
        {
            string own = _names.Path(kNumberNames.TryGetValue(name, out string renamed) ? renamed : name, "settings.");
            return new CurveSlot($"{own}.value", $"{own}.curve", $"{own}.useCurve");
        }

        public YaspAdapter() : base(
            new TypeSpec(kChain)
            {
                CreateIn = new[] { "YanK.Yasp" },
                Essential = new[] { "root" },
                // Only what every version has.
                Expected = new[]
                {
                    "dataVersion", "ignored", "excludeOtherChains", "tipOffset", "branchMode", "colliders", "useGlobalColliders", "settings.model",
                    "settings.motionMode", "settings.steadyMode", "settings.limitMode", "settings.grabFollow", "bonesAreAnimated", "settingsAreAnimated",
                    "detectTeleports", "teleportSpeed", "settleSeconds", "pauseWhenInvisible", "movementBase", "canBeGrabbed", "canBePosed",
                }.Concat(kNumbers.SelectMany(n => new[] { $"settings.{n}.value", $"settings.{n}.useCurve", $"settings.{n}.curve" })).ToArray(),
            },
            new TypeSpec(kCollider)
            {
                CreateIn = new[] { "YanK.Yasp" },
                Expected = new[] { "root", "shape", "radius", "height", "position", "rotationDegrees", "keepInside", "bonesAsSpheres", "isGlobal" },
            },
            NewChainNames(), kColliderNames)
        {
            ChainNames.Curves = Number;
        }

        public override SystemId Id => Yasp;
        public override string DisplayName => "YASP";

        protected override int MostColliders => int.MaxValue;

        private static readonly System.Func<System.Func<string, FieldValue>, bool> kSimple = other => other("settings.motionMode").Int == 0;
        private static readonly System.Func<System.Func<string, FieldValue>, bool> kAdvanced = other => other("settings.motionMode").Int != 0;
        private static FieldValue ToChoice(FieldValue on) => FieldValue.OfEnum(on.Bool ? 1 : 0);
        // "Other" lets more than nobody do it.
        private static FieldValue ToSwitch(FieldValue choice) => FieldValue.Of(choice.Int != 0);
        // YASP keeps its numbers in these ranges and puts them back when it loads; a PhysBone can hold one outside them (a negative radius,
        // which collides with nothing, as 0 does), and copied as it is that would not read back.
        private static System.Func<FieldValue, FieldValue> Within(float min, float max = float.MaxValue) => v => FieldValue.Of(Mathf.Clamp(v.Float, min, max));

        protected override IReadOnlyList<MirrorRule> ChainRules => _names.Rules ??= NewChainRules();

        private MirrorRule[] NewChainRules() => new[]
        {
            new MirrorRule("endpointPosition", "tipOffset"),
            new MirrorRule("multiChildType", "branchMode"),
            new MirrorRule("ignoreOtherPhysBones", "excludeOtherChains"),
            new MirrorRule("immobileType", "settings.steadyMode"),
            new MirrorRule("immobile", Number("immobile"), CurveAxis.BoneIndex, write: Within(0f, 1f)),
            new MirrorRule("limitType", "settings.limitMode"),
            new MirrorRule("maxAngleX", Number("maxAngleX"), CurveAxis.BoneIndex, write: Within(0f, 180f)),
            new MirrorRule("maxAngleZ", Number("maxAngleZ"), CurveAxis.BoneIndex, write: Within(0f, 180f)),
            new MirrorRule("maxStretch", Number("maxStretch"), CurveAxis.BoneIndex, write: Within(0f)),
            new MirrorRule("maxSquish", Number("maxSquish"), CurveAxis.BoneIndex, write: Within(0f, 1f)),
            new MirrorRule("radius", Number("radius"), sameAxis: true, write: Within(0f)),
            new MirrorRule("allowCollision", "useGlobalColliders", read: ToChoice, write: ToSwitch),
            new MirrorRule("allowGrabbing", "canBeGrabbed", read: ToChoice, write: ToSwitch),
            new MirrorRule("allowPosing", "canBePosed", read: ToChoice, write: ToSwitch),
            new MirrorRule("grabMovement", "settings.grabFollow", write: Within(0f, 1f)),
            new MirrorRule("version", "settings.model", group: ForceGroup),
            new MirrorRule("integrationType", "settings.motionMode", group: ForceGroup),
            new MirrorRule("pull", Number("pull"), CurveAxis.BoneIndex, group: ForceGroup, write: Within(0f, 1f)),
            // Spring of PhysBone is Inertia in Advanced mode.
            new MirrorRule("spring", Number("spring"), CurveAxis.BoneIndex, group: ForceGroup, readWhen: kSimple, write: Within(0f, 1f)),
            new MirrorRule("spring", Number("inertia"), CurveAxis.BoneIndex, group: ForceGroup, readWhen: kAdvanced, write: Within(0f, 1f)),
            new MirrorRule("stiffness", Number("stiffness"), CurveAxis.BoneIndex, group: ForceGroup, write: Within(0f, 1f)),
            new MirrorRule("gravity", Number("gravity"), CurveAxis.BoneIndex, group: ForceGroup, write: Within(-1f, 1f)),
            new MirrorRule("gravityFalloff", Number("gravityFalloff"), CurveAxis.BoneIndex, group: ForceGroup, write: Within(0f, 1f)),
        };

        protected override IReadOnlyList<MirrorRule> ColliderRules { get; } = new[]
        {
            new MirrorRule("shapeType", "shape"),
            new MirrorRule("radius", "radius"),
            new MirrorRule("height", "height"),
            new MirrorRule("position", "position"),
            new MirrorRule("rotation", "rotationDegrees", read: v => FieldValue.Of(Quaternion.Euler(v.Vector3)), write: v => Degrees(v.Quaternion)),
            new MirrorRule("insideBounds", "keepInside"),
            new MirrorRule("bonesAsSpheres", "bonesAsSpheres"),
        };

        private static FieldValue Degrees(Quaternion rotation) => FieldValue.Of(Signed(rotation.eulerAngles));
        private static Vector3 Signed(Vector3 degrees) => new Vector3(Mathf.DeltaAngle(0f, degrees.x), Mathf.DeltaAngle(0f, degrees.y), Mathf.DeltaAngle(0f, degrees.z));

        #region Reading

        /// <summary>What the rest of the source says about the component that is being read. Components are read one at a time.</summary>
        private sealed class Around
        {
            /// <summary>Things said once for all chains of a source, for those that every chain has from the start.</summary>
            public HashSet<string> Told;
            public bool Wind, Hands;
            /// <summary>Animator outputs that read the chain, by their parameters.</summary>
            public readonly List<string> Outputs = new List<string>();
            /// <summary>See <see cref="ChainSet.Parameter"/>.</summary>
            public string Parameter;
        }

        private Around _around;

        protected override bool Runs(Component component, Transform root, ReadContext context)
        {
            _names = Names.Of(component.GetType());
            using (var data = new SerializedObject(component))
            {
                int version = data.FindProperty("dataVersion")?.intValue ?? kDataVersion, model = data.FindProperty("settings.model")?.intValue ?? kModel;
                if (version > kDataVersion || model > kModel)
                {
                    context.Report(new Issue(IssueLevel.Error, "ypcNewerData", "Saved by a newer version of {0}. Not converted, so that nothing in it is lost", Id));
                    return false;
                }
            }

            _around = new Around
            {
                Told = context.Shared((Id, "told", context.Root.Root), () => new HashSet<string>()),
                Wind = context.Shared((Id, "wind", context.Root.Root), () => HasWind(context)),
                Hands = context.Components(kGrabber).Count > 0 || context.Components(kMouseGrabber).Count > 0,
            };
            var named = new List<(string ending, string name)>();
            foreach (var output in context.Components(kOutput))
                using (var data = new SerializedObject(output))
                {
                    if (data.FindProperty("chain")?.objectReferenceValue != component) continue;
                    var names = Names.Of(output.GetType());
                    for (int i = 0; i < kParameters.Length; i++)
                    {
                        string path = names.Path(kParameters[i]), name = data.FindProperty(path)?.stringValue;
                        if (string.IsNullOrEmpty(name)) continue;
                        _around.Outputs.Add(output.GetType().Name + "." + path);
                        named.Add((kEndings[i], name));
                    }
                }
            _around.Parameter = ParameterOf(named);
            return true;
        }

        /// <summary>The Parameter of PhysBone that gives the same names: only when all of them are one start and the ending PhysBone puts after it for that value.</summary>
        private static string ParameterOf(List<(string ending, string name)> named)
        {
            var starts = named.Select(n => n.name.Length > n.ending.Length && n.name.EndsWith(n.ending, System.StringComparison.Ordinal) ? n.name.Substring(0, n.name.Length - n.ending.Length) : null).Distinct().ToList();
            return starts.Count == 1 ? starts[0] : null;
        }

        /// <summary>A wind anywhere in the scene blows on the chains, also on those of a prefab that is opened on its own.</summary>
        private static bool HasWind(ReadContext context)
        {
            if (context.Components(kWind).Count > 0) return true;
            var scene = context.Root.Root.scene;
            if (!scene.IsValid() || !scene.isLoaded) return false;
            foreach (var type in context.Types.Find(kWind))
                foreach (var top in scene.GetRootGameObjects())
                    if (top.GetComponentsInChildren(type, true).Length > 0) return true;
            return false;
        }

        protected override string ReadSpringName(Fields fields, bool simplified)
        {
            InactiveNumbers(fields, simplified ? "inertia" : "spring");
            return simplified ? "spring" : "inertia";
        }

        protected override void ReadLimitNames(Fields fields, int kind, out string main, out string yaw)
        {
            main = kind != 0 ? "maxAngleX" : null;
            yaw = kind == (int)LimitShape.Polar ? "maxAngleZ" : null;
            if (main == null) InactiveNumbers(fields, "maxAngleX");
            if (yaw == null) InactiveNumbers(fields, "maxAngleZ");
        }

        // It has no filter: a chain collides with every global collider but those on its own bones.
        protected override GlobalCollision ReadFilter(Fields fields, int allow, Transform root) => allow != 0 ? new GlobalCollision() : null;

        protected override void ReadOwn(Fields fields, ChainSet set, bool collides)
        {
            var around = _around;
            _around = null;
            set.FollowsAnimation = fields.Bool("bonesAreAnimated", Feature.AnimatedRest, false);
            set.ResetOnDisable = fields.Bool(_names.Path("resetOnDisable"), Feature.ResetOnDisable, false);
            fields.Bool("settingsAreAnimated", Feature.Other, false);
            fields.Float("settleSeconds", Feature.Other, 0f);
            fields.Reference<Transform>("movementBase", Feature.Other);
            fields.Ignore("dataVersion");

            // Every chain does it from the start, so it is told once.
            if (fields.Bool("detectTeleports", Feature.None))
            {
                fields.Float("teleportSpeed", Feature.None);
                Once(around, set, Feature.Teleport, "detectTeleports");
            }
            else fields.Inactive("teleportSpeed");
            if (fields.Bool("pauseWhenInvisible", Feature.None, false)) Once(around, set, Feature.Culling, "pauseWhenInvisible");

            // Without a wind it does nothing.
            var wind = ChainNames.Curve("wind");
            if (around.Wind && fields.Float(wind.Value, Feature.None) > 0f) Once(around, set, Feature.Wind, wind.Value);
            fields.Ignore("settings.wind");

            // Hands of this kind only hold YASP chains.
            bool held = collides && (Choice(fields, "allowGrabbing", Feature.None) != 0 || Choice(fields, "allowPosing", Feature.None) != 0);
            if (around.Hands && held) Once(around, set, Feature.Other, "YASP Grabber");
            foreach (string output in around.Outputs) set.Used.Add(Feature.Parameters, output);
            set.Parameter = around.Parameter;
        }

        private static void Once(Around around, ChainSet set, Feature feature, string path)
        {
            if (around.Told.Add(feature + path)) set.Used.Add(feature, path);
        }

        #endregion

        #region Colliders

        protected override string SpheresOnlyName => "bonesAsSpheres";
        protected override Quaternion ReadRotation(Fields fields) => Quaternion.Euler(fields.Vector("rotationDegrees", Feature.None));
        protected override FieldValue RotationField(Quaternion rotation) => Degrees(rotation);

        protected override GlobalCollision ReadGlobal(Fields fields, FeatureLog log) => fields.Bool("isGlobal", Feature.GlobalCollision, false) ? new GlobalCollision() : null;

        #endregion
    }
}
