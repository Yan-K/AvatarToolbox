using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.MaterialConverter
{
    /// <summary>Everything a material has stored, whether or not its shader asks for it. Of its properties a variant only stores what it changed, so they are laid over those of its parents, from the top down.
    /// Tags, keywords and disabled passes it stores in full; what its parent gets later does not reach them. The queue and the GI and instancing settings it stores all the same, and which of them are its own the serialized data does not say.
    /// Nothing is asked of the material itself: a getter on it can make Unity validate it, and then it has unsaved changes.</summary>
    internal sealed class SavedMaterial
    {
        public readonly Dictionary<string, float> numbers = new Dictionary<string, float>();      // Float and Integer
        public readonly HashSet<string> integers = new HashSet<string>();                         // which of them are Integer
        public readonly Dictionary<string, Vector4> vectors = new Dictionary<string, Vector4>();  // colours and vectors: the file does not tell them apart
        public readonly Dictionary<string, (Texture texture, Vector2 tiling, Vector2 offset)> textures = new Dictionary<string, (Texture, Vector2, Vector2)>();
        public readonly Dictionary<string, string> tags = new Dictionary<string, string>();
        public readonly List<string> keywords = new List<string>();                               // valid and invalid: without the shader all are invalid
        public readonly List<string> disabledPasses = new List<string>();
        public int queue = -1;                                                                    // −1 = the shader's
        public bool instancing, doubleSidedGI;
        public MaterialGlobalIlluminationFlags gi = MaterialGlobalIlluminationFlags.EmissiveIsBlack;

        public SavedMaterial(Material material)
        {
            var chain = new List<Material>();
            for (var m = material; m != null && !chain.Contains(m); m = m.parent) chain.Insert(0, m);
            for (int i = 0; i < chain.Count; i++)
                using (var saved = new SerializedObject(chain[i])) Lay(saved, i == 0 ? null : chain[i]);
        }

        public bool Has(string property) => numbers.ContainsKey(property) || vectors.ContainsKey(property) || textures.ContainsKey(property);

        /// <param name="variant">Null for the material itself or its topmost parent: all of its fields count.</param>
        void Lay(SerializedObject saved, Material variant)
        {
            foreach (var (name, value) in Pairs(saved, "m_SavedProperties.m_Floats")) numbers[name] = value.floatValue;
            foreach (var (name, value) in Pairs(saved, "m_SavedProperties.m_Ints")) { numbers[name] = value.intValue; integers.Add(name); }
            foreach (var (name, value) in Pairs(saved, "m_SavedProperties.m_Colors")) vectors[name] = value.colorValue;
            foreach (var (name, value) in Pairs(saved, "m_SavedProperties.m_TexEnvs"))
                textures[name] = (value.FindPropertyRelative("m_Texture").objectReferenceValue as Texture, value.FindPropertyRelative("m_Scale").vector2Value, value.FindPropertyRelative("m_Offset").vector2Value);
            tags.Clear();
            foreach (var (name, value) in Pairs(saved, "stringTagMap")) tags[name] = value.stringValue;
            int own = saved.FindProperty("m_CustomRenderQueue").intValue;
            if (variant == null)
            {
                queue = own;
                if (saved.FindProperty("m_EnableInstancingVariants") is SerializedProperty on) instancing = IsOn(on);
                if (saved.FindProperty("m_DoubleSidedGI") is SerializedProperty sides) doubleSidedGI = IsOn(sides);
                if (saved.FindProperty("m_LightmapFlags") is SerializedProperty flags) gi = (MaterialGlobalIlluminationFlags)flags.intValue;
            }
            else
            {
                // A copy in memory has Unity's answer, and asking it changes nothing of the user's (as LiveMaterialAccess.Values).
                var copy = new Material(variant) { hideFlags = HideFlags.HideAndDontSave };
                try
                {
                    // −1 in a variant is either "as my parent" or "the shader's, whatever my parent says"; only the queue it really has tells which.
                    if (own >= 0 || copy.renderQueue != queue) queue = own;
                    instancing = copy.enableInstancing; doubleSidedGI = copy.doubleSidedGI; gi = copy.globalIlluminationFlags;
                }
                finally { Object.DestroyImmediate(copy); }
            }
            Replace(keywords, saved, "m_ValidKeywords", "m_InvalidKeywords");
            Replace(disabledPasses, saved, "disabledShaderPasses");
        }

        static bool IsOn(SerializedProperty field) => field.propertyType == SerializedPropertyType.Boolean ? field.boolValue : field.intValue != 0;

        static IEnumerable<(string name, SerializedProperty value)> Pairs(SerializedObject saved, string path)
        {
            var list = saved.FindProperty(path);
            for (int i = 0; list != null && i < list.arraySize; i++)
            {
                var pair = list.GetArrayElementAtIndex(i);
                yield return (pair.FindPropertyRelative("first").stringValue, pair.FindPropertyRelative("second"));
            }
        }

        static void Replace(List<string> into, SerializedObject saved, params string[] paths)
        {
            into.Clear();
            foreach (string path in paths)
            {
                var list = saved.FindProperty(path);
                for (int i = 0; list != null && i < list.arraySize; i++) into.Add(list.GetArrayElementAtIndex(i).stringValue);
            }
        }
    }
}
