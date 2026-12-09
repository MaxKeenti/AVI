using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Architecture
{
    public class EditorUiStateGuardTests
    {
        private static readonly string[] OutOfScope =
        {
            "Editor/Settings/Services/ApiKeyValidationService.cs", // API key validation cache.
            "Editor/ConvaiAICodingSetup.cs", // First-run markers and pending setup repairs.
            "Editor/AI/Pipeline/ConvaiPipelineResult.cs", // Last pipeline command timestamp.
            "Editor/Build/ConvaiApiKeyStripBuildProcessor.cs", // Auth-token backup during builds.
            "Editor/SceneTagging/SceneTaggerSession.cs", // Records the review reload warning.
            "Editor/SceneTagging/SceneTaggerWindow.cs", // Upload consent and reload warning dismissal.
        };

        // Match Unity storage calls, including qualified ones. character.SessionState is a runtime property.
        private static readonly Regex StorageCall = new(
            @"(?<![\w.])(?:UnityEditor\s*\.\s*)?(?:SessionState|EditorPrefs)\s*\.\s*\w+\s*\(");

        [Test]
        public void DirectStorageCallsAreLimitedToKnownExceptions()
        {
            string root = Path.Combine(Convai.Editor.ConvaiSdkLocation.SdkRoot, "SDK");
            if (!Directory.Exists(root)) Assert.Ignore($"SDK root not found at {root}.");

            var callers = new List<string>();
            foreach (string path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (relative.StartsWith("Editor/UI/", StringComparison.Ordinal)) continue;
                if (!relative.StartsWith("Editor/", StringComparison.Ordinal) &&
                    !Regex.IsMatch(relative, @"^Modules/[^/]+/Editor/")) continue;
                if (StorageCall.IsMatch(File.ReadAllText(path))) callers.Add(relative);
            }

            CollectionAssert.AreEquivalent(OutOfScope, callers,
                "Route remembered editor choices through ConvaiEditorUiState and remove stale exceptions.");
        }
    }
}
