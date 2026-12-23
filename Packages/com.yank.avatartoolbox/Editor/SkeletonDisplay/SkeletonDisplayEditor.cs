using UnityEditor;
using UnityEngine;
using static YanK.PoseEditor.PoseText;

namespace YanK
{
    [CustomEditor(typeof(SkeletonDisplay)), CanEditMultipleObjects]
    internal sealed class SkeletonDisplayEditor : UnityEditor.Editor
    {
        private SerializedProperty _opacity, _bones, _fingers, _extraBones, _ikHandles, _lineWidth;
        private SerializedProperty[] _colors;

        private void OnEnable()
        {
            _opacity = serializedObject.FindProperty(nameof(SkeletonDisplay.opacity));
            _bones = serializedObject.FindProperty(nameof(SkeletonDisplay.bones));
            _fingers = serializedObject.FindProperty(nameof(SkeletonDisplay.fingers));
            _extraBones = serializedObject.FindProperty(nameof(SkeletonDisplay.extraBones));
            _ikHandles = serializedObject.FindProperty(nameof(SkeletonDisplay.ikHandles));
            _lineWidth = serializedObject.FindProperty(nameof(SkeletonDisplay.lineWidth));
            _colors = new[]
            {
                serializedObject.FindProperty(nameof(SkeletonDisplay.leftColor)),
                serializedObject.FindProperty(nameof(SkeletonDisplay.rightColor)),
                serializedObject.FindProperty(nameof(SkeletonDisplay.middleColor)),
            };
            YanKLocalization.LanguageChanged += Repaint;
        }

        private void OnDisable() => YanKLocalization.LanguageChanged -= Repaint;

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            Field(_opacity, T("ypeOpacity", "Opacity"));
            Field(_bones, T("ypeStyleBones", "Bones"));
            Field(_fingers, T("ypePartsFingers", "Fingers"));
            Field(_extraBones, T("ypeShowExtraBones", "Extra Bones"));
            Field(_ikHandles, T("ypeIkHandles", "IK Handles"));
            Field(_lineWidth, T("ypeLineWidth", "Line Width"));
            ColorRow();
            serializedObject.ApplyModifiedProperties();

            foreach (SkeletonDisplay each in targets)
            {
                if (each.HasSkeleton()) continue;
                EditorGUILayout.HelpBox(T("ypeNoSkeleton", "No Humanoid on this object or below it"), MessageType.Warning);
                break;
            }
        }

        private static void Field(SerializedProperty property, string label) => EditorGUILayout.PropertyField(property, new GUIContent(label));

        private void ColorRow()
        {
            const float gap = 6f, swatch = 44f;
            var label = new GUIContent(T("ypeGroupColors", "Colors"));
            var names = new[] { new GUIContent(T("ypeColorLeft", "Left")), new GUIContent(T("ypeColorRight", "Right")), new GUIContent(T("ypeColorMiddle", "Middle")) };
            float needed = 2f * gap;
            foreach (var name in names) needed += EditorStyles.label.CalcSize(name).x + swatch;

            var row = EditorGUILayout.GetControlRect();
            if (EditorGUIUtility.currentViewWidth - EditorGUIUtility.labelWidth - 24f >= needed) row = EditorGUI.PrefixLabel(row, label);
            else
            {
                // No room beside the name: below it.
                EditorGUI.LabelField(row, label);
                row = EditorGUILayout.GetControlRect();
            }

            float width = (row.width - 2f * gap) / 3f, before = EditorGUIUtility.labelWidth;
            for (int i = 0; i < 3; i++)
            {
                EditorGUIUtility.labelWidth = EditorStyles.label.CalcSize(names[i]).x + 2f;
                EditorGUI.PropertyField(new Rect(row.x + i * (width + gap), row.y, width, row.height), _colors[i], names[i]);
            }
            EditorGUIUtility.labelWidth = before;
        }
    }
}
