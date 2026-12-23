using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>Where an option stands in the panel. Those from Show on are under Advanced.</summary>
    internal enum PoseSettingGroup { Files, View, Look, Posing, Show, Several, Dragging, Colors }

    /// <summary>
    /// One option of the Scene view, kept in EditorPrefs. <see cref="PoseView.All"/> lists them all, so a menu can be made from
    /// the kinds below without knowing the options. Setting one redraws the Scene view at once (<see cref="PoseView.Changed"/>).
    /// </summary>
    internal abstract class PoseSetting
    {
        protected const string kPrefix = "YanK.PoseEditor.";

        public readonly string Key;
        public readonly PoseSettingGroup Group;
        private readonly Func<string> _label;

        protected PoseSetting(PoseSettingGroup group, string key, Func<string> label)
        {
            Group = group;
            Key = key;
            _label = label;
        }

        /// <summary>In the language chosen now.</summary>
        public string Label => _label();
        /// <summary>Not among the few that are always there.</summary>
        public bool Advanced => Group >= PoseSettingGroup.Show;
        public abstract bool IsDefault { get; }
        public abstract void Reset();
    }

    internal abstract class PoseSetting<T> : PoseSetting
    {
        public readonly T Default;
        private T _value;
        private bool _read;

        protected PoseSetting(PoseSettingGroup group, string key, Func<string> label, T otherwise) : base(group, key, label) => Default = otherwise;

        public T Value
        {
            get
            {
                if (_read) return _value;
                _read = true;
                return _value = EditorPrefs.HasKey(kPrefix + Key) ? Fit(Read(kPrefix + Key)) : Default;
            }
            set
            {
                value = Fit(value);
                if (Value.Equals(value)) return;
                _value = value;
                // Not kept while it is the default one, so a later version's default reaches everyone who never chose.
                if (value.Equals(Default)) EditorPrefs.DeleteKey(kPrefix + Key);
                else Write(kPrefix + Key, value);
                PoseView.Notify();
            }
        }

        // Asked for every point that is drawn: Equals alone would box both.
        public override bool IsDefault => EqualityComparer<T>.Default.Equals(Value, Default);
        public override void Reset() => Value = Default;

        protected virtual T Fit(T value) => value;
        protected abstract T Read(string key);
        protected abstract void Write(string key, T value);
    }

    /// <summary>On or off.</summary>
    internal sealed class PoseToggle : PoseSetting<bool>
    {
        public PoseToggle(PoseSettingGroup group, string key, bool otherwise, Func<string> label) : base(group, key, label, otherwise) { }
        protected override bool Read(string key) => EditorPrefs.GetBool(key, Default);
        protected override void Write(string key, bool value) => EditorPrefs.SetBool(key, value);
    }

    /// <summary>A number between two others. <see cref="Unit"/> goes behind it ("px", "m", "%", "cm", "×"). At 0 a distance has no limit.</summary>
    internal sealed class PoseSlider : PoseSetting<float>
    {
        public readonly float Min, Max;
        public readonly string Unit;

        public PoseSlider(PoseSettingGroup group, string key, float otherwise, float min, float max, string unit, Func<string> label) : base(group, key, label, otherwise)
        {
            Min = min;
            Max = max;
            Unit = unit;
        }

        protected override float Fit(float value) => float.IsNaN(value) ? Default : Mathf.Clamp(value, Min, Max);
        protected override float Read(string key) => EditorPrefs.GetFloat(key, Default);
        protected override void Write(string key, float value) => EditorPrefs.SetFloat(key, value);
    }

    /// <summary>One of several; the value is the place in <see cref="Names"/>.</summary>
    internal sealed class PoseChoice : PoseSetting<int>
    {
        private readonly Func<string[]> _names;
        private readonly int _count;

        public PoseChoice(PoseSettingGroup group, string key, int otherwise, int count, Func<string> label, Func<string[]> names) : base(group, key, label, otherwise)
        {
            _count = count;
            _names = names;
        }

        public string[] Names => _names();
        protected override int Fit(int value) => value < 0 || value >= _count ? Default : value;
        protected override int Read(string key) => EditorPrefs.GetInt(key, Default);
        protected override void Write(string key, int value) => EditorPrefs.SetInt(key, value);
    }

    internal sealed class PoseSwatch : PoseSetting<Color>
    {
        private readonly Func<string> _line;

        /// <param name="line">The name of the line it shares with the colours before and after it that have the same one.</param>
        public PoseSwatch(PoseSettingGroup group, string key, uint otherwise, Func<string> label, Func<string> line = null) : base(group, key, label, FromHex(otherwise)) => _line = line;

        /// <summary>null: a line of its own.</summary>
        public string Line => _line?.Invoke();

        protected override Color Fit(Color value) => (Color)(Color32)new Color(Mathf.Clamp01(value.r), Mathf.Clamp01(value.g), Mathf.Clamp01(value.b), 1f);
        protected override Color Read(string key) => uint.TryParse(EditorPrefs.GetString(key), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hex) ? FromHex(hex) : Default;

        protected override void Write(string key, Color value)
        {
            Color32 c = value;
            EditorPrefs.SetString(key, ((uint)(c.r << 16 | c.g << 8 | c.b)).ToString("X6", CultureInfo.InvariantCulture));
        }

        private static Color FromHex(uint hex) => new Color32((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex, 255);
    }
}
