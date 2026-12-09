using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Architecture
{
    /// <summary>
    ///     Keeps shipped views, relays and samples on <c>ConvaiManager.Transcripts</c> and spoken lines: none of them
    ///     subscribes to the raw transcript events, and none builds its text by appending what it receives.
    /// </summary>
    /// <remarks>
    ///     The raw events are the transcript engine's input. A view that reads them shows text the engine has not
    ///     merged, corrected or bounded, and one that appends received text duplicates or splits what was said.
    /// </remarks>
    public sealed class TranscriptPresentationGuardTests
    {
        private static readonly string[] ScannedRoots =
        {
            "SDK/Runtime/UI", "SDK/Runtime/Events", "SDK/Runtime/Notifications", "SDK/Runtime/Settings",
            "SDK/Runtime/DynamicContext", "SamplesShared", "Samples"
        };

        private static readonly Regex RawTranscriptEvent = new(
            @"\b(PlayerTranscriptReceived|CharacterTranscriptReceived|FinalUserTranscriptionReceived|" +
            @"RemotePlayerTranscriptReceived)\b",
            RegexOptions.Compiled);

        // A file that reads transcript text from the facade or from spoken lines.
        private static readonly Regex TranscriptConsumer = new(
            @"\b(ConvaiTranscripts|TranscriptChangeBatch|TranscriptCaption|CharacterSpokenLine|OnSpokenLine)\b|" +
            @"\.Transcripts\b|SubscribeCaptions|SubscribeFinalized|TranscriptEntry\b|TranscriptChange\b",
            RegexOptions.Compiled);

        private static readonly Regex Append = new(@"\.Append(Line)?\s*\(", RegexOptions.Compiled);

        [Test]
        [Category("Architecture")]
        public void ShippedViewsAndSamples_ReadTranscriptsWithoutRawEventsOrAppending()
        {
            string packageRoot = Convai.Editor.ConvaiSdkLocation.SdkRoot;
            if (packageRoot == null || !Directory.Exists(Path.Combine(packageRoot, "SDK")))
                Assert.Ignore("Package sources are not available in this installation.");

            var violations = new List<string>();
            int consumers = 0;
            foreach (string root in ScannedRoots)
            {
                string directory = Path.Combine(packageRoot, root);
                if (!Directory.Exists(directory))
                {
                    violations.Add($"{root}: scanned folder is missing");
                    continue;
                }

                foreach (string file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
                {
                    string relativePath = Path.GetRelativePath(packageRoot, file).Replace('\\', '/');
                    string[] lines = PackageFiles.ReadAllLines(file);
                    bool consumer = false;
                    foreach (string line in lines)
                        consumer |= !IsComment(line) && TranscriptConsumer.IsMatch(line);
                    if (consumer) consumers++;

                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (IsComment(lines[i])) continue;
                        if (RawTranscriptEvent.IsMatch(lines[i]))
                            violations.Add($"{relativePath}:{i + 1} uses a raw transcript event");
                        else if (consumer && Append.IsMatch(lines[i]))
                            violations.Add($"{relativePath}:{i + 1} appends text in a transcript view");
                    }
                }
            }

            Assert.That(consumers, Is.GreaterThan(0), "The guard found no transcript views to check.");
            Assert.IsEmpty(violations,
                "Read history from ConvaiManager.Transcripts (assign Entry.Text) and speech from " +
                "ConvaiCharacter.OnSpokenLine or the facade's captions:\n" + string.Join("\n", violations));
        }

        private static bool IsComment(string line)
        {
            string trimmed = line.TrimStart();
            return trimmed.StartsWith("//") || trimmed.StartsWith("*");
        }
    }
}
