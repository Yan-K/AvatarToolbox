using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>Which joints of the extra bones show in the Scene view. First: one of every chain, the one the tool does most with, and all of those with something selected.</summary>
    internal enum ExtraShow { Off, First, All }

    /// <summary>Mesh: skinned by a mesh. Unused: no mesh has weights on it. Copy: an outfit's own hips, spine, arms …, which stand where the avatar's are.</summary>
    internal enum ExtraKind { Mesh, Unused, Copy }

    /// <summary>A bone as the sorting sees it. Its place in the list is its link's index, so parents come first.</summary>
    internal struct ExtraBone
    {
        public string Name, Path;
        /// <summary>The bone a line to it starts from; −1 without one.</summary>
        public int Parent;
        public bool Human, Extra;
        /// <summary>The same bone on the other side, or −1.</summary>
        public int Partner;
        /// <summary>In the avatar's space, with the avatar in the T-pose and as it stands in the scene.</summary>
        public Vector3 Rest, Scene;
    }

    /// <summary>A skinned mesh as the sorting sees it.</summary>
    internal sealed class ExtraMesh
    {
        /// <summary>The link of the object its group is named after: what the mesh lies in, or the mesh itself right under the avatar.</summary>
        public int Holder;
        /// <summary>The links it has weights on.</summary>
        public int[] Bones;
        /// <summary>Its weights can't be read: the bones are only those it lists, which may be all there are.</summary>
        public bool Guessed;
        /// <summary>Its object and renderer are on, whatever the avatar's own object is.</summary>
        public bool Shown;
    }

    /// <summary>Extra bones one after the other, from where they leave the body, or another chain, to the end or the next fork.</summary>
    internal sealed class ExtraChain
    {
        /// <summary>Of the first bone: what the user's switches are remembered by.</summary>
        public string Path;
        public string Name;
        /// <summary>The links, the first one nearest to the body.</summary>
        public int[] Bones;
        public ExtraKind Kind;
        /// <summary>The meshes it moves, also through the chains that hang on it.</summary>
        public int[] Meshes;
        /// <summary>The same chain on the other side, or null.</summary>
        public ExtraChain Partner;
        /// <summary>All names and the path, to search in.</summary>
        public string Words;

        public ExtraGroup Group;
        /// <summary>Whether it shows now. How many of its joints do is up to <see cref="ExtraShow"/>.</summary>
        public bool Shown;
        /// <summary>One of its joints is selected (<see cref="ExtraGroups.Mark"/>).</summary>
        public bool Open;
        /// <summary>How far it goes along with the one that is being pulled, 0 … 1 (<see cref="PoseActor.FollowOf"/>).</summary>
        public float Follows;
        /// <summary>The pose turns one of its bones (<see cref="ExtraGroups.ReadEdited"/>).</summary>
        public bool Edited;
    }

    /// <summary>The chains of the meshes that lie in one object: an outfit, or a part of it.</summary>
    internal sealed class ExtraGroup
    {
        /// <summary>The path of that object, and whether it is worn: one folder with several outfits makes two groups.</summary>
        public string Key;
        public string Name, Path;
        public ExtraKind Kind;
        /// <summary>Its meshes can be seen.</summary>
        public bool Worn;
        public readonly List<ExtraChain> Chains = new List<ExtraChain>();
        /// <summary>For <see cref="PoseView.ExtraColor"/>; stays the same while the character is open.</summary>
        public int Color;

        public string Label => Kind == ExtraKind.Copy ? PoseText.T("ypeExtraCopies", "Copies of Body Bones") : Kind == ExtraKind.Unused ? PoseText.T("ypeExtraUnused", "Unused Bones") : Name;
    }

    /// <summary>
    /// Sorts the extra bones into chains and the chains into groups. Only what it is given counts: the bones, the meshes and which
    /// of those can be seen. Nothing is left out; what can't be put to a mesh comes into a group of its own.
    /// </summary>
    internal static class ExtraSorter
    {
        // ── Names ──

        private static readonly Regex s_id = new Regex(@"\$[0-9a-fA-F-]{8,}$", RegexOptions.Compiled);
        private static readonly Regex s_tag = new Regex(@"\s*[\(\[][^\(\)\[\]]*[\)\]]$", RegexOptions.Compiled);
        private static readonly Regex s_number = new Regex(@"[._ \-]\d+$", RegexOptions.Compiled);

        /// <summary>A name without the id Modular Avatar puts behind the bones it merges.</summary>
        public static string Clean(string name) => name.IndexOf('$') < 0 ? name : s_id.Replace(name, string.Empty);

        /// <summary>What a name may have been before something was put behind it: "Hips.001 (Coat)$1a2b…" → "Hips.001", "Hips".</summary>
        private static IEnumerable<string> Plain(string name)
        {
            name = Clean(name);
            yield return name;
            for (int i = 0; i < 4; i++)
            {
                string less = s_tag.Replace(name, string.Empty);
                if (less.Length == name.Length) less = s_number.Replace(name, string.Empty);
                if (less.Length == name.Length || less.Length == 0) yield break;
                yield return name = less;
            }
        }

        private static readonly Regex s_word = new Regex(@"[A-Z][a-z]{2,}|[a-z]{3,}|[A-Z]{3,}|[^\x00-\x7F]+", RegexOptions.Compiled);
        private static readonly HashSet<string> s_places = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "left", "right", "front", "back", "side", "top", "upper", "up", "lower", "low", "down", "middle", "mid", "center", "centre", "inner", "outer", "in", "out", "end", "root" };
        /// <summary>What is tied to something is of another kind than that: a ribbon on a tail, or over the chest.</summary>
        private static readonly HashSet<string> s_ornaments = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ribbon", "bow", "bell", "tassel", "charm" };

        /// <summary>
        /// Whether two chains may be of one kind by their names: "Skirt_F_01" and "SkirtSide.L" are, "Skirt_F_01" and "Tail" aren't,
        /// nor "Tail_01" and "TailRibbon".
        /// A name that only says where it is ("Front", "L_02") may be of any.
        /// </summary>
        public static bool IsAlike(ExtraChain a, ExtraChain b)
        {
            List<string> words = WordsOf(a.Name), others = WordsOf(b.Name);
            if (IsTiedOn(a, b)) return false;
            // "skirtfront" and "skirtback" too.
            return words.Count == 0 || others.Count == 0 || words.Exists(w => others.Exists(o => string.Equals(w, o, StringComparison.OrdinalIgnoreCase)
                || w.Length >= 4 && o.Length >= 4 && string.Compare(w, 0, o, 0, 4, StringComparison.OrdinalIgnoreCase) == 0));
        }

        /// <summary>Whether by its name one of them is an ornament and the other one isn't, or another kind of it.</summary>
        public static bool IsTiedOn(ExtraChain a, ExtraChain b) => !Ornaments(WordsOf(a.Name)).SetEquals(Ornaments(WordsOf(b.Name)));

        private static HashSet<string> Ornaments(List<string> words) => new HashSet<string>(words.Where(s_ornaments.Contains), StringComparer.OrdinalIgnoreCase);

        private static List<string> WordsOf(string name)
        {
            var words = new List<string>();
            foreach (Match word in s_word.Matches(name))
                if (!s_places.Contains(word.Value)) words.Add(word.Value);
            return words;
        }

        // ── Copies of the body's own bones ──

        /// <summary>
        /// The bones of an outfit that double the avatar's: the same name (but for what is put behind it) and the same place, in the
        /// T-pose or as they stand in the scene. The name alone isn't enough: "UpperArm.L.001" may well be a ribbon.
        /// </summary>
        private static bool[] Copies(IReadOnlyList<ExtraBone> bones)
        {
            var copies = new bool[bones.Count];
            var human = new List<int>();
            var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            float low = float.MaxValue, high = float.MinValue;
            for (int i = 0; i < bones.Count; i++)
            {
                if (!bones[i].Human) continue;
                human.Add(i);
                byName[Clean(bones[i].Name)] = i;
                low = Mathf.Min(low, bones[i].Rest.y);
                high = Mathf.Max(high, bones[i].Rest.y);
            }
            // 2 % of the body's height.
            float near = Mathf.Max(0f, high - low) * 0.02f;
            bool Meet(int a, int b) => (bones[a].Rest - bones[b].Rest).sqrMagnitude <= near * near || (bones[a].Scene - bones[b].Scene).sqrMagnitude <= near * near;

            // Outfits also rename all their bones alike ("Coat_Hips", "Coat_Spine"): three of them, one in the trunk, say it is so.
            var renamed = new Dictionary<(string, string), List<(int bone, int of)>>();
            for (int i = 0; i < bones.Count; i++)
            {
                if (!bones[i].Extra) continue;
                foreach (string name in Plain(bones[i].Name))
                    if (byName.TryGetValue(name, out int same) && Meet(i, same)) copies[i] = true;
                if (copies[i]) continue;
                string whole = Clean(bones[i].Name);
                foreach (int h in human)
                {
                    string of = Clean(bones[h].Name);
                    int at = whole.Length > of.Length ? whole.IndexOf(of, StringComparison.OrdinalIgnoreCase) : -1;
                    if (at < 0 || !Meet(i, h)) continue;
                    var affix = (whole.Substring(0, at), whole.Substring(at + of.Length));
                    if (!renamed.TryGetValue(affix, out var list)) renamed[affix] = list = new List<(int, int)>();
                    list.Add((i, h));
                }
            }
            foreach (var list in renamed.Values)
                if (list.Select(p => p.of).Distinct().Count() >= 3 && list.Any(p => InTrunk(bones, p.of)))
                    foreach (var (bone, _) in list) copies[bone] = true;
            return copies;
        }

        /// <summary>Two of its ancestors at most are humanoid bones: the hips, the spine, the chest, and the upper legs.</summary>
        private static bool InTrunk(IReadOnlyList<ExtraBone> bones, int bone)
        {
            int above = 0;
            for (int p = bones[bone].Parent; p >= 0; p = bones[p].Parent)
                if (bones[p].Human) above++;
            return above < 3;
        }

        // ── Chains ──

        /// <summary>
        /// The chains, in the order of the hierarchy, the other side of a pair right after its first. They don't change with what is worn.
        /// A chain goes on with the bone that moves the same meshes, and ends where there are none or several of those. What another mesh
        /// hangs on it, a ribbon on a tail, is a chain of its own, and so is a bone beside others that moves nothing.
        /// </summary>
        public static List<ExtraChain> Chains(IReadOnlyList<ExtraBone> bones, IReadOnlyList<ExtraMesh> meshes)
        {
            int count = bones.Count;
            var copies = Copies(bones);
            var users = new List<int>[count];
            for (int m = 0; m < meshes.Count; m++)
                foreach (int bone in meshes[m].Bones)
                {
                    if (!bones[bone].Extra) continue;
                    if (users[bone] == null) users[bone] = new List<int>();
                    if (!users[bone].Contains(m)) users[bone].Add(m);
                }
            // A mesh that is only said to use a bone has no say beside one that does.
            foreach (var each in users)
                if (each != null && each.Exists(m => !meshes[m].Guessed)) each.RemoveAll(m => meshes[m].Guessed);

            // The meshes a bone moves: its own, or without weights those of the bones on it. The root of the hair has none itself.
            var below = new List<int>[count];
            var moves = new List<int>[count];
            for (int i = count - 1; i >= 0; i--)
            {
                if (!bones[i].Extra || copies[i]) continue;
                moves[i] = users[i] ?? below[i]?.Where(b => moves[b] != null).SelectMany(b => moves[b]).Distinct().ToList();
                if (moves[i] != null && moves[i].Count == 0) moves[i] = null;
                int parent = bones[i].Parent;
                if (parent < 0 || !bones[parent].Extra || copies[parent]) continue;
                if (below[parent] == null) below[parent] = new List<int>();
                below[parent].Insert(0, i);
            }

            int Next(int bone)
            {
                if (below[bone] == null) return -1;
                int next = -1;
                foreach (int child in below[bone])
                {
                    bool alike = moves[child] != null && moves[bone] != null ? moves[child].Exists(moves[bone].Contains) : below[bone].Count == 1;
                    if (!alike) continue;
                    if (next >= 0) return -1;
                    next = child;
                }
                return next;
            }

            var chainOf = new ExtraChain[count];
            var chains = new List<ExtraChain>();
            for (int i = 0; i < count; i++)
            {
                if (!bones[i].Extra || chainOf[i] != null) continue;
                var links = new List<int>();
                for (int b = i; b >= 0; b = copies[b] ? -1 : Next(b)) links.Add(b);
                var chain = new ExtraChain { Path = bones[i].Path, Name = Clean(bones[i].Name), Bones = links.ToArray(), Kind = copies[i] ? ExtraKind.Copy : ExtraKind.Mesh };
                chain.Words = string.Join("\n", links.Select(b => bones[b].Name)) + "\n" + bones[i].Path;
                foreach (int b in links) chainOf[b] = chain;
                chains.Add(chain);
            }

            foreach (var chain in chains)
            {
                var own = chain.Bones.Where(b => users[b] != null).SelectMany(b => users[b]).Distinct().OrderBy(m => m).ToArray();
                chain.Meshes = own.Length > 0 || moves[chain.Bones[0]] == null ? own : moves[chain.Bones[0]].OrderBy(m => m).ToArray();
                if (chain.Meshes.Length == 0 && chain.Kind == ExtraKind.Mesh) chain.Kind = ExtraKind.Unused;
            }

            // Pairs: both have to say so.
            foreach (var chain in chains)
            {
                int partner = bones[chain.Bones[0]].Partner;
                var other = partner >= 0 ? chainOf[partner] : null;
                if (other != null && other != chain && other.Bones[0] == partner && bones[partner].Partner == chain.Bones[0]) chain.Partner = other;
            }
            var sorted = new List<ExtraChain>(chains.Count);
            foreach (var chain in chains)
            {
                // The other one was first and took it along.
                if (chain.Partner != null && chain.Partner.Bones[0] < chain.Bones[0]) continue;
                sorted.Add(chain);
                if (chain.Partner != null) sorted.Add(chain.Partner);
            }
            return sorted;
        }

        // ── Groups ──

        /// <summary>
        /// Puts every chain into the group of the mesh it belongs to: the body, when that has weights on it; else, among the meshes that
        /// can be seen, the one with the largest share of extra bones, so a skirt's strands are the skirt's, though the sweater over it has
        /// them too; when none can be seen, the same among those that can't. The groups that are worn come first, in the order of the hierarchy.
        /// The two sides of a pair stay together where one mesh has both. Where all that is known are meshes which list the same bones without telling their weights, the chains go by the part of the body they hang on.
        /// </summary>
        public static List<ExtraGroup> Groups(IReadOnlyList<ExtraChain> chains, IReadOnlyList<ExtraBone> bones, IReadOnlyList<ExtraMesh> meshes)
        {
            var copies = new HashSet<int>(chains.Where(c => c.Kind == ExtraKind.Copy).Select(c => c.Bones[0]));
            var share = new float[meshes.Count];
            var vague = new bool[meshes.Count];
            for (int m = 0; m < meshes.Count; m++)
                for (int other = 0; other < m && meshes[m].Guessed; other++)
                    if (meshes[other].Guessed && new HashSet<int>(meshes[m].Bones).SetEquals(meshes[other].Bones)) vague[m] = vague[other] = true;
            int body = -1, most = 0;
            for (int m = 0; m < meshes.Count; m++)
            {
                int human = 0, extra = 0;
                foreach (int b in meshes[m].Bones)
                    if (bones[b].Human) human++;
                    else if (bones[b].Extra && !copies.Contains(b)) extra++;
                share[m] = meshes[m].Bones.Length > 0 ? extra / (float)meshes[m].Bones.Length : 0f;
                if (!meshes[m].Shown || vague[m] || human == 0) continue;
                bool surer = body >= 0 && meshes[body].Guessed && !meshes[m].Guessed, lessSure = body >= 0 && !meshes[body].Guessed && meshes[m].Guessed;
                if (!surer && (lessSure || human <= most)) continue;
                body = m;
                most = human;
            }

            var byKey = new Dictionary<string, ExtraGroup>(StringComparer.Ordinal);
            var place = new Dictionary<ExtraGroup, int>();
            var owners = new Dictionary<ExtraChain, int>();
            foreach (var chain in chains)
                if (chain.Kind == ExtraKind.Mesh) owners[chain] = Owner(chain.Meshes, body, share, meshes);
            foreach (var chain in chains)
            {
                if (chain.Partner == null || !owners.TryGetValue(chain, out int mine) || !owners.TryGetValue(chain.Partner, out int others) || mine == others || mine == body || others == body) continue;
                var both = chain.Meshes.Intersect(chain.Partner.Meshes).ToArray();
                if (both.Length == 0) continue;
                int one = Owner(both, body, share, meshes);
                if (meshes[one].Shown == meshes[mine].Shown && meshes[one].Shown == meshes[others].Shown) owners[chain] = owners[chain.Partner] = one;
            }
            foreach (var chain in chains)
            {
                // No path begins with a slash.
                string key = "/" + chain.Kind;
                int at = chain.Kind == ExtraKind.Unused ? int.MaxValue - 1 : int.MaxValue, holder = -1;
                bool worn = false;
                if (chain.Kind == ExtraKind.Mesh)
                {
                    at = owners[chain];
                    worn = meshes[at].Shown;
                    holder = vague[at] ? BodyBone(bones, chain.Bones[0]) : meshes[at].Holder;
                    key = (worn ? "+" : "-") + bones[holder].Path;
                }
                if (!byKey.TryGetValue(key, out var group))
                {
                    byKey[key] = group = new ExtraGroup { Key = key, Kind = chain.Kind, Worn = worn, Name = string.Empty, Path = string.Empty };
                    place[group] = at;
                    if (holder >= 0)
                    {
                        group.Name = Clean(bones[holder].Name);
                        group.Path = bones[holder].Path;
                    }
                }
                place[group] = Math.Min(place[group], at);
                group.Chains.Add(chain);
                chain.Group = group;
            }

            var groups = byKey.Values.OrderByDescending(g => g.Worn).ThenBy(g => place[g]).ToList();
            // "Meshes" and "Meshes" become "Coat/Meshes" and "Dress/Meshes".
            foreach (var alike in groups.Where(g => g.Kind == ExtraKind.Mesh).GroupBy(g => g.Name).Where(a => a.Select(g => g.Path).Distinct().Count() > 1).ToList())
                foreach (var group in alike)
                {
                    int cut = group.Path.LastIndexOf('/');
                    if (cut <= 0) continue;
                    string above = group.Path.Substring(0, cut);
                    group.Name = Clean(above.Substring(above.LastIndexOf('/') + 1)) + "/" + group.Name;
                }
            return groups;
        }

        private static int BodyBone(IReadOnlyList<ExtraBone> bones, int bone)
        {
            while (bone > 0 && !bones[bone].Human) bone = bones[bone].Parent;
            return Math.Max(bone, 0);
        }

        private static int Owner(int[] users, int body, float[] share, IReadOnlyList<ExtraMesh> meshes)
        {
            if (body >= 0 && Array.IndexOf(users, body) >= 0) return body;
            int owner = users[0];
            foreach (int m in users)
                if (meshes[m].Shown && !meshes[owner].Shown || meshes[m].Shown == meshes[owner].Shown && share[m] > share[owner]) owner = m;
            return owner;
        }
    }

    /// <summary>
    /// The extra bones of one character: their chains and groups, and which of them show. What the user switched goes before what is
    /// worn, and is remembered for the avatar; looking at one group alone isn't.
    /// </summary>
    internal sealed class ExtraGroups : IDisposable
    {
        private readonly IReadOnlyList<ExtraBone> _bones;
        private readonly IReadOnlyList<ExtraMesh> _meshes;
        private readonly Func<int, bool> _isShown;
        private readonly ExtraMemory _memory;
        private readonly Dictionary<string, int> _colors = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, ExtraChain> _byPath = new Dictionary<string, ExtraChain>(StringComparer.Ordinal);
        private readonly List<ExtraChain> _edited = new List<ExtraChain>(), _wasEdited = new List<ExtraChain>();
        private string _solo;
        private bool _soloWorn, _wornOnly;

        public readonly IReadOnlyList<ExtraChain> Chains;
        /// <summary>The worn ones first. Other objects after clothes were switched on or off: to keep one, keep its key.</summary>
        public IReadOnlyList<ExtraGroup> Groups { get; private set; }

        /// <summary>Other groups, or others of them show.</summary>
        public event Action Changed;
        /// <summary>These chains no longer show. Raised after <see cref="Changed"/>.</summary>
        public event Action<IReadOnlyList<ExtraChain>> Hidden;

        /// <param name="isShown">Whether a mesh can be seen; asked again by <see cref="Refresh"/>.</param>
        public ExtraGroups(IReadOnlyList<ExtraBone> bones, IReadOnlyList<ExtraMesh> meshes, Func<int, bool> isShown, ExtraMemory memory)
        {
            _bones = bones;
            _meshes = meshes;
            _isShown = isShown;
            _memory = memory;
            for (int m = 0; m < meshes.Count; m++) meshes[m].Shown = isShown(m);
            Chains = ExtraSorter.Chains(bones, meshes);
            foreach (var chain in Chains)
                foreach (int b in chain.Bones) _byPath[bones[b].Path] = chain;
            Arrange();
            Update();
            _memory.Changed += Update;
            PoseView.Changed += OnView;
        }

        public void Dispose()
        {
            _memory.Changed -= Update;
            PoseView.Changed -= OnView;
        }

        private void OnView()
        {
            if (_wornOnly != PoseView.ExtrasWorn) Update();
        }

        /// <summary>Looks which meshes can be seen now. Quick when nothing changed: the Scene handles ask in every layout.</summary>
        public void Refresh()
        {
            bool changed = false;
            for (int m = 0; m < _meshes.Count; m++)
            {
                bool shown = _isShown(m);
                changed |= shown != _meshes[m].Shown;
                _meshes[m].Shown = shown;
            }
            if (!changed) return;
            Arrange();
            Update();
        }

        private void Arrange()
        {
            Groups = ExtraSorter.Groups(Chains, _bones, _meshes);
            foreach (var group in Groups)
                if (!_colors.TryGetValue(NameOf(group), out group.Color)) _colors[NameOf(group)] = group.Color = _colors.Count;
        }

        private void Update()
        {
            _wornOnly = PoseView.ExtrasWorn;
            var solo = Solo;
            if (solo == null) _solo = null;
            // Looked at alone a group shows, worn or not; but not the chains the user hid, unless that is all of them.
            bool some = solo != null && solo.Chains.Exists(c => _memory.Of(c.Path) != false);
            List<ExtraChain> hidden = null;
            foreach (var chain in Chains)
            {
                bool? chosen = _memory.Of(chain.Path);
                bool shown = solo == null ? chosen ?? IsDefault(chain) : chain.Group == solo && !(some && chosen == false);
                if (chain.Shown && !shown) (hidden = hidden ?? new List<ExtraChain>()).Add(chain);
                chain.Shown = shown;
            }
            SceneView.RepaintAll();
            Changed?.Invoke();
            if (hidden != null) Hidden?.Invoke(hidden);
        }

        /// <summary>Whether a chain shows that the user never switched.</summary>
        private bool IsDefault(ExtraChain chain) => chain.Kind == ExtraKind.Mesh && (chain.Group.Worn || !_wornOnly);

        // ── What the user does ──

        /// <summary>The one group looked at alone, or null. One folder can have a worn and an unworn group: the other one only when its own is gone, as after its clothes were switched.</summary>
        public ExtraGroup Solo => _solo == null ? null : Groups.FirstOrDefault(g => NameOf(g) == _solo && g.Worn == _soloWorn) ?? Groups.FirstOrDefault(g => NameOf(g) == _solo);

        /// <summary>The group a mesh stands for: the one named after the object it lies in, else the one it moves most chains of. null: it moves no extra bones.</summary>
        public ExtraGroup GroupOf(int mesh)
        {
            string holder = _bones[_meshes[mesh].Holder].Path;
            ExtraGroup found = null;
            int most = 0;
            foreach (var group in Groups)
            {
                int moved = group.Kind == ExtraKind.Mesh ? group.Chains.Count(c => Array.IndexOf(c.Meshes, mesh) >= 0) : 0;
                if (moved > 0 && group.Path == holder) return group;
                if (moved <= most) continue;
                found = group;
                most = moved;
            }
            return found;
        }

        /// <summary>What stays when its clothes are taken off.</summary>
        private static string NameOf(ExtraGroup group) => group.Kind == ExtraKind.Mesh ? group.Path : group.Key;

        /// <summary>Shows only this group, or all as before when it is this one already. null = all as before.</summary>
        public void ShowOnly(ExtraGroup group)
        {
            _solo = group == null || group == Solo ? null : NameOf(group);
            _soloWorn = group != null && group.Worn;
            Update();
        }

        /// <summary>
        /// Shows or hides chains. It is remembered only where it differs from what would show anyway, so after switching there and back
        /// a chain goes with the clothes again. Switching chains outside the group looked at alone, or hiding the last one in it, ends that.
        /// </summary>
        public void SetShown(IReadOnlyList<ExtraChain> chains, bool shown)
        {
            var choices = new Dictionary<string, bool?>(StringComparer.Ordinal);
            if (Solo is ExtraGroup solo)
            {
                // All of it was hidden by hand: hiding some of it now means the others are to be seen.
                if (!shown && solo.Chains.TrueForAll(c => _memory.Of(c.Path) == false))
                    foreach (var chain in solo.Chains) choices[chain.Path] = IsDefault(chain) ? (bool?)null : true;
                if (chains.Any(c => c.Group != solo) || !shown && !solo.Chains.Exists(c => c.Shown && !chains.Contains(c))) _solo = null;
            }
            foreach (var chain in chains) choices[chain.Path] = IsDefault(chain) == shown ? (bool?)null : shown;
            if (!_memory.Set(choices)) Update();
        }

        /// <summary>Forgets all that was switched for this avatar.</summary>
        public void Forget()
        {
            _solo = null;
            if (!_memory.Set(null)) Update();
        }

        /// <summary>Nothing is switched by hand.</summary>
        public bool IsForgotten => _solo == null && _memory.IsEmpty;

        // ── For the Scene handles and the window ──

        /// <summary>Opens the chains with a joint among these links.</summary>
        public void Mark(IReadOnlyList<int> selection, IReadOnlyList<Link> links)
        {
            // Called in every event: no enumerators.
            for (int c = 0; c < Chains.Count; c++) Chains[c].Open = false;
            for (int i = 0; i < selection.Count; i++)
                if (selection[i] >= 0 && selection[i] < links.Count && links[selection[i]].Chain is ExtraChain chain) chain.Open = true;
        }


        /// <summary>The joints of several chains, for selecting them: the first joint of the last chain comes last, and so has the handles.</summary>
        public static List<int> Joints(IEnumerable<ExtraChain> chains)
        {
            var joints = new List<int>();
            foreach (var chain in chains)
                for (int i = chain.Bones.Length - 1; i >= 0; i--) joints.Add(chain.Bones[i]);
            return joints;
        }

        /// <summary>Finds the chains a pose turns. Returns whether those are others than before.</summary>
        public bool ReadEdited(PoseData pose)
        {
            _wasEdited.Clear();
            _wasEdited.AddRange(_edited);
            foreach (var chain in _edited) chain.Edited = false;
            _edited.Clear();
            foreach (var extra in pose.extras)
            {
                if (!_byPath.TryGetValue(extra.path, out var chain) || chain.Edited) continue;
                chain.Edited = true;
                _edited.Add(chain);
            }
            return _edited.Count != _wasEdited.Count || _wasEdited.Exists(c => !c.Edited);
        }
    }

    /// <summary>
    /// What the user switched on and off, by the chains' paths: a small text file per avatar asset, with + or - before every path.
    /// Characters with the same asset share it. Paths an avatar doesn't have stay in the file: another outfit may.
    /// </summary>
    internal sealed class ExtraMemory
    {
        private static readonly Dictionary<string, ExtraMemory> s_open = new Dictionary<string, ExtraMemory>(StringComparer.OrdinalIgnoreCase);

        private readonly string _file;
        private readonly Dictionary<string, bool> _shown = new Dictionary<string, bool>(StringComparer.Ordinal);

        public event Action Changed;

        private ExtraMemory(string file)
        {
            _file = file;
            try
            {
                if (file == null || !File.Exists(file)) return;
                foreach (string line in File.ReadAllLines(file))
                    if (line.Length > 1 && (line[0] == '+' || line[0] == '-')) _shown[line.Substring(1)] = line[0] == '+';
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning("Pose Editor: " + e.Message);
            }
        }

        /// <summary>Another folder than the user's, for tests.</summary>
        internal static string Folder { get; set; }

        public static ExtraMemory Of(Avatar avatar)
        {
            // One that is no asset (put together by a script) has nothing to be found by later.
            string id = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(avatar));
            return At(string.IsNullOrEmpty(id) ? null : Path.Combine(Folder ?? Path.Combine(Path.GetDirectoryName(Application.dataPath), "UserSettings", "Yan-K", "PoseEditor"), id + ".txt"));
        }

        /// <summary>The one kept in a file. null: in none.</summary>
        internal static ExtraMemory At(string file)
        {
            if (file == null) return new ExtraMemory(null);
            if (!s_open.TryGetValue(file, out var memory)) s_open[file] = memory = new ExtraMemory(file);
            return memory;
        }

        /// <summary>What the user chose for a chain; null = nothing.</summary>
        public bool? Of(string path) => _shown.TryGetValue(path, out bool shown) ? shown : (bool?)null;
        public bool IsEmpty => _shown.Count == 0;

        /// <summary>Takes up choices, null = none any more, and keeps them. Without a list it forgets all. Returns whether that changed anything.</summary>
        public bool Set(IReadOnlyDictionary<string, bool?> choices)
        {
            bool changed = choices == null && _shown.Count > 0;
            if (choices == null) _shown.Clear();
            else
                foreach (var choice in choices)
                {
                    if (Of(choice.Key) == choice.Value) continue;
                    changed = true;
                    if (choice.Value is bool shown) _shown[choice.Key] = shown;
                    else _shown.Remove(choice.Key);
                }
            if (!changed) return false;
            Save();
            Changed?.Invoke();
            return true;
        }

        private void Save()
        {
            if (_file == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file));
                File.WriteAllLines(_file, _shown.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => (s.Value ? "+" : "-") + s.Key));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning("Pose Editor: " + e.Message);
            }
        }
    }
}
