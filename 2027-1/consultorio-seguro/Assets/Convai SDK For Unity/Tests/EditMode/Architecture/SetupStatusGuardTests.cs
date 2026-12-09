using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Convai.Editor.Inspectors.Framework;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Architecture
{
    public sealed class SetupStatusGuardTests
    {
        [Test]
        public void EveryInspector_DeclaresAPurpose()
        {
            var missing = UnityEditor.TypeCache.GetTypesDerivedFrom<ConvaiInspectorEditor>()
                .Where(type => !type.IsAbstract && type.Assembly.GetName().Name.StartsWith("Convai.", StringComparison.Ordinal)
                    && !type.Assembly.GetName().Name.StartsWith("Convai.Tests", StringComparison.Ordinal))
                .Where(type => type.GetProperty("Purpose", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.GetGetMethod(true)?.DeclaringType == typeof(ConvaiInspectorEditor))
                .Select(type => type.FullName).ToArray();
            Assert.That(missing, Is.Empty, string.Join("\n", missing));
        }

        [Test]
        public void SetupTone_IsDeclaredOncePerFeature()
        {
            string sdk = Path.Combine(Convai.Editor.ConvaiSdkLocation.SdkRoot, "SDK");
            if (!Directory.Exists(sdk)) Assert.Ignore("SDK sources are unavailable.");
            var switchArm = new System.Text.RegularExpressions.Regex(
                @"\(\s*ConvaiModuleFindingSeverity\.\w+\s*,\s*ConvaiSetupTone\.Optional\s*\)\s*=>");
            var violations = new List<string>();
            foreach (string path in Directory.EnumerateFiles(sdk, "*.cs", SearchOption.AllDirectories))
            {
                string[] lines = PackageFiles.ReadAllText(path).Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].TrimStart();
                    if (line.StartsWith("//", StringComparison.Ordinal) || !line.Contains("ConvaiSetupTone.Optional"))
                        continue;
                    if (!line.Contains("const ConvaiSetupTone Tone = ConvaiSetupTone.Optional;") && !switchArm.IsMatch(line))
                        violations.Add($"{path}:{i + 1} {line}");
                }
            }
            Assert.That(violations, Is.Empty, string.Join("\n", violations));
        }

        [Test]
        public void FeatureFindings_AreGatheredInOneFilePerFeature()
        {
            string sdk = Path.Combine(Convai.Editor.ConvaiSdkLocation.SdkRoot, "SDK");
            if (!Directory.Exists(sdk)) Assert.Ignore("SDK sources are unavailable.");

            string[] calls =
            {
                "GazeSetupTroubleshooter.GatherFrom(", "GazeSetupTroubleshooter.Evaluate(",
                "EmotionTroubleshooter.Evaluate(", "BodyAnimationTroubleshooter.GatherFrom(",
                "BodyAnimationTroubleshooter.Evaluate("
            };
            var files = calls.ToDictionary(call => call, call => new List<string>());
            foreach (string path in Directory.EnumerateFiles(sdk, "*.cs", SearchOption.AllDirectories))
            {
                var lines = PackageFiles.ReadAllText(path).Split('\n')
                    .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)).ToArray();
                foreach (string call in calls)
                    if (lines.Any(line => line.Contains(call))) files[call].Add(path);
            }

            foreach (string call in calls)
                Assert.That(files[call].Count, Is.LessThanOrEqualTo(1), call + "\n" + string.Join("\n", files[call]));
        }
    }
}
