using System;
using System.Globalization;
using UnityEditor;

namespace YanK.PhysicsConverter
{
    /// <summary>The texts of the windows, in the toolbox's language.</summary>
    public static class PhysicsConverterText
    {
        public static string L(string key, string english) => YanKLocalization.L(key, english);

        public static string Format(string key, string english, params object[] arguments) => string.Format(CultureInfo.InvariantCulture, L(key, english), arguments);

        public static string Of(Issue issue) => IssueText.Of(issue, YanKLocalization.L);

        /// <summary>Why an animated property stops working.</summary>
        public static string Of(AnimationHit hit) => IssueText.Of(hit, YanKLocalization.L);

        public static string NameOf(IssueLevel level) => IssueText.Title(level, YanKLocalization.L);

        /// <summary>The name of an object or of the object a component is on. One that is gone has only its type left.</summary>
        public static string NameOf(UnityEngine.Object o) => o ? o.name : ReferenceEquals(o, null) ? "?" : NameOf(o.GetType());

        /// <summary>A component's type as words, to tell constraints apart: "VRC Parent Constraint".</summary>
        public static string NameOf(Type component) => ObjectNames.NicifyVariableName(component.Name);
    }
}
