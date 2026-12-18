using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>The fingers.</summary>
    public sealed partial class PoseEditorWindow
    {
        [NonSerialized] private Slider[,] _curls;
        [NonSerialized] private Slider[] _spreads;

        private void BuildHands(VisualElement root)
        {
            _curls = new Slider[2, 5];
            _spreads = new Slider[2];
            // As you face the avatar: its right hand on the left.
            var section = Box("pe-section", Box("pe-hand-heads", HandMenu(1, T("ypeRightHand", "Right Hand") + " ▾"), HandMenu(0, T("ypeLeftHand", "Left Hand") + " ▾")));
            for (int finger = 0; finger < 5; finger++)
            {
                int f = finger;
                _curls[0, f] = HandSlider(v => Actor.SetCurl(0, f, v));
                _curls[1, f] = HandSlider(v => Actor.SetCurl(1, f, v));
                section.Add(Box("pe-hand-row", _curls[1, f], new Label(Finger(f)), _curls[0, f]));
            }
            _spreads[0] = HandSlider(v => Actor.SetSpread(0, v));
            _spreads[1] = HandSlider(v => Actor.SetSpread(1, v));
            section.Add(Box("pe-hand-row", _spreads[1], new Label(T("ypeSpread", "Spread")), _spreads[0]));
            root.Add(section);
        }

        private Button HandMenu(int side, string text)
        {
            var button = new Button { text = text };
            button.clicked += () =>
            {
                var menu = new GenericMenu();
                for (int i = 0; i < HandShapes.Names.Length; i++)
                {
                    int shape = i;
                    menu.AddItem(new GUIContent(Hand(i)), false, () => Actor?.SetHand(side, shape));
                }
                menu.DropDown(button.worldBound);
            };
            return button;
        }

        private Slider HandSlider(Action<float> set)
        {
            var slider = new Slider(-1f, 1f);
            slider.RegisterValueChangedCallback(e =>
            {
                if (Actor != null) set(e.newValue);
            });
            return slider;
        }

        private void RefreshHands()
        {
            for (int side = 0; side < 2; side++)
            {
                for (int finger = 0; finger < 5; finger++) _curls[side, finger].SetValueWithoutNotify(Actor.Curl(side, finger));
                _spreads[side].SetValueWithoutNotify(Actor.Spread(side));
            }
        }
    }
}
