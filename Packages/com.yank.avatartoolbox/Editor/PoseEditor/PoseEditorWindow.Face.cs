using System;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>The eyes.</summary>
    public sealed partial class PoseEditorWindow
    {
        [NonSerialized] private VisualElement _eyes;
        [NonSerialized] private GazePad _pad;
        [NonSerialized] private Button _aimButton;

        private void BuildEyes(VisualElement root)
        {
            _pad = new GazePad { tooltip = T("ypeGazeTip", "Where both eyes look. Double-click: straight ahead.") };
            _pad.Dragged += v => Actor?.SetGaze(v);
            _aimButton = TextButton(T("ypeEyeTarget", "Eye Target"), () => Actor?.SetAim(!Data.aimEyes), T("ypeEyeTargetTip", "A point in the Scene view that the eyes keep looking at."));
            _eyes = Box("pe-section", Box("pe-eyes", _pad, _aimButton));
            root.Add(_eyes);
        }

        private void RefreshEyes()
        {
            _pad.Value = Actor.Gaze;
            _aimButton.EnableInClassList("pe-on", Data.aimEyes);
        }
    }
}
