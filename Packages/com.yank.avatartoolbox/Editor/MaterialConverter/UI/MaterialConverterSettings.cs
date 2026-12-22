using System;
using System.Collections.Generic;
using UnityEditor;

namespace YanK.MaterialConverter
{
    /// <summary>The whole tool is finished; only <see cref="ImportWatcher"/> still asks.</summary>
    [Flags]
    internal enum ToolParts { None = 0, Imports = 16 }

    internal static class Finished
    {
        public static bool Has(ToolParts part) => (ToolParts.Imports & part) == part;
    }

    /// <summary>Where the settings are kept: EditorPrefs, for all projects, and <see cref="OfProject"/> for this project only. Tests put another store in its place, as both belong to the user.</summary>
    internal class SettingsStore
    {
        /// <summary>Kept in EditorUserSettings: they name things of this project.</summary>
        public static readonly HashSet<string> OfProject = new HashSet<string> { "YMC_Target", "YMC_OutputFolder", "YMC_OutputMode", "YMC_NameEnding", "YMC_TextureFolder" };

        static string Project(string key) { string value = EditorUserSettings.GetConfigValue(key); return string.IsNullOrEmpty(value) ? null : value; }

        public virtual bool Get(string key, bool fallback) => EditorPrefs.GetBool(key, fallback);
        public virtual int Get(string key, int fallback) => !OfProject.Contains(key) ? EditorPrefs.GetInt(key, fallback) : int.TryParse(Project(key), out int value) ? value : fallback;
        public virtual string Get(string key, string fallback) => !OfProject.Contains(key) ? EditorPrefs.GetString(key, fallback) : Project(key) ?? fallback;
        public virtual void Set(string key, bool value) => EditorPrefs.SetBool(key, value);
        public virtual void Set(string key, int value) { if (OfProject.Contains(key)) EditorUserSettings.SetConfigValue(key, value.ToString()); else EditorPrefs.SetInt(key, value); }
        public virtual void Set(string key, string value) { if (OfProject.Contains(key)) EditorUserSettings.SetConfigValue(key, value ?? string.Empty); else EditorPrefs.SetString(key, value); }
    }

    internal sealed class Setting<T>
    {
        readonly Func<T> _get;
        readonly Action<T> _set;
        public Setting(Func<T> get, Action<T> set) { _get = get; _set = set; }
        public T Value { get => _get(); set => _set(value); }
    }

    /// <summary>What to do with materials that can't be replaced as they are.</summary>
    internal enum CannotReplaceChoice { MakeCopies, Skip }
    internal enum ReadOnlyChoice { Unlock, Skip }

    /// <summary>All settings of the tool. Read from the store every time, so everybody who makes one sees the same.</summary>
    internal sealed class ConverterSettings
    {
        /// <summary>Keys of <see cref="WriteOptions.toggles"/>; the one of lilToon is <see cref="LilVariants.OwnDefaults"/>.</summary>
        public const string PoiMarkAnimatedToggle = "poiyomi.markAnimated", MToonShadowsToggle = "mtoon.toonShadows", MobileShadowsToggle = "vrc.toonlit.bakeShade",
            NiloComponentToggle = "nilotoon.addComponent", PotaComponentToggle = "potatoon.addComponent", PotaRemindersToggle = "potatoon.reminders";

        public static SettingsStore Store = new SettingsStore();

        // ── Convert page ──
        public readonly Setting<string> Target = Text("YMC_Target");                 // TargetEntry.id; empty = none was picked yet
        public readonly Setting<bool> Replace = Bool("YMC_Replace", false);
        public readonly Setting<bool> MapOnly = Bool("YMC_MapOnly", false);          // Mode: Accurate or Map Only
        public readonly Setting<bool> CustomFolder = new Setting<bool>(() => Store.Get("YMC_OutputMode", 0) == 1, on => Store.Set("YMC_OutputMode", on ? 1 : 0));
        public readonly Setting<string> OutputFolder = Text("YMC_OutputFolder");     // the last one, also while the copies go next to the originals
        public readonly Setting<string> NameEnding = Text("YMC_NameEnding");         // empty = the one of the target
        public readonly Setting<bool> AssignCopies = Bool("YMC_AssignCopies", true);
        public readonly Setting<int> CannotReplace = Int("YMC_CannotReplace", (int)CannotReplaceChoice.MakeCopies), ReadOnlyFiles = Int("YMC_ReadOnly", (int)ReadOnlyChoice.Unlock);
        public readonly Setting<bool> Backup = Bool("YMC_Backup", true);

        // ── New textures ──
        public readonly Setting<bool> CreateTextures = Bool("YMC_CreateTextures", true);
        public readonly Setting<string> TextureFolder = Text("YMC_TextureFolder");   // empty = next to the original
        public readonly Setting<int> MaxSize = Int("YMC_MaxSize", 4096);

        // ── Single families ──
        public readonly Setting<int> FakeShadow = Int("YMC_FakeShadow", (int)FakeShadowChoice.Keep);
        public readonly Setting<bool> PoiMarkAnimated = Bool("YMC_PoiMarkAnimated", true);
        public readonly Setting<int> MToonLook = Int("YMC_MToonLook", 0);              // 1 = toon shadows
        public readonly Setting<bool> MobileShadows = Bool("YMC_MobileShadows", false);
        public readonly Setting<int> MobileMaxSize = Int("YMC_MobileMaxSize", 1024);
        public readonly Setting<bool> NiloComponent = Bool("YMC_NiloComponent", false), PotaComponent = Bool("YMC_PotaComponent", false), PotaReminders = Bool("YMC_PotaReminders", true);

        // ── History, materials ──
        public readonly Setting<int> KeepHistory = Int("YMC_KeepHistory", 0);          // 0 = everything
        public readonly Setting<bool> ListSpecial = Bool("YMC_ListSpecial", false), WarnAnimations = Bool("YMC_WarnAnimations", true), NotifyImports = Bool("YMC_NotifyImports", false);

        // ── Advanced ──
        public readonly Setting<bool> AdvancedOpen = Bool("YMC_AdvancedOpen", false);
        public readonly Setting<int> RenderMode = Int("YMC_RenderMode", (int)RenderModeChoice.SameAsSource);
        public readonly Setting<bool> CopyCull = Bool("YMC_CopyCull", true), CopyQueue = Bool("YMC_CopyQueue", true), CopyStencil = Bool("YMC_CopyStencil", true),
            CopyZWrite = Bool("YMC_CopyZWrite", true), CopyBlend = Bool("YMC_CopyBlend", true);
        public readonly Setting<bool> AvatarSafeLight = Bool("YMC_AvatarSafeLight", false), VariantEffects = Bool("YMC_VariantEffects", false);

        static Setting<bool> Bool(string key, bool fallback) => new Setting<bool>(() => Store.Get(key, fallback), v => Store.Set(key, v));
        static Setting<int> Int(string key, int fallback) => new Setting<int>(() => Store.Get(key, fallback), v => Store.Set(key, v));
        static Setting<string> Text(string key) => new Setting<string>(() => Store.Get(key, string.Empty), v => Store.Set(key, v ?? string.Empty));

        /// <summary>The slots only go from renderers that got a new material, so never without assigning, nor when the materials stay the same ones.</summary>
        FakeShadowChoice ShadowsNow => FakeShadow.Value == (int)FakeShadowChoice.Convert ? FakeShadowChoice.Convert
            : FakeShadow.Value == (int)FakeShadowChoice.RemoveSlot && AssignCopies.Value && !Replace.Value ? FakeShadowChoice.RemoveSlot : FakeShadowChoice.Keep;

        /// <summary>The only place where the settings become what a conversion goes by.</summary>
        public WriteOptions ToOptions()
        {
            int mode = RenderMode.Value;
            return new WriteOptions
            {
                mapOnly = MapOnly.Value,
                renderMode = Enum.IsDefined(typeof(RenderModeChoice), mode) ? (RenderModeChoice)mode : RenderModeChoice.SameAsSource,
                copy = On(CopyCull, CopyState.Cull) | On(CopyQueue, CopyState.RenderQueue) | On(CopyStencil, CopyState.Stencil) | On(CopyZWrite, CopyState.ZWrite) | On(CopyBlend, CopyState.Blend),
                allowBake = CreateTextures.Value,
                bakeKinds = CreateTextures.Value ? BakeKinds.All : BakeKinds.None,
                avatarSafeLight = AvatarSafeLight.Value,
                mobileMaxSize = MobileMaxSize.Value,
                fakeShadow = ShadowsNow,
                toggles = new Dictionary<string, bool>
                {
                    [PoiMarkAnimatedToggle] = PoiMarkAnimated.Value, [MToonShadowsToggle] = MToonLook.Value == 1, [MobileShadowsToggle] = MobileShadows.Value,
                    [NiloComponentToggle] = NiloComponent.Value, [PotaComponentToggle] = PotaComponent.Value, [PotaRemindersToggle] = PotaReminders.Value, [LilVariants.OwnDefaults] = VariantEffects.Value
                }
            };
        }

        static CopyState On(Setting<bool> setting, CopyState flag) => setting.Value ? flag : CopyState.None;
    }
}
