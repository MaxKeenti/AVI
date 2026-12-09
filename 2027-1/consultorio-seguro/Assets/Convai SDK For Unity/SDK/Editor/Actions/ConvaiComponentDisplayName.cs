using System;
using UnityEditor;

namespace Convai.Editor.Actions
{
    /// <summary>
    ///     The one product-facing display name for a component type in the Actions editor tooling.
    /// </summary>
    internal static class ConvaiComponentDisplayName
    {
        /// <summary>
        ///     Product-facing display name for a component type: its nicified type name with the
        ///     redundant "Convai" brand prefix removed, so <c>ConvaiControllableLight</c> reads as
        ///     "Controllable Light". Inside a Convai window the prefix carries no information and
        ///     reads as a C# class name to a user. The runtime failure messages use exactly this
        ///     wording, so editor and runtime must stay in agreement — change both or neither.
        /// </summary>
        internal static string For(Type componentType)
        {
            if (componentType == null)
                return string.Empty;

            string name = componentType.Name;

            // Only strip when something meaningful remains: a type named exactly "Convai", or one
            // whose remainder does not start a new word, keeps its full name.
            const string brandPrefix = "Convai";
            if (name.Length > brandPrefix.Length &&
                name.StartsWith(brandPrefix, StringComparison.Ordinal) &&
                char.IsUpper(name[brandPrefix.Length]))
            {
                name = name.Substring(brandPrefix.Length);
            }

            return ObjectNames.NicifyVariableName(name);
        }
    }
}
