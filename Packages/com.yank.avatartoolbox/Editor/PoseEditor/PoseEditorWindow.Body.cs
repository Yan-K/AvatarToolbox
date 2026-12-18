using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>The body: the figure, the selected bone, and what mirrors and resets.</summary>
    public sealed partial class PoseEditorWindow
    {
        private static readonly Region[] kSided = { Region.All, Region.Arms, Region.Hands, Region.Legs };

        [NonSerialized] private BodyPicker _picker;
        [NonSerialized] private Label _selectedTitle;
        [NonSerialized] private Button _selectedReset;
        [NonSerialized] private VisualElement _selectedRows;
        /// <summary>Brings the selected bone's controls up to date.</summary>
        [NonSerialized] private Action _refreshSelected;

        private void BuildBody(VisualElement root)
        {
            root.Add(Box("pe-picker", _picker = new BodyPicker { Stage = _stage }));
            BuildSelected(root);
        }

        private void BuildSelected(VisualElement root)
        {
            _selectedTitle = new Label();
            _selectedTitle.AddToClassList("pe-title");
            _selectedReset = TextButton(T("ypeReset", "Reset"), () =>
            {
                var link = _stage?.PrimaryLink;
                if (link != null) Actor.Reset(link);
            }, T("ypeResetBoneTip", "Back to how it was loaded."));
            _selectedReset.AddToClassList("pe-button--last");
            _selectedRows = new VisualElement();
            var section = Box("pe-section", Box("pe-row", _selectedTitle, _selectedReset), _selectedRows);
            section.AddToClassList("pe-selected");
            root.Add(section);
        }

        private void OnBoneSelected()
        {
            if (_selectedRows == null) return;
            _selectedRows.Clear();
            _refreshSelected = null;
            var link = _stage?.PrimaryLink;
            bool target = _stage != null && _stage.Primary == PoseStage.EyeTarget;
            _selectedTitle.text = link != null ? link.Label : target ? T("ypeEyeTarget", "Eye Target") : string.Empty;
            _selectedReset.EnableInClassList("pe-hidden", link == null);
            if (target) AddVector(T("ypePosition", "Position"), () => Data.eyeTarget, v => Actor.MoveEyeTarget(v));
            else if (link != null && !link.IsHuman)
                AddVector(T("ypeRotation", "Rotation"), () => Signed(link.Copy.localRotation), v => Actor.Rotate(link, (link.Copy.parent.rotation * Quaternion.Euler(v)).normalized));
            else if (link != null && link.Bone == HumanBodyBones.Hips)
            {
                // The body's frame: upright is 0, whichever way the rig's bone points.
                AddVector(T("ypePosition", "Position"), () => link.Copy.position, v => Actor.Move(HumanBodyBones.Hips, v));
                AddVector(T("ypeRotation", "Rotation"), () => Signed(Data.pose.bodyRotation),
                    v => Actor.Rotate(link, (Quaternion.Euler(v) * Quaternion.Inverse(Data.pose.bodyRotation) * link.Copy.rotation).normalized));
            }
            else if (link != null)
                foreach (int muscle in Humanoid.MusclesOf(link.Bone)) AddMuscle(muscle);
            _picker?.MarkDirtyRepaint();
            _refreshSelected?.Invoke();
        }

        private static Vector3 Signed(Quaternion rotation)
        {
            Vector3 euler = rotation.eulerAngles;
            return new Vector3(Mathf.DeltaAngle(0f, euler.x), Mathf.DeltaAngle(0f, euler.y), Mathf.DeltaAngle(0f, euler.z));
        }

        private void AddMuscle(int muscle)
        {
            var slider = new Slider(Muscle(muscle), -1f, 1f) { showInputField = true };
            slider.AddToClassList("pe-slider");
            slider.RegisterValueChangedCallback(e => Actor?.SetMuscle(muscle, e.newValue));
            _selectedRows.Add(slider);
            _refreshSelected += () =>
            {
                // A joint can stand past its limits; the slider then reaches that far.
                float value = (float)Math.Round(Data.pose.muscles[muscle], 2);
                slider.SetValueWithoutNotify(Mathf.Clamp(value, slider.lowValue, slider.highValue));
                if (value < slider.lowValue) slider.lowValue = value;
                if (value > slider.highValue) slider.highValue = value;
                slider.SetValueWithoutNotify(value);
            };
        }

        private void AddVector(string label, Func<Vector3> get, Action<Vector3> set)
        {
            var field = new Vector3Field(label);
            field.AddToClassList("pe-slider");
            field.RegisterValueChangedCallback(e =>
            {
                if (Actor != null) set(e.newValue);
            });
            _selectedRows.Add(field);
            _refreshSelected += () =>
            {
                // Not under the user's fingers while it is typed in.
                if (field.focusController?.focusedElement is VisualElement focused && field.Contains(focused)) return;
                Vector3 v = get();
                field.SetValueWithoutNotify(new Vector3(Round(v.x), Round(v.y), Round(v.z)));
            };
        }

        private static float Round(float v) => Mathf.Round(v * 1000f) / 1000f;

        // ── Mirror and Reset ──

        private void ShowMirrorMenu(VisualElement button)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent(T("ypeFlipPose", "Flip Pose")), false, () => Actor?.Mirror());
            menu.AddSeparator(string.Empty);
            for (int side = 0; side < 2; side++)
                foreach (var region in kSided)
                {
                    int from = side;
                    var what = region;
                    menu.AddItem(new GUIContent((from == 0 ? T("ypeLeftToRight", "Left to Right") : T("ypeRightToLeft", "Right to Left")) + "/" + Of(what)), false, () => Actor?.CopySide(from, what));
                }
            menu.DropDown(button.worldBound);
        }

        private void ShowResetMenu(VisualElement button)
        {
            var menu = new GenericMenu();
            foreach (Region region in Enum.GetValues(typeof(Region)))
            {
                var what = region;
                if (what == Region.Eyes && (Actor == null || !Actor.Rig.HasEyes)) continue;
                menu.AddItem(new GUIContent(Of(what)), false, () => Actor?.Reset(what));
                if (what == Region.All) menu.AddSeparator(string.Empty);
            }
            menu.DropDown(button.worldBound);
        }
    }
}
