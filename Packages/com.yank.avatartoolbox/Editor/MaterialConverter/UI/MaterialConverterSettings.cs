using System;
using System.Collections.Generic;
using UnityEditor;

namespace YanK.MaterialConverter
{
    /// <summary>The parts of the tool that come one after another.</summary>
    [Flags]
    internal enum ToolParts { None = 0, Replace = 1, History = 2, Preview = 4, Animations = 8, Imports = 16, Poiyomi = 32 }

    /// <summary>What is finished. The window leaves out everything that belongs to a part not listed here, so whoever finishes one adds it.</summary>
    internal static class Finished
    {
        public static ToolParts Parts = ToolParts.Replace | ToolParts.History | ToolParts.Poiyomi | ToolParts.Preview | ToolParts.Animations | ToolParts.Imports;
        public static bool Has(ToolParts part) => (Parts & part) == part;
    }

    /// <summary>Where the settings are kept: EditorPrefs. Tests put another one in its place, as those belong to the user and to all projects.</summary>
    internal class SettingsStore
    {
        public virtual bool Get(string key, bool fallback) => EditorPrefs.GetBool(key, fallback);
        public virtual int Get(string key, int fallback) => EditorPrefs.GetInt(key, fallback);
        public virtual string Get(string key, string fallback) => EditorPrefs.GetString(key, fallback);
        public virtual void Set(string key, bool value) => EditorPrefs.SetBool(key, value);
        public virtual void Set(string key, int value) => EditorPrefs.SetInt(key, value);
        public virtual void Set(string key, string value) => EditorPrefs.SetString(key, value);
    }

    internal sealed class Setting<T>
    {
        readonly Func<T> _get;
        readonly Action<T> _set;
        public Setting(Func<T> get, Action<T> set) { _get = get; _set = set; }
        public T Value { get => _get(); set => _set(value); }
    }

    /// <summary>All settings of the tool. Read from the store every time, so everybody who makes one sees the same.</summary>
    internal sealed class ConverterSettings
    {
        /// <summary>A key of <see cref="WriteOptions.toggles"/>.</summary>
        public const string PoiMarkAnimatedToggle = "poiyomi.markAnimated";

        public static SettingsStore Store = new SettingsStore();

        // ── Output ──
        public readonly Setting<bool> Replace = Bool("YMC_Replace", false);
        public readonly Setting<bool> CustomFolder = new Setting<bool>(() => Store.Get("YMC_OutputMode", 0) == 1, on => Store.Set("YMC_OutputMode", on ? 1 : 0));
        public readonly Setting<string> OutputFolder = Text("YMC_OutputFolder", string.Empty);
        public readonly Setting<bool> AssignCopies = Bool("YMC_AssignCopies", true);
        public readonly Setting<string> Target = Text("YMC_Target", string.Empty);   // family/variant

        // ── Textures ──
        public readonly Setting<bool> CreateTextures = Bool("YMC_CreateTextures", true);
        public readonly Setting<int> MaxSize = Int("YMC_MaxSize", 4096);
        public readonly Setting<bool> BakeColor = Bool("YMC_BakeColor", true), BakeNormal = Bool("YMC_BakeNormal", true), BakeShadow = Bool("YMC_BakeShadow", true),
            BakeEmission = Bool("YMC_BakeEmission", true), BakeMatCap = Bool("YMC_BakeMatCap", true), BakeMasks = Bool("YMC_BakeMasks", true);

        // ── Reminders, history, window ──
        public readonly Setting<bool> WarnAnimations = Bool("YMC_WarnAnimations", true), NotifyImports = Bool("YMC_NotifyImports", true);
        public readonly Setting<int> KeepHistory = Int("YMC_KeepHistory", 20);       // 0 = all
        public readonly Setting<bool> ShowPreview = Bool("YMC_ShowPreview", true);
        public readonly Setting<bool> AdvancedOpen = Bool("YMC_AdvancedOpen", false);

        // ── Render state ──
        public readonly Setting<int> RenderMode = Int("YMC_RenderMode", (int)RenderModeChoice.SameAsSource);
        public readonly Setting<bool> CopyCull = Bool("YMC_CopyCull", true), CopyQueue = Bool("YMC_CopyQueue", true), CopyStencil = Bool("YMC_CopyStencil", true),
            CopyZWrite = Bool("YMC_CopyZWrite", true), CopyBlend = Bool("YMC_CopyBlend", true);

        // ── Single families ──
        public readonly Setting<bool> PoiMarkAnimated = Bool("YMC_PoiMarkAnimated", true), PoiLock = Bool("YMC_PoiLock", false);
        public readonly Setting<bool> RemoveFakeShadow = Bool("YMC_RemoveFakeShadow", false), AvatarSafeLight = Bool("YMC_AvatarSafeLight", false);

        static Setting<bool> Bool(string key, bool fallback) => new Setting<bool>(() => Store.Get(key, fallback), v => Store.Set(key, v));
        static Setting<int> Int(string key, int fallback) => new Setting<int>(() => Store.Get(key, fallback), v => Store.Set(key, v));
        static Setting<string> Text(string key, string fallback) => new Setting<string>(() => Store.Get(key, fallback), v => Store.Set(key, v));

        /// <summary>The slots only go from renderers that got a new material, so never without assigning, nor when the materials stay the same ones.</summary>
        public bool RemovesFakeShadow => RemoveFakeShadow.Value && AssignCopies.Value && !Replace.Value;

        /// <summary>The only place where the settings become what a conversion goes by.</summary>
        /// <param name="variant">The shader picked in the menu.</param>
        public WriteOptions ToOptions(string variant)
        {
            int mode = RenderMode.Value;
            return new WriteOptions
            {
                variant = variant,
                renderMode = Enum.IsDefined(typeof(RenderModeChoice), mode) ? (RenderModeChoice)mode : RenderModeChoice.SameAsSource,
                copy = On(CopyCull, CopyState.Cull) | On(CopyQueue, CopyState.RenderQueue) | On(CopyStencil, CopyState.Stencil) | On(CopyZWrite, CopyState.ZWrite) | On(CopyBlend, CopyState.Blend),
                allowBake = CreateTextures.Value,
                bakeKinds = On(BakeColor, BakeKinds.MainColor) | On(BakeNormal, BakeKinds.Normal) | On(BakeShadow, BakeKinds.Shadow) | On(BakeEmission, BakeKinds.Emission) | On(BakeMatCap, BakeKinds.MatCap) | On(BakeMasks, BakeKinds.Masks),
                avatarSafeLight = AvatarSafeLight.Value,
                removeFakeShadowSlots = RemovesFakeShadow,
                toggles = new Dictionary<string, bool> { [PoiMarkAnimatedToggle] = PoiMarkAnimated.Value }
            };
        }

        static CopyState On(Setting<bool> setting, CopyState flag) => setting.Value ? flag : CopyState.None;
        static BakeKinds On(Setting<bool> setting, BakeKinds flag) => setting.Value ? flag : BakeKinds.None;
    }
}
