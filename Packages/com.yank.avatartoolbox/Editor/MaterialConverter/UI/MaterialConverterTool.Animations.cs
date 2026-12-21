using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using static YanK.MaterialConverter.Texts;

namespace YanK.MaterialConverter
{
    /// <summary>After a conversion, in the background: animations that no longer fit the converted materials. And materials that were imported broken.</summary>
    internal sealed partial class MaterialConverterTool
    {
        /// <summary>More imported files than this are added as their folder.</summary>
        const int kChips = 8;

        [NonSerialized] AnimationScan _animations;                 // null = nothing to look for, or it is done
        [NonSerialized] List<(Entry entry, ConversionItem item)> _animationsOf;
        [NonSerialized] Dictionary<(string, long), List<Renderer>> _inScenes;

        internal AnimationScan Animations => _animations;

        // ── Animations ──

        /// <summary>Only a renderer that got another material, or whose material became another, can lose an animation.</summary>
        void StartAnimations(List<(Entry entry, ConversionItem item)> saved, bool replace)
        {
            StopAnimations();
            if (!_settings.WarnAnimations.Value || !replace && !_settings.AssignCopies.Value || saved.Count == 0) return;
            _animationsOf = saved;
            _inScenes = replace ? InOpenScenes() : null;
            _animations = new AnimationScan();
            _animations.Begin(saved.SelectMany(s => RenderersOf(s.entry)));
        }

        void StopAnimations()
        {
            _animations = null;
            _animationsOf = null;
            _inScenes = null;
        }

        /// <summary>The items are kept until this is over: as long as the new material is there it is known what the properties are called now.</summary>
        void TickAnimations()
        {
            if (_animations == null) return;
            try
            {
                if (!_animations.IsDone && _animations.Step(kTickTime)) return;
                if (_animations.HasHits)
                    foreach (var (entry, item) in _animationsOf)
                    {
                        if (item.report == null || item.report.rows.Any(r => AnimationScan.IsCode(r.code))) continue;
                        var row = AnimationScan.Broken(item, RenderersOf(entry).SelectMany(r => _animations.Of(r)).Distinct());
                        if (row == null) continue;
                        item.report.rows.Add(row);
                        entry.Report = item.report;
                        entry.Lines = LinesOf(entry);
                        if (entry.State == RowState.Done) entry.State = RowState.DoneLook;
                    }
            }
            catch (Exception e) { Debug.LogException(e); }
            StopAnimations();
            RefreshRows();
        }

        IEnumerable<Renderer> RenderersOf(Entry entry)
        {
            var known = entry.Found.Users.Select(u => u.owner).OfType<Renderer>().Where(r => r != null);
            return _inScenes != null && entry.Found.Guid != null && _inScenes.TryGetValue((entry.Found.Guid, entry.Found.FileId), out var more) ? known.Concat(more.Where(r => r != null)).Distinct() : known;
        }

        /// <summary>A material that is replaced changes wherever it is used, also where nobody was asked to look.</summary>
        static Dictionary<(string, long), List<Renderer>> InOpenScenes()
        {
            var found = new Dictionary<(string, long), List<Renderer>>();
            var ids = new Dictionary<Material, (string, long)>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var renderer in scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<Renderer>(true)))
                    foreach (var material in renderer.sharedMaterials)
                    {
                        if (material == null) continue;
                        if (!ids.TryGetValue(material, out var id)) ids[material] = id = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out string guid, out long file) ? (guid, file) : default;
                        if (id.Item1 == null) continue;
                        if (!found.TryGetValue(id, out var users)) found[id] = users = new List<Renderer>();
                        users.Add(renderer);
                    }
            }
            return found;
        }

        // ── Imports ──

        /// <summary>False = nobody can see this window now.</summary>
        internal bool TellImported(string text, List<string> paths)
        {
            if (!IsShown || _root.panel == null) return false;
            Say(text, true, T("ymcAdd"), () => { if (!IsBusy) AddSources(SourcesOf(paths)); });
            return true;
        }

        static IEnumerable<MaterialSource> SourcesOf(List<string> paths)
        {
            var there = paths.Where(p => File.Exists(FileUtil.GetPhysicalPath(p))).ToList();
            if (there.Count <= kChips) return there.Select(p => MaterialSource.Of(AssetDatabase.LoadAssetAtPath<Material>(p))).Where(s => s != null).ToList();
            string folder = Path.GetDirectoryName(there[0]).Replace('\\', '/');
            while (there.Any(p => !p.StartsWith(folder + "/", StringComparison.Ordinal))) folder = Path.GetDirectoryName(folder).Replace('\\', '/');
            return new[] { MaterialSource.Of(AssetDatabase.LoadAssetAtPath<DefaultAsset>(folder)) }.Where(s => s != null);
        }
    }
}
