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
        static readonly int[] s_sizes = { 512, 1024, 2048, 4096, 8192 }, s_mobileSizes = { 256, 512, 1024, 2048 }, s_keeps = { 0, 10, 20, 50 };

        /// <summary>Everything on the page that shows a setting, to show it again when it was changed elsewhere.</summary>
        readonly List<Action> _showSettings = new List<Action>();
        /// <summary>The blocks of single families, by the row of the target list that says whether the family is installed.</summary>
        readonly Dictionary<string, VisualElement> _familyBlocks = new Dictionary<string, VisualElement>();
        [NonSerialized] DropdownField _textureFolder;
        [NonSerialized] VisualElement _textureRows;
        [NonSerialized] Label _textureProblem;
        [NonSerialized] List<Toggle> _ofMode;                      // what a render mode decides once one is picked

        VisualElement BuildSettings()
        {
            _showSettings.Clear();
            _familyBlocks.Clear();
            var left = YanKUI.Box("ymc-settings__column", NewTextures(),
                Family("row:liltoon", T("ymcFakeShadow"), Row(T("ymcWhenConverting"), Choice(_settings.FakeShadow, new[] { 0, 1, 2 }, new[] { "ymcShadowKeep", "ymcShadowRemove", "ymcShadowConvert" }.Select(T)), true)),
                Family("row:poiyomi", "Poiyomi", Switch("ymcPoiMarkAnimated", _settings.PoiMarkAnimated)),
                Family("row:mtoon", "MToon", Row(T("ymcFromRealistic"), Choice(_settings.MToonLook, new[] { 0, 1 }, new[] { T("ymcKeepLook"), T("ymcToonShadows") }), true)),
                Family("row:vrc", "VRChat Toon", Switch("ymcMobileShadows", _settings.MobileShadows), Row(T("ymcMaxSize"), Choice(_settings.MobileMaxSize, s_mobileSizes, s_mobileSizes.Select(s => s.ToString())))),
                Family("row:nilotoon", "NiloToon", Switch("ymcAddComponent", _settings.NiloComponent)),
                Family("row:potatoon", "PotaToon", Switch("ymcAddComponent", _settings.PotaComponent), Switch("ymcPotaReminders", _settings.PotaReminders)),
                Block(T("ymcHistory"), Row(T("ymcKeepHistory"), Choice(_settings.KeepHistory, s_keeps, s_keeps.Select(n => n == 0 ? T("ymcKeepAll") : T("ymcKeepLast", n))))));
            var listSpecial = Switch("ymcListSpecial", _settings.ListSpecial, Refilter);
            var right = YanKUI.Box("ymc-settings__column", Block(T("ymcMaterials"), listSpecial, Switch("ymcWarnAnimations", _settings.WarnAnimations), Switch("ymcNotifyImports", _settings.NotifyImports)), Remembered(), Advanced());
            right.AddToClassList("ymc-settings__right");
            var page = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            page.AddToClassList("yk-page");
            page.AddToClassList("ymc-settings-page");
            page.Add(YanKUI.Box("ymc-settings", left, right));
            return page;
        }

        static VisualElement Block(string title, params VisualElement[] children)
        {
            var block = YanKUI.Block(YanKUI.Title(title));
            block.AddToClassList("ymc-block");
            foreach (var child in children) block.Add(child);
            return block;
        }

        VisualElement Family(string row, string title, params VisualElement[] children) => _familyBlocks[row] = Block(title, children);

        VisualElement NewTextures()
        {
            _textureFolder = new DropdownField();
            _textureFolder.RegisterValueChangedCallback(_ => PickTextureFolder(_textureFolder.index));
            _textureProblem = YanKUI.Text(T("ymcBadFolder"), "ymc-problem");
            _textureRows = YanKUI.Box("ymc-rows", Row(T("ymcSaveTo"), _textureFolder), _textureProblem, Row(T("ymcMaxSize"), Choice(_settings.MaxSize, s_sizes, s_sizes.Select(s => s.ToString()))));
            return Block(T("ymcNewTextures"), Switch("ymcCreateTextures", _settings.CreateTextures), _textureRows);
        }

        VisualElement Advanced()
        {
            var advanced = new YanKFold(T("ymcAdvanced"), null, _settings.AdvancedOpen.Value);
            advanced.AddToClassList("ymc-block");
            advanced.Opened += open => _settings.AdvancedOpen.Value = open;
            var modes = new[] { "ymcModeSame", "ymcModeOpaque", "ymcModeCutout", "ymcModeTransparent" };
            advanced.Add(Row(T("ymcRenderMode"), Choice(_settings.RenderMode, new[] { 0, 1, 2, 3 }, modes.Select(T)), true));
            advanced.Add(YanKUI.Text(T("ymcCopyFrom"), "ymc-sub"));
            _ofMode = new List<Toggle> { Switch("ymcCopyQueue", _settings.CopyQueue), Switch("ymcCopyZWrite", _settings.CopyZWrite), Switch("ymcCopyBlend", _settings.CopyBlend) };
            advanced.Add(YanKUI.Box("ymc-pairs", Switch("ymcCopyCull", _settings.CopyCull), _ofMode[0], Switch("ymcCopyStencil", _settings.CopyStencil), _ofMode[1], _ofMode[2]));
            var safe = Switch("ymcAvatarSafe", _settings.AvatarSafeLight);
            safe.AddToClassList("ymc-gap");
            advanced.Add(safe);
            advanced.Add(Switch("ymcVariantEffects", _settings.VariantEffects));
            return advanced;
        }

        Toggle Switch(string key, Setting<bool> setting, Action then = null)
        {
            var toggle = YanKUI.Check(T(key), setting.Value, on => { setting.Value = on; then?.Invoke(); RefreshSettings(); });
            _showSettings.Add(() => toggle.SetValueWithoutNotify(setting.Value));
            return toggle;
        }

        DropdownField Choice(Setting<int> setting, int[] values, IEnumerable<string> names)
        {
            var field = new DropdownField(names.ToList(), Mathf.Max(0, Array.IndexOf(values, setting.Value)));
            field.RegisterValueChangedCallback(_ =>
            {
                if (field.index < 0) return;
                setting.Value = values[field.index];
                RefreshSettings();
            });
            _showSettings.Add(() => field.SetValueWithoutNotify(field.choices[Mathf.Max(0, Array.IndexOf(values, setting.Value))]));
            return field;
        }

        List<string> TextureFolderNames()
        {
            var names = new List<string> { T("ymcNextToOriginal") };
            if (!string.IsNullOrEmpty(_settings.TextureFolder.Value)) names.Add(_settings.TextureFolder.Value);
            names.Add(T("ymcChooseFolder"));
            return names;
        }

        void PickTextureFolder(int index)
        {
            var names = TextureFolderNames();
            if (index == names.Count - 1)
            {
                _textureFolder.schedule.Execute(() =>
                {
                    string picked = PickFolder(T("ymcSaveTo"));
                    if (picked != null) _settings.TextureFolder.Value = picked;
                    RefreshSettings();
                });
                return;
            }
            if (index == 0) _settings.TextureFolder.Value = string.Empty;
            RefreshSettings();
        }

        /// <summary>What the settings are now; a family's block only while its shader is installed. What has no effect as the others are is greyed.</summary>
        void RefreshSettings()
        {
            if (!IsShown || _textureFolder == null) return;
            foreach (var show in _showSettings) show();
            var names = TextureFolderNames();
            _textureFolder.choices = names;
            _textureFolder.SetValueWithoutNotify(names[names.Count > 2 ? 1 : 0]);
            // As under Save to of the copies: no textures are written there (BakeStore.Ensure).
            YanKUI.Show(_textureProblem, names.Count > 2 && !OutputFolder.IsUsable(_settings.TextureFolder.Value));
            _textureRows.SetEnabled(_settings.CreateTextures.Value);
            foreach (var toggle in _ofMode) toggle.SetEnabled(_settings.RenderMode.Value == (int)RenderModeChoice.SameAsSource);
            var rows = TargetList.Rows();
            foreach (var block in _familyBlocks) YanKUI.Show(block.Value, rows.Any(r => r.id == block.Key && r.note != TargetNote.NotInstalled));
            RefreshRemembered();
        }
    }
}
