using System;
using System.Collections.Generic;
using System.Linq;

namespace YanK.MaterialConverter
{
    /// <summary>The small text at the right of a target. Only NotInstalled can't be picked, the others are reminders.</summary>
    internal enum TargetNote { None, NeedsBuiltIn, NeedsUrp, NeedsHdrp, NeedsNewerUrp, NotInstalled }

    /// <summary>One line of the target list: a family, or a variant below it.</summary>
    internal class TargetEntry
    {
        public string id;                                          // what YMC_Target keeps: row:liltoon, liltoon/lts, shader:GUID:fileID. Never changes
        public string name;                                        // a product name, not translated
        public TargetNote note;
        public int urpMajor;                                       // for NeedsNewerUrp: the version it needs
        public bool CanPick => note != TargetNote.NotInstalled;
    }

    /// <summary>One of the 16 families, always listed.</summary>
    internal sealed class TargetRow : TargetEntry
    {
        public FamilyGroup group;
        public IReadOnlyList<TargetEntry> variants = Array.Empty<TargetEntry>();   // what is in this project besides the family itself; empty = no arrow
    }

    /// <summary>One shader of All Shaders.</summary>
    internal sealed class TargetShader : TargetEntry
    {
        public bool hidden;                                        // its name starts with Hidden/: only listed when searched for
    }

    /// <summary>What the user picked, ready to convert to.</summary>
    internal sealed class ConversionTarget
    {
        public TargetEntry entry;                                  // for a shader of All Shaders that is not one of the 16 rows: the line for the group Other
        public string id => entry.id;
        public string name => entry.name;
        /// <summary>What copies end with by default, for example _Poiyomi.</summary>
        public string Ending;
        /// <summary>False = only the generic family can write it, so its properties may have to be matched by the user first.</summary>
        public bool IsKnown = true;
        /// <summary>The family and <see cref="WriteOptions.variant"/> for one material: rows with several families choose by what the source is.</summary>
        public Func<MaterialModel, (ShaderFamily family, string variant)> For;
        /// <summary>Whether a material already has this shader, so there is nothing to convert. Compares family and variant, not only the GUID.</summary>
        public Func<DetectResult, string, long, bool> IsAlready;
    }

    /// <summary>What the window offers as target. The window asks for nothing else and works nothing out itself.</summary>
    internal static class TargetList
    {
        /// <summary>The list is another one now: shaders were imported or removed, the pipeline changed, or the search in the background found more.</summary>
        public static event Action Changed;
        internal static void RaiseChanged() => Changed?.Invoke();

        /// <summary>Always the 16 rows of ui.md §5, in their order. Cached: can be asked on every repaint.</summary>
        public static IReadOnlyList<TargetRow> Rows()
        {
            var now = (ShaderIndex.Version, ActivePipeline.Current);
            if (s_rows != null && now == s_rowsState) return s_rows;
            s_rowsState = now;
            return s_rows = s_table.Select(MakeRow).ToList();
        }

        /// <summary>Every shader in the project by name, the hidden ones too.</summary>
        public static IReadOnlyList<TargetShader> AllShaders()
        {
            if (s_shaders != null && s_shadersVersion == ShaderIndex.Version) return s_shaders;
            s_shadersVersion = ShaderIndex.Version;
            return s_shaders = ShaderIndex.Current.Shaders.GroupBy(e => ShaderId(e)).Select(g => g.First())
                .Select(e => new TargetShader { id = ShaderId(e), name = e.name, hidden = e.IsHidden }).OrderBy(e => e.name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Null when there is nothing with this id (any more), or it is not installed.</summary>
        public static ConversionTarget Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (id.StartsWith(RowPrefix, StringComparison.Ordinal))
            {
                var row = Rows().FirstOrDefault(r => r.id == id);
                return row == null || !row.CanPick ? null : RowTarget(row, s_table.First(r => RowPrefix + r.key == id));
            }
            if (id.StartsWith(ShaderPrefix, StringComparison.Ordinal)) return ShaderTarget(id);
            int slash = id.IndexOf('/');
            if (slash <= 0) return null;
            var family = ShaderFamilies.Find(id.Substring(0, slash));
            var v = family?.Variant(id.Substring(slash + 1));
            if (v == null || !v.canWrite || !(v.isUnknown || ShaderIndex.Current.Has(v))) return null;
            var entry = Rows().SelectMany(r => r.variants).FirstOrDefault(e => e.id == id) ?? new TargetEntry { id = id, name = v.ListName ?? v.shaderName, note = NoteOf(v, out int major), urpMajor = major };
            return VariantTarget(family, v, entry);
        }

        // ── The rows ──

        const string RowPrefix = "row:", ShaderPrefix = "shader:";

        sealed class RowData
        {
            public string key, name, ending;
            public FamilyGroup group;
            public string[] families;
            public RowData(string key, string name, FamilyGroup group, string ending, params string[] families) { this.key = key; this.name = name; this.group = group; this.ending = ending; this.families = families; }
        }

        // ui.md §5. The family ids are those of model.md §3 and never change.
        static readonly RowData[] s_table =
        {
            new RowData("liltoon", "lilToon", FamilyGroup.Toon, "_lilToon", "liltoon"),
            new RowData("poiyomi", "Poiyomi", FamilyGroup.Toon, "_Poiyomi", "poiyomi"),
            new RowData("nontoon", "NonToon", FamilyGroup.Toon, "_NonToon", "nontoon"),
            new RowData("nilotoon", "NiloToon", FamilyGroup.Toon, "_NiloToon", "nilotoon"),
            new RowData("potatoon", "PotaToon", FamilyGroup.Toon, "_PotaToon", "potatoon"),
            new RowData("mtoon", "MToon", FamilyGroup.Toon, "_MToon", "mtoon"),
            new RowData("vrc", "VRChat Toon", FamilyGroup.Toon, "_VRChat", "vrc.toonstandard", "vrc.toonlit"),
            new RowData("uts2", "UnityChanToonShader", FamilyGroup.Toon, "_UTS2", "uts2"),
            new RowData("uts3", "Unity Toon Shader", FamilyGroup.Toon, "_UTS3", "uts3"),
            new RowData("standard", "Built-in Standard", FamilyGroup.General, "_Standard", "standard"),
            new RowData("urp", "URP Lit", FamilyGroup.General, "_URP", "urp"),
            new RowData("hdrp", "HDRP Lit", FamilyGroup.General, "_HDRP", "hdrp"),
            new RowData("unlit", "Unlit", FamilyGroup.General, "_Unlit", "unlit"),
            new RowData("graphlit", "Graphlit", FamilyGroup.General, "_Graphlit", "graphlit.lit", "graphlit.toon"),
            new RowData("filamented", "Filamented", FamilyGroup.General, "_Filamented", "filamented"),
            new RowData("mochie", "Mochie", FamilyGroup.General, "_Mochie", "mochie.standard", "mochie.uber")
        };

        static List<TargetRow> s_rows;
        static (int, PipelineMask) s_rowsState;
        static List<TargetShader> s_shaders;
        static int s_shadersVersion = -1;

        static IEnumerable<ShaderFamily> Families(RowData row) => row.families.Select(ShaderFamilies.Find).Where(f => f != null);

        /// <summary>What can be written to, in the order of the tables, then what was found by itself, by name.</summary>
        static List<(ShaderFamily family, VariantInfo variant)> Writable(ShaderFamily family)
        {
            var table = family.Variants();
            return ShaderFamilies.Installed(family).Where(v => v.canWrite && !v.isFakeShadow)
                .OrderBy(v => v.isUnknown ? 1 : 0).ThenBy(v => { int i = IndexOf(table, v); return i < 0 ? int.MaxValue : i; }).ThenBy(v => v.ListName ?? v.shaderName, StringComparer.OrdinalIgnoreCase)
                .Select(v => (family, v)).ToList();
        }

        static int IndexOf(IReadOnlyList<VariantInfo> list, VariantInfo v) { for (int i = 0; i < list.Count; i++) if (list[i] == v) return i; return -1; }

        static TargetRow MakeRow(RowData data)
        {
            var row = new TargetRow { id = RowPrefix + data.key, name = data.name, group = data.group };
            var all = Families(data).SelectMany(Writable).ToList();
            if (all.Count == 0) { row.note = TargetNote.NotInstalled; return row; }
            // The row says what is wrong only when nothing of it fits.
            var notes = all.Select(x => (note: NoteOf(x.variant, out int major), major)).ToList();
            var best = notes.Any(n => n.note == TargetNote.None) ? (TargetNote.None, 0) : notes.Any(n => n.note == TargetNote.NeedsNewerUrp) ? notes.First(n => n.note == TargetNote.NeedsNewerUrp) : notes[0];
            row.note = best.Item1; row.urpMajor = best.Item2;

            var entries = new List<TargetEntry>();
            foreach (var group in all.Where(x => x.variant.ListName != null && !x.variant.isMain && !x.variant.shaderName.StartsWithHidden()).GroupBy(x => (x.family, x.variant.Group)))
            {
                var pick = group.FirstOrDefault(x => NoteOf(x.variant, out _) == TargetNote.None);
                if (pick.variant == null) pick = group.First();
                entries.Add(new TargetEntry { id = pick.family.Id + "/" + pick.variant.id, name = pick.variant.ListName, note = NoteOf(pick.variant, out int major), urpMajor = major });
            }
            // A family of one shader: that one is the row itself.
            if (!all.Any(x => x.variant.isMain) && entries.Count == 1 && all.Count == 1) entries.Clear();
            row.variants = entries;
            return row;
        }

        /// <summary>Loads nothing: by the pipelines the table gives.</summary>
        static TargetNote NoteOf(VariantInfo v, out int urpMajor)
        {
            urpMajor = 0;
            var now = ActivePipeline.Current;
            if (now == PipelineMask.None || (v.pipelines & now) != 0)
            {
                if (now != PipelineMask.Urp || v.minUrpMajor == 0 || ActivePipeline.UrpMajor >= v.minUrpMajor) return TargetNote.None;
                urpMajor = v.minUrpMajor;
                return TargetNote.NeedsNewerUrp;
            }
            return (v.pipelines & PipelineMask.BuiltIn) != 0 ? TargetNote.NeedsBuiltIn : (v.pipelines & PipelineMask.Urp) != 0 ? TargetNote.NeedsUrp : TargetNote.NeedsHdrp;
        }

        static bool StartsWithHidden(this string name) => name != null && name.StartsWith("Hidden/", StringComparison.Ordinal);

        // ── Targets ──

        /// <summary>PBR goes to the one, toon to the other (rows with two families).</summary>
        internal static bool IsToon(MaterialModel m) =>
            ShaderFamilies.Find(m.source.familyId)?.Group == FamilyGroup.Toon || m.lighting.model == LightingModel.Toon || m.shade != null || m.outline != null || m.matcaps.Count > 0 || m.rims.Count > 0 || m.toonSpec != null;

        /// <summary>No variant: the family picks the shader that fits each material (cutout, outline, Lite, the pipeline).</summary>
        static (ShaderFamily, string) First(ShaderFamily family) => (family, null);

        static ConversionTarget RowTarget(TargetRow row, RowData data)
        {
            var families = Families(data).Where(f => Writable(f).Count > 0).ToList();
            var choices = families.Select(First).ToList();
            Func<MaterialModel, (ShaderFamily, string)> pick;
            if (choices.Count == 1) pick = _ => choices[0];
            else if (data.key == "vrc") pick = _ => choices[0];
            else pick = m => choices[IsToon(m) && choices.Count > 1 ? 1 : 0];
            var ids = new HashSet<string>(data.families);
            return new ConversionTarget
            {
                entry = row, Ending = data.ending, IsKnown = families.All(f => f.State == FamilyState.Ready), For = pick,
                IsAlready = (found, guid, fileId) => found?.familyId != null && ids.Contains(found.familyId)
            };
        }

        static ConversionTarget VariantTarget(ShaderFamily family, VariantInfo v, TargetEntry entry) => new ConversionTarget
        {
            entry = entry, Ending = Ending(v.ListName ?? v.shaderName), IsKnown = family.State == FamilyState.Ready, For = _ => (family, v.id),
            IsAlready = (found, guid, fileId) => found?.familyId == family.Id && found.variant != null && family.SameGroup(found.variant, v.id)
        };

        static string ShaderId(ShaderEntry e) => ShaderPrefix + (e.guid != null ? e.guid + ":" + e.fileId : e.name);

        /// <summary>A shader of a family is the same as its variant; any other goes through the generic family.</summary>
        static ConversionTarget ShaderTarget(string id)
        {
            string key = id.Substring(ShaderPrefix.Length);
            var shader = GenericFamily.Load(key);
            if (shader == null) return null;
            UnityEditor.AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out string guid, out long fileId);
            var listed = AllShaders().FirstOrDefault(s => s.id == id);
            var entry = new TargetShader { id = id, name = shader.name, hidden = shader.name.StartsWithHidden() };
            var known = ShaderFamilies.MatchGuid(guid, fileId);
            var family = known.familyId == null ? null : ShaderFamilies.Find(known.familyId);
            var v = family?.Variant(known.variant) ?? ShaderFamilies.All.Select(f => f.Variant(shader.name)).FirstOrDefault(x => x != null && x.shaderName == shader.name);
            if (v != null && family == null) family = ShaderFamilies.All.First(f => f.Variant(shader.name) == v);
            if (v != null && v.canWrite) { var t = VariantTarget(family, v, listed ?? entry); t.Ending = Ending(shader.name); return t; }
            string variant = GenericFamily.IdOf(shader);
            return new ConversionTarget
            {
                entry = listed ?? entry, Ending = Ending(shader.name), IsKnown = false, For = _ => (ShaderFamilies.Generic, variant),
                IsAlready = (found, g, f) => !string.IsNullOrEmpty(guid) && g == guid && f == fileId
            };
        }

        static readonly char[] s_bad = System.IO.Path.GetInvalidFileNameChars();

        /// <summary>_ and the last part of the name, with only what a file name can have.</summary>
        internal static string Ending(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            int slash = name.LastIndexOf('/');
            var text = new string(name.Substring(slash + 1).Where(c => !char.IsWhiteSpace(c) && Array.IndexOf(s_bad, c) < 0 && c != '(' && c != ')').ToArray());
            return text.Length == 0 ? "" : "_" + text;
        }
    }
}
