using System;
using System.Linq;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Convai.Editor
{
    /// <summary>
    ///     The supported <c>com.unity.pipeline</c> range. The <c>versionDefines</c> in
    ///     <c>Convai.Editor.AI.Pipeline.asmdef</c> and its test asmdef repeat it, because asmdefs cannot
    ///     read constants; a test holds them equal to these values.
    /// </summary>
    internal static class ConvaiPipelineSupport
    {
        internal const string PackageName = "com.unity.pipeline";
        internal const string Minimum = "0.10.0-exp.1";
        internal const string MaximumExclusive = "0.11.0-0";
        internal const string PackageId = PackageName + "@" + Minimum;
        internal const string RangeLabel = "0.10.x, from " + Minimum;

        internal static string InstalledVersion() =>
            PackageInfo.GetAllRegisteredPackages().FirstOrDefault(package => package.name == PackageName)?.version;

        /// <summary>Applies <c>[Minimum, MaximumExclusive)</c> with semantic-version prerelease ordering, as Unity's asmdef gate does.</summary>
        internal static bool IsSupported(string version) =>
            Compare(version, Minimum) is >= 0 && Compare(version, MaximumExclusive) is < 0;

        /// <summary>Orders two semantic versions; null when either does not parse.</summary>
        private static int? Compare(string left, string right)
        {
            if (!TryParse(left, out Version leftNumber, out string leftPrerelease) ||
                !TryParse(right, out Version rightNumber, out string rightPrerelease))
                return null;

            int order = leftNumber.CompareTo(rightNumber);
            if (order != 0) return order;
            // A release follows every prerelease of the same version.
            if (leftPrerelease.Length == 0 || rightPrerelease.Length == 0)
                return (leftPrerelease.Length == 0 ? 1 : 0) - (rightPrerelease.Length == 0 ? 1 : 0);
            return ComparePrerelease(leftPrerelease, rightPrerelease);
        }

        private static bool TryParse(string value, out Version number, out string prerelease)
        {
            number = null;
            prerelease = string.Empty;
            if (string.IsNullOrWhiteSpace(value)) return false;
            int separator = value.IndexOf('-');
            if (separator >= 0) prerelease = value.Substring(separator + 1);
            return Version.TryParse(separator >= 0 ? value.Substring(0, separator) : value, out number);
        }

        private static int ComparePrerelease(string left, string right)
        {
            string[] leftParts = left.Split('.');
            string[] rightParts = right.Split('.');
            for (int index = 0; index < Math.Min(leftParts.Length, rightParts.Length); index++)
            {
                bool leftIsNumber = int.TryParse(leftParts[index], out int leftNumber);
                bool rightIsNumber = int.TryParse(rightParts[index], out int rightNumber);
                int order = leftIsNumber && rightIsNumber ? leftNumber.CompareTo(rightNumber)
                    : leftIsNumber ? -1
                    : rightIsNumber ? 1
                    : string.CompareOrdinal(leftParts[index], rightParts[index]);
                if (order != 0) return order;
            }

            return leftParts.Length.CompareTo(rightParts.Length);
        }
    }
}
