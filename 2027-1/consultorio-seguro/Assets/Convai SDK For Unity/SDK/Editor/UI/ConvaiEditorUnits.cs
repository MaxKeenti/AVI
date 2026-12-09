using System;

namespace Convai.Editor.UI
{
    /// <summary>The short unit suffixes used by editor labels.</summary>
    internal static class ConvaiEditorUnits
    {
        internal static readonly string[] Suffixes = { "(s)", "(ms)", "(m)", "(°)", "(%)", "(px)", "(bps)" };
        internal static readonly (string Word, string Suffix)[] UnitWords =
        {
            ("Seconds", "(s)"), ("Ms", "(ms)"), ("Meters", "(m)"), ("Metres", "(m)"),
            ("Degrees", "(°)"), ("Percent", "(%)"), ("Pixels", "(px)")
        };

        /// <summary>Converts only a trailing unit word after another word; other labels stay unchanged.</summary>
        internal static string WithUnitSuffix(string label)
        {
            if (string.IsNullOrEmpty(label)) return label;
            foreach (var unit in UnitWords)
            {
                int start = label.Length - unit.Word.Length;
                if (start > 1 && label[start - 1] == ' ' && label.EndsWith(unit.Word, StringComparison.Ordinal))
                    return label.Substring(0, start) + unit.Suffix;
            }
            return label;
        }
    }
}
