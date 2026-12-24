using System;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>Keys for the clip that Unity's Animation window or Timeline is at: the two buttons, and showing that clip and its time.</summary>
    public sealed partial class PoseEditorWindow
    {
        /// <summary>The line of the modes, and the one below it for the two buttons where they don't fit into it.</summary>
        [NonSerialized] private VisualElement _keyLine, _keyDivider;
        [NonSerialized] private VisualElement[] _modeParts;
        [NonSerialized] private Button _autoKey, _key;
        /// <summary>What the window shows of the target.</summary>
        [NonSerialized] private (int id, bool any, AnimationClip clip, int frame, bool canSet, string refusal, bool canAuto) _shownTarget;

        /// <summary>The clip and the frame above the pages are those the Animation window or the Timeline is at.</summary>
        private bool FollowsClip => !_adding && Actor?.Target?.Clip != null;

        /// <summary>The line of the modes with the buttons for keys behind those of the tools.</summary>
        private VisualElement BuildKeys(VisualElement edit, VisualElement tools, VisualElement space, VisualElement camera, VisualElement symmetry)
        {
            _keyDivider = Box("pe-line__divider");
            _autoKey = MakeButton(null, T("ypeAutoKey", "Auto Key"), () => PoseView.AutoKey = !PoseView.AutoKey);
            var dot = Box("pe-dot");
            dot.AddToClassList("pe-record");
            _autoKey.Insert(0, dot);
            _key = MakeButton(null, T("ypeKey", "Key"), () => _stage?.KeyPose());
            _modes = Top(edit, tools, _keyDivider, _autoKey, _key, space, camera, symmetry);
            _keyLine = Top();
            Show(_keyLine, false);
            _modeParts = new[] { edit, tools, _autoKey, _key, camera, symmetry };
            // Their words are other ones in another language or font.
            foreach (var part in _modeParts) part.RegisterCallback<GeometryChangedEvent>(_ => FitModes());
            return Box("pe-modes", _modes, _keyLine);
        }

        /// <summary>In a narrow window the buttons for keys stand below the others, which stay where they are.</summary>
        private void FitModes()
        {
            if (!IsBuilt) return;
            // None of them grows or shrinks, so this is the same in either place. The divider with its margins.
            float needed = 13f;
            foreach (var part in _modeParts)
            {
                if (!(part.layout.width > 1f)) return;
                needed += part.layout.width + 4f;
            }
            bool below = _keyLine.Contains(_key);
            // A little more room to come back: widths are rounded by where things stand.
            bool fits = needed <= _modes.layout.width - (below ? 4f : 0f);
            if (fits != below) return;
            Show(_keyLine, !fits);
            Show(_keyDivider, fits);
            int at = _modes.IndexOf(_keyDivider) + 1;
            foreach (var button in new[] { _key, _autoKey })
                if (fits) _modes.Insert(at, button);
                else _keyLine.Insert(0, button);
        }

        /// <summary>Whether keys can be written, and if not, why.</summary>
        private void RefreshKeys()
        {
            if (!IsBuilt) return;
            SetOn(_autoKey, PoseView.AutoKey);
            var target = _adding ? null : Actor?.Target;
            bool can = target != null && HasScene && _stage.CanKey(Actor);
            string why = can ? null : Actor == null || !HasScene ? T("ypeKeyEditOff", "Turn on Edit to add keys.") : target?.Refusal ?? T("ypeKeyNoClip", "Open this character's clip in the Animation window or Timeline.");
            foreach (var button in new[] { _autoKey, _key })
            {
                button.SetEnabled(can);
                button.tooltip = why;
            }
            if (!can || _stage.CanAutoKey(Actor)) return;
            _autoKey.SetEnabled(false);
            _autoKey.tooltip = T("ypeKeyNoPose", "This clip has no pose yet. Press Key first.");
        }

        /// <summary>Once per editor update while Edit is on: the other window is at another clip or time.</summary>
        private void TickTarget()
        {
            var target = Actor?.Target;
            var now = target == null ? default : (Actor.Id, true, target.Clip, target.Frame, target.CanSetFrame, target.Refusal, _stage.CanAutoKey(Actor));
            if (now.Equals(_shownTarget)) return;
            _shownTarget = now;
            Refresh();
            RefreshKeys();
        }
    }
}
