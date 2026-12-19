using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.MaterialConverter.Texts;

namespace YanK.MaterialConverter
{
    /// <summary>The settings page. Everything counts at once; what the settings mean for a conversion is in <see cref="ConverterSettings.ToOptions"/>.</summary>
    internal sealed partial class MaterialConverterTool
    {
        static readonly int[] s_sizes = { 512, 1024, 2048, 4096, 8192 }, s_keeps = { 10, 20, 50, 0 };

        [NonSerialized] YanKChoice _where;
        [NonSerialized] TextField _path;
        [NonSerialized] Label _pathHint;
        [NonSerialized] VisualElement _pathLine, _sizeRow, _bakeKinds;
        [NonSerialized] Toggle _removeShadow;
        [NonSerialized] List<Toggle> _ofMode;                      // what the render mode decides when one is picked
        [NonSerialized] bool _typingPath;

        VisualElement BuildSettings()
        {
            var sides = YanKUI.Box("ymc-settings", YanKUI.Box("ymc-settings__side", General().ToArray()), YanKUI.Box("ymc-settings__side", Special().ToArray()));
            sides.ElementAt(1).AddToClassList("ymc-settings__right");
            var page = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            page.AddToClassList("yk-page");
            page.contentContainer.style.flexGrow = 1f;
            page.Add(sides);
            return page;
        }

        IEnumerable<VisualElement> General()
        {
            _where = new YanKChoice(T("ymcNextToSource"), T("ymcCustomFolder"));
            _where.Picked += index => { _settings.CustomFolder.Value = index == 1; RefreshSettings(); RefreshTicks(); };
            var where = YanKUI.Line(_where);
            where.AddToClassList("ymc-first");
            yield return YanKUI.Block(YanKUI.Title(T("ymcOutputFolder")), where, BuildPath(),
                Switch("ymcAssignCopies", _settings.AssignCopies, true, "ymcAssignCopiesTip"));

            var create = Switch("ymcCreateTextures", _settings.CreateTextures, true);
            create.AddToClassList("yk-strong");
            yield return YanKUI.Block(create, _sizeRow = Choice("ymcMaxSize", _settings.MaxSize, s_sizes, s_sizes.Select(s => s.ToString()), true));

            var remind = YanKUI.Block();
            if (Finished.Has(ToolParts.Animations)) remind.Add(Switch("ymcWarnAnimations", _settings.WarnAnimations, true, "ymcWarnAnimationsTip"));
            if (Finished.Has(ToolParts.Imports)) remind.Add(Switch("ymcNotifyImports", _settings.NotifyImports, false));
            if (remind.childCount > 0) yield return remind;

            if (Finished.Has(ToolParts.History)) yield return YanKUI.Block(Choice("ymcKeepHistory", _settings.KeepHistory, s_keeps, s_keeps.Select(n => n == 0 ? T("ymcKeepAll") : T("ymcKeepLast", n)), false));
        }

        IEnumerable<VisualElement> Special()
        {
            if (Finished.Has(ToolParts.Poiyomi))
            {
                var poiyomi = new YanKFold("Poiyomi", null, _wide || Target?.Family.Id == "poiyomi");
                poiyomi.Add(Switch("ymcPoiMarkAnimated", _settings.PoiMarkAnimated, true, "ymcPoiMarkAnimatedTip"));
                poiyomi.Add(Switch("ymcPoiLock", _settings.PoiLock, false, "ymcPoiLockTip"));
                yield return poiyomi;
            }

            var advanced = new YanKFold(T("ymcAdvanced"), null, _settings.AdvancedOpen.Value);
            advanced.Opened += open => _settings.AdvancedOpen.Value = open;
            var modes = new[] { "ymcModeSame", "ymcModeOpaque", "ymcModeCutout", "ymcModeTransparent" };
            advanced.Add(Choice("ymcRenderMode", _settings.RenderMode, new[] { 0, 1, 2, 3 }, modes.Select(T), true, "ymcRenderModeTip"));
            advanced.Add(YanKUI.Text(T("ymcCopyFrom"), "ymc-sub"));
            _ofMode = new List<Toggle>
            {
                Switch("ymcCopyQueue", _settings.CopyQueue, true, "ymcCopyQueueTip"), Switch("ymcCopyZWrite", _settings.CopyZWrite, true, "ymcCopyZWriteTip"), Switch("ymcCopyBlend", _settings.CopyBlend, true, "ymcCopyBlendTip")
            };
            advanced.Add(YanKUI.Box("ymc-pairs", Switch("ymcCopyCull", _settings.CopyCull, true, "ymcCopyCullTip"), _ofMode[0], Switch("ymcCopyStencil", _settings.CopyStencil, true, "ymcCopyStencilTip"), _ofMode[1], _ofMode[2]));
            advanced.Add(YanKUI.Text(T("ymcBakeKinds"), "ymc-sub"));
            advanced.Add(_bakeKinds = YanKUI.Box("ymc-pairs",
                Switch("ymcBakeColor", _settings.BakeColor, true, "ymcBakeColorTip"), Switch("ymcBakeNormal", _settings.BakeNormal, true, "ymcBakeNormalTip"),
                Switch("ymcBakeShadow", _settings.BakeShadow, true, "ymcBakeShadowTip"), Switch("ymcBakeEmission", _settings.BakeEmission, true, "ymcBakeEmissionTip"),
                Switch("ymcBakeMatCap", _settings.BakeMatCap, true, "ymcBakeMatCapTip"), Switch("ymcBakeMasks", _settings.BakeMasks, true, "ymcBakeMasksTip")));
            _removeShadow = Switch("ymcRemoveFakeShadow", _settings.RemoveFakeShadow, true, "ymcRemoveFakeShadowTip");
            _removeShadow.AddToClassList("ymc-gap");
            advanced.Add(_removeShadow);
            advanced.Add(Switch("ymcAvatarSafe", _settings.AvatarSafeLight, true, "ymcAvatarSafeTip"));
            yield return advanced;
        }

        /// <param name="matters">It changes what comes out, so the list is worked out again.</param>
        Toggle Switch(string key, Setting<bool> setting, bool matters, string tip = null) =>
            YanKUI.Check(T(key), setting.Value, on => { setting.Value = on; Changed(matters); }, tip == null ? null : T(tip));

        VisualElement Choice(string key, Setting<int> setting, int[] values, IEnumerable<string> names, bool matters, string tip = null)
        {
            var field = new DropdownField(names.ToList(), Mathf.Max(0, Array.IndexOf(values, setting.Value))) { tooltip = tip == null ? null : T(tip) };
            field.RegisterValueChangedCallback(_ =>
            {
                if (field.index < 0) return;
                setting.Value = values[field.index];
                Changed(matters);
            });
            return YanKUI.Row(T(key), field);
        }

        void Changed(bool matters)
        {
            if (matters) Forget(false);
            RefreshSettings();
            RefreshRows();
        }

        VisualElement BuildPath()
        {
            _path = new TextField();
            _path.AddToClassList("yk-grow");
            _path.AddToClassList("ymc-path");
            _path.SetValueWithoutNotify(_settings.OutputFolder.Value);
            _path.RegisterValueChangedCallback(e =>
            {
                _settings.OutputFolder.Value = e.newValue;
                RefreshTicks();
            });
            // TextField has no placeholder in 2022.3.
            _pathHint = YanKUI.Text("Assets/…", "ymc-path__hint");
            _pathHint.pickingMode = PickingMode.Ignore;
            _path.Add(_pathHint);
            _typingPath = false;
            _path.RegisterCallback<FocusInEvent>(_ => { _typingPath = true; RefreshPath(); });
            _path.RegisterCallback<FocusOutEvent>(_ => { _typingPath = false; _path.schedule.Execute(RefreshPath); });
            return _pathLine = YanKUI.Line(_path, YanKUI.Flat("folder", PickOutput, T("ymcBrowse")));
        }

        void PickOutput()
        {
            string picked = EditorUtility.OpenFolderPanel(T("ymcOutputFolder"), "Assets", string.Empty);
            if (string.IsNullOrEmpty(picked)) return;
            if (!OutputFolder.IsValid(picked)) { Say(T("ymcBadFolder"), true); return; }
            _settings.OutputFolder.Value = OutputFolder.Normalize(picked);
            RefreshPath();
            RefreshTicks();
        }

        void RefreshPath()
        {
            string folder = _settings.OutputFolder.Value;
            if (!_typingPath && OutputFolder.IsValid(folder)) _settings.OutputFolder.Value = folder = OutputFolder.Normalize(folder);
            if (!_typingPath) _path.SetValueWithoutNotify(folder);
            YanKUI.Show(_pathHint, !_typingPath && string.IsNullOrEmpty(folder));
        }

        /// <summary>What has no effect as the other settings are can't be changed.</summary>
        void RefreshSettings()
        {
            if (!IsShown) return;
            _where.Set(_settings.CustomFolder.Value ? 1 : 0);
            YanKUI.Show(_pathLine, _settings.CustomFolder.Value);
            YanKUI.Show(_sizeRow, _settings.CreateTextures.Value);
            foreach (var toggle in _ofMode) toggle.SetEnabled(_settings.RenderMode.Value == (int)RenderModeChoice.SameAsSource);
            _bakeKinds.SetEnabled(_settings.CreateTextures.Value);
            _removeShadow.SetEnabled(_settings.AssignCopies.Value && !_settings.Replace.Value);
            RefreshPath();
        }
    }
}
