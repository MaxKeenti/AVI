using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Architecture
{
    public class EditorFeedbackGuardTests
    {
        private static readonly Regex DirectFeedback = new(
            @"\b(?:EditorUtility\s*\.\s*DisplayDialog|DisplayDialogComplex|ShowNotification)\s*\(");

        [Test]
        public void EditorSourceFiles_RouteDialogsAndNotificationsThroughConvaiEditorFeedback()
        {
            string sdkRoot = Path.Combine(Convai.Editor.ConvaiSdkLocation.SdkRoot, "SDK");
            if (!Directory.Exists(sdkRoot))
                Assert.Ignore($"SDK root not found at {sdkRoot}.");

            string editorRoot = Path.Combine(sdkRoot, "Editor");
            string feedback = Path.Combine(editorRoot, "UI", "ConvaiEditorFeedback.cs");
            IEnumerable<string> editorFolders = Directory.EnumerateDirectories(Path.Combine(sdkRoot, "Modules"))
                .Select(module => Path.Combine(module, "Editor"))
                .Where(Directory.Exists)
                .Prepend(editorRoot);
            var actual = new List<string>();
            foreach (string folder in editorFolders)
            foreach (string path in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            {
                if (path == feedback) continue;
                // XML references to the Unity API may remain after the last call is migrated.
                string source = string.Join("\n", File.ReadLines(path)
                    .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
                if (DirectFeedback.IsMatch(source))
                    actual.Add(Path.GetFileName(path));
            }

            Assert.IsEmpty(actual,
                "These files call DisplayDialog, DisplayDialogComplex or ShowNotification directly. Route " +
                "the feedback through ConvaiEditorFeedback (SDK/Editor/UI):\n" + string.Join("\n", actual));
        }
    }
}
