using System;
using System.IO;
using System.Linq;
using Convai.Editor;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.AI
{
    public sealed class ConvaiAICodingSetupTests
    {
        private static readonly DateTime Now = new(2026, 11, 9, 12, 0, 0, DateTimeKind.Utc);
        private const string ProjectRoot = "/Users/dev/UnityProject";

        [Test]
        public void PipelineRepairTargetsSupportedVersion()
        {
            Assert.That(ConvaiPipelineSupport.PackageId, Is.EqualTo("com.unity.pipeline@0.10.0-exp.1"));
            Assert.That(ConvaiPipelineSupport.IsSupported(ConvaiPipelineSupport.Minimum), Is.True);
        }

        [TestCase("SDK/Editor/AI/Pipeline/Convai.Editor.AI.Pipeline.asmdef")]
        [TestCase("Tests/EditMode/AI/Pipeline/Convai.Tests.EditMode.AI.Pipeline.asmdef")]
        public void PipelineAssemblyGatesMatchTheSupportedRange(string asmdef)
        {
            JObject definition = JObject.Parse(File.ReadAllText(Path.Combine(ConvaiSdkLocation.SdkRoot, asmdef)));
            string expression = definition["versionDefines"]?
                .FirstOrDefault(entry => entry.Value<string>("name") == ConvaiPipelineSupport.PackageName)?
                .Value<string>("expression");

            Assert.That(
                expression,
                Is.EqualTo($"[{ConvaiPipelineSupport.Minimum},{ConvaiPipelineSupport.MaximumExclusive})"));
        }

        [Test]
        public void SetupDocumentationInstallsTheSupportedMinimum() =>
            Assert.That(
                File.ReadAllText(Path.Combine(ConvaiSdkLocation.SdkRoot, "Documentation/ai-coding.md")),
                Does.Contain($"unity pipeline install --project-path <path> --version {ConvaiPipelineSupport.Minimum}"));

        [TestCase(null, false)]
        [TestCase("invalid", false)]
        [TestCase("0.9.1-exp.1", false)]
        [TestCase("0.10.0-exp.0", false)]
        [TestCase("0.10.0-exp.1", true)]
        [TestCase("0.10.0-exp.2", true)]
        [TestCase("0.10.0-exp.1.1", true)]
        [TestCase("0.10.0-pre.1", true)]
        [TestCase("0.10.0-rc.1", true)]
        [TestCase("0.10.0-dev.9", false)]
        [TestCase("0.10.0", true)]
        [TestCase("0.10.5", true)]
        [TestCase("0.11.0-exp.1", false)]
        [TestCase("0.11.0", false)]
        [TestCase("0.12.0", false)]
        public void PipelineCompatibilityFollowsTheSupportedRange(string version, bool expected) =>
            Assert.That(ConvaiPipelineSupport.IsSupported(version), Is.EqualTo(expected));

        [TestCase(null, true)]
        [TestCase("0.9.1-exp.1", true)]
        [TestCase("0.10.0-exp.1", false)]
        public void PipelineRepairIsOfferedOnlyForMissingOrUnsupportedVersions(string version, bool expected) =>
            Assert.That(ConvaiAICodingSetup.CanRepairPipeline(version), Is.EqualTo(expected));

        [TestCase(true)]
        [TestCase(false)]
        public void OverdueInstallSurvivesReloadAndNeverAddsTwice(bool retry)
        {
            var progress = new ConvaiRepairProgress();
            Assert.That(progress.BeginPipeline(false, 0), Is.True);
            progress.ObserveInstall(null, TimeSpan.TicksPerMinute - 1);
            Assert.That(progress.Running, Is.True);

            progress = UnityEngine.JsonUtility.FromJson<ConvaiRepairProgress>(UnityEngine.JsonUtility.ToJson(progress));
            progress.ObserveInstall(null, TimeSpan.TicksPerMinute);
            Assert.That(progress.Phase, Is.EqualTo(ConvaiRepairPhase.InstallOverdue));
            Assert.That(progress.Running, Is.False);
            if (retry)
                Assert.That(progress.BeginPipeline(false, TimeSpan.TicksPerMinute), Is.False);

            progress.ObserveInstall(true, 2 * TimeSpan.TicksPerMinute);
            Assert.That(progress.Phase, Is.EqualTo(ConvaiRepairPhase.WaitingToCompile));
            Assert.That(progress.Expired(2 * TimeSpan.TicksPerMinute), Is.False);
        }

        [Test]
        public void FailedInstallReleasesOwnershipForExplicitRetry()
        {
            var progress = new ConvaiRepairProgress();
            Assert.That(progress.BeginPipeline(false, 0), Is.True);
            progress.ObserveInstall(false, 1);
            Assert.That(progress.Phase, Is.EqualTo(ConvaiRepairPhase.Idle));
            Assert.That(progress.BeginPipeline(false, 2), Is.True);
        }

        [Test]
        public void MissingDeclarationsAndBusyEditorTimeOutAndSupportedRetryOnlyCompiles()
        {
            var progress = new ConvaiRepairProgress();
            Assert.That(ConvaiAICodingSetup.CanRepairPipeline(ConvaiPipelineSupport.Minimum, true), Is.True);
            Assert.That(progress.BeginPipeline(true, 0), Is.False);
            Assert.That(progress.Phase, Is.EqualTo(ConvaiRepairPhase.WaitingToCompile));
            Assert.That(progress.FinishCheck(false, TimeSpan.TicksPerMinute), Is.True);
            Assert.That(progress.Phase, Is.EqualTo(ConvaiRepairPhase.Idle));

            progress.Enter(ConvaiRepairPhase.CheckingPipeline, TimeSpan.TicksPerMinute);
            Assert.That(progress.FinishCheck(ConvaiRepairProgress.PipelineReady("0.9.0", 5, 0), TimeSpan.TicksPerMinute), Is.False);
            bool partial = ConvaiRepairProgress.PipelineReady(ConvaiPipelineSupport.Minimum, 5, 1);
            Assert.That(progress.FinishCheck(partial, TimeSpan.TicksPerMinute), Is.False);
            Assert.That(progress.FinishCheck(partial, 2 * TimeSpan.TicksPerMinute), Is.True);
            Assert.That(progress.BeginPipeline(true, 2 * TimeSpan.TicksPerMinute), Is.False);
            progress.Enter(ConvaiRepairPhase.CheckingPipeline, 2 * TimeSpan.TicksPerMinute);
            bool ready = ConvaiRepairProgress.PipelineReady(ConvaiPipelineSupport.Minimum, 5, 0);
            Assert.That(progress.FinishCheck(ready, 2 * TimeSpan.TicksPerMinute), Is.True);
            Assert.That(progress.Phase, Is.EqualTo(ConvaiRepairPhase.Idle));
        }

        [Test]
        public void ExpectedToolNamesAreReadFromTheCatalog() =>
            Assert.That(
                ConvaiAICodingSetup.ExpectedToolNames,
                Is.EquivalentTo(ConvaiMcpToolCatalog.All.Select(toolId => toolId.Replace('.', '_'))));

        [Test]
        public void ToolCatalogRejectsWrongNamesEvenWhenCountMatches()
        {
            string[] wrongNames = ConvaiAICodingSetup.ExpectedToolNames.ToArray();
            // The stand-in has to be a name no tool will ever carry. It used to be
            // Convai_ConfigureBodyAnimation, which stopped being wrong the moment that tool
            // shipped — and a test whose wrong answer quietly becomes right tests nothing.
            wrongNames[0] = "Convai_NoSuchToolWillEverBeNamedThis";

            Assert.That(
                ConvaiUnityCliProbe.CountMissingCommands(ConvaiAICodingSetup.ExpectedToolNames, wrongNames),
                Is.EqualTo(1));
        }

        [Test]
        public void RouteReportsEachMissingPrerequisiteInOrder()
        {
            Assert.That(Route(cliFound: false).State, Is.EqualTo(ConvaiUnityCliRouteState.CliNotFound));
            Assert.That(Route(pipeline: null).State, Is.EqualTo(ConvaiUnityCliRouteState.PipelineMissing));
            Assert.That(Route(pipeline: "0.9.1-exp.1").State, Is.EqualTo(ConvaiUnityCliRouteState.PipelineUnsupported));
            Assert.That(Route(compiling: true).State, Is.EqualTo(ConvaiUnityCliRouteState.Compiling));
            Assert.That(Route(missing: 3).State, Is.EqualTo(ConvaiUnityCliRouteState.CommandsAbsent));
            Assert.That(
                Route(clientConfig: ConvaiClientConfigState.NotConfigured).State,
                Is.EqualTo(ConvaiUnityCliRouteState.ClientNotConfigured));
            Assert.That(
                Route(clientConfig: ConvaiClientConfigState.UnityCliWrongProject).State,
                Is.EqualTo(ConvaiUnityCliRouteState.ClientWrongProject));
        }

        [Test]
        public void PipelineMessagesAreActionable()
        {
            Assert.That(Route(pipeline: null).Detail, Does.Contain("Fix").And.Contain("sign-in"));
            Assert.That(Route(pipeline: "0.12.0").Detail, Does.Contain("0.12.0").And.Contain("0.10.x, from 0.10.0-exp.1"));
        }

        [Test]
        public void CommandsAbsentNamesTheActualMissingCount() =>
            Assert.That(Route(missing: 3).Detail, Does.Contain("3 of 52"));

        [Test]
        public void AnEmptyCatalogIsNeverTreatedAsComplete() =>
            Assert.That(Route(expected: 0).State, Is.EqualTo(ConvaiUnityCliRouteState.CommandsAbsent));

        [Test]
        public void AConfiguredClientAloneIsNeverVerified()
        {
            ConvaiUnityCliRouteStatus status = Route();

            Assert.That(status.State, Is.EqualTo(ConvaiUnityCliRouteState.AwaitingHandlerResult));
            Assert.That(status.HasHandlerResult, Is.False);
            Assert.That(status.IsUsable, Is.True);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not a date")]
        public void AnUnreadableStampDoesNotIndicateACall(string stamp) =>
            Assert.That(Route(stamp: stamp).HasHandlerResult, Is.False);

        [Test]
        public void AStampReportsWhenTheHandlerReturned()
        {
            ConvaiUnityCliRouteStatus status = Route(stamp: Now.AddMinutes(-5).ToString("o"));

            Assert.That(status.HasHandlerResult, Is.True);
            Assert.That(status.Detail, Does.Contain("5 min ago"));
        }

        [TestCase(null, null, false, false)]
        [TestCase("{\"mcpServers\":{\"unity-mcp\":{\"command\":\"relay_mac_arm64\",\"args\":[\"--mcp\"]}}}",
            null, false, false)]
        [TestCase("{\"mcpServers\":{\"unity\":{\"command\":\"unity\",\"args\":[\"mcp\",\"--project-path\",\"/elsewhere\"]}}}",
            "[mcp_servers.unity]\ncommand='unity'\nargs=['mcp', '--tool-groups']", false, true)]
        public void AnEditorCallAndEachClientRegistrationHaveIndependentResults(
            string claudeJson, string codexToml, bool claudeConfigured, bool codexConfigured)
        {
            ConvaiClientConfigStatus claude = ConvaiClaudeClientConfigProbe.Evaluate(claudeJson, null, ProjectRoot);
            ConvaiClientConfigStatus codex = ConvaiCodexClientConfigProbe.Evaluate(codexToml, null, ProjectRoot);
            ConvaiUnityCliRouteStatus route = Route(clientConfig: claude.State, codexConfig: codex.State,
                stamp: Now.ToString("o"));

            Assert.That(route.Label, Is.EqualTo("Convai handler returned a result"));
            Assert.That(ConvaiAICodingSetup.IsClientConfigHealthy(claude.State), Is.EqualTo(claudeConfigured));
            Assert.That(ConvaiAICodingSetup.IsClientConfigHealthy(codex.State), Is.EqualTo(codexConfigured));
        }

        [Test]
        public void AHandlerResultRemainsVisibleWhenTheCliSearchMisses() =>
            Assert.That(Route(cliFound: false, stamp: Now.ToString("o")).HasHandlerResult, Is.True);

        [Test]
        public void AWrongProjectRegistrationDoesNotHideAnEditorCall() =>
            Assert.That(
                Route(clientConfig: ConvaiClientConfigState.UnityCliWrongProject, stamp: Now.ToString("o")).State,
                Is.EqualTo(ConvaiUnityCliRouteState.HandlerReturned));

        [Test]
        public void ACodexEntryAloneAwaitsTheFirstCallAndNamesCodex()
        {
            ConvaiUnityCliRouteStatus status = Route(
                clientConfig: ConvaiClientConfigState.NotConfigured,
                codexConfig: ConvaiClientConfigState.UnityCliConfigured);

            Assert.That(status.State, Is.EqualTo(ConvaiUnityCliRouteState.AwaitingHandlerResult));
            Assert.That(status.Detail, Does.StartWith("Codex is configured"));
        }

        [Test]
        public void AClientConfiguredForThisProjectOutweighsAnotherPinnedElsewhere() =>
            Assert.That(
                Route(
                    clientConfig: ConvaiClientConfigState.UnityCliWrongProject,
                    codexConfig: ConvaiClientConfigState.UnityCliConfigured).State,
                Is.EqualTo(ConvaiUnityCliRouteState.AwaitingHandlerResult));

        [Test]
        public void AWrongProjectNamesTheClientPinnedElsewhere() =>
            Assert.That(
                Route(
                    clientConfig: ConvaiClientConfigState.NotConfigured,
                    codexConfig: ConvaiClientConfigState.UnityCliWrongProject).Detail,
                Does.Contain("for Codex"));

        [Test]
        public void ConfigurationIsUnreadableOnlyWhenNoClientCouldBeRead()
        {
            Assert.That(
                Route(
                    clientConfig: ConvaiClientConfigState.UnableToInspect,
                    codexConfig: ConvaiClientConfigState.UnableToInspect).State,
                Is.EqualTo(ConvaiUnityCliRouteState.ClientConfigUnreadable));
            Assert.That(
                Route(
                    clientConfig: ConvaiClientConfigState.UnableToInspect,
                    codexConfig: ConvaiClientConfigState.NotConfigured).State,
                Is.EqualTo(ConvaiUnityCliRouteState.ClientNotConfigured));
        }

        [TestCase(30, "just now")]
        [TestCase(120, "2 min ago")]
        [TestCase(7200, "2 h ago")]
        [TestCase(172800, "2 d ago")]
        [TestCase(-10, "just now")]
        public void ElapsedTimeReadsPlainly(int seconds, string expected) =>
            Assert.That(ConvaiUnityCliProbe.DescribeElapsed(TimeSpan.FromSeconds(seconds)), Is.EqualTo(expected));

        [Test]
        public void TheRouteIsUsableOnceTheProjectSideIsReady()
        {
            Assert.That(Route(clientConfig: ConvaiClientConfigState.NotConfigured).IsUsable, Is.True);
            Assert.That(Route(cliFound: false).IsUsable, Is.False);
            Assert.That(Route(pipeline: null).IsUsable, Is.False);
            Assert.That(Route(missing: 1).IsUsable, Is.False);
        }

        [Test]
        public void OnboardingNamesTheUnityCli() =>
            Assert.That(ConvaiAICodingSetup.OnboardingMessage, Does.StartWith("Unity CLI detected"));

        [TestCase((int)ConvaiClientConfigState.UnityCliConfigured, true)]
        [TestCase((int)ConvaiClientConfigState.UnityCliWrongProject, false)]
        [TestCase((int)ConvaiClientConfigState.NotConfigured, false)]
        [TestCase((int)ConvaiClientConfigState.UnableToInspect, false)]
        public void ClientConfigIsHealthyOnlyWithAUnityCliEntryForThisProject(int state, bool expected) =>
            Assert.That(
                ConvaiAICodingSetup.IsClientConfigHealthy((ConvaiClientConfigState)state),
                Is.EqualTo(expected));

        [Test]
        public void CodexSetupRegistersTheDetectedCliWithoutChangingSandboxPolicy()
        {
            string command = ConvaiUnityCliProbe.BuildConfigureCommand(ConvaiAgentClient.Codex,
                "/opt/My CLI/unity", "/Users/dev/a$b`c'd\\e", windows: false);
            Assert.That(command, Is.EqualTo("codex mcp add unity -- '/opt/My CLI/unity' mcp --tool-groups " +
                "--project-path '/Users/dev/a$b`c'\\''d\\e'"));
            Assert.That(ConvaiAICodingSetup.GetUnityCliSetupHelp(ConvaiAgentClient.Codex), Does.Contain("preserves"));
        }

        [Test]
        public void ClaudeRegistersTheDetectedCliInUserScope() =>
            Assert.That(ConvaiUnityCliProbe.BuildConfigureCommand(ConvaiAgentClient.ClaudeCode,
                    "/Users/dev/.unity/bin/unity", ProjectRoot, windows: false),
                Is.EqualTo("claude mcp add --scope user --transport stdio unity-editor-mcp -- " +
                    "'/Users/dev/.unity/bin/unity' mcp --tool-groups --project-path '/Users/dev/UnityProject'"));

        [TestCase(true, "codex mcp add unity")]
        [TestCase(false, "claude mcp add --scope user --transport stdio unity-editor-mcp")]
        public void IndividualToolsWorkWithoutTheGroupingOption(bool codex, string registration)
        {
            var client = codex ? ConvaiAgentClient.Codex : ConvaiAgentClient.ClaudeCode;
            string command = ConvaiUnityCliProbe.BuildConfigureCommand(client, "/opt/unity", ProjectRoot,
                windows: false, groupedTools: false);
            Assert.That(command, Is.EqualTo(registration + " -- '/opt/unity' mcp --project-path '/Users/dev/UnityProject'"));
        }

        [Test]
        public void PowerShellKeepsExecutableAndProjectArgumentsLiteral() =>
            Assert.That(ConvaiUnityCliProbe.BuildConfigureCommand(ConvaiAgentClient.Codex,
                    @"C:\Dev's Tools\unity.exe", @"C:\Dev\$Game` 1", windows: true),
                Is.EqualTo(@"codex mcp add unity -- 'C:\Dev''s Tools\unity.exe' mcp --tool-groups --project-path 'C:\Dev\$Game` 1'"));

        [Test]
        public void SetupCommandIsUnavailableUntilTheCliIsFound() =>
            Assert.That(ConvaiUnityCliProbe.BuildConfigureCommand(ConvaiAgentClient.Codex,
                null, ProjectRoot, windows: false), Is.Null);

        [Test]
        public void CommandsAreReadByAttributeNameAndIgnoreOtherMethods()
        {
            Assert.That(ConvaiUnityCliProbe.CliCommandAttributeName, Is.EqualTo("Unity.Pipeline.Commands.CliCommandAttribute"));
            Assert.That(
                ConvaiUnityCliProbe.ReadCommandNames(typeof(StandInCommands), typeof(CliCommandAttribute).FullName),
                Is.EquivalentTo(new[] { "Convai_First", "Convai_Second" }));
        }

        [Test]
        public void AMissingCommandsAssemblyHasNoCommands() =>
            Assert.That(ConvaiUnityCliProbe.ReadCommandNames(null), Is.Empty);

        [Test]
        public void MissingCommandsAreCountedAgainstTheCatalog()
        {
            string[] expected = { "Convai_A", "Convai_B", "Convai_C" };

            Assert.That(ConvaiUnityCliProbe.CountMissingCommands(expected, new[] { "Convai_B" }), Is.EqualTo(2));
            Assert.That(ConvaiUnityCliProbe.CountMissingCommands(expected, expected), Is.Zero);
            Assert.That(ConvaiUnityCliProbe.CountMissingCommands(expected, new[] { "convai_a" }), Is.EqualTo(3));
        }

        [Test]
        public void FirstPathInstallWinsOverTheUsualInstall()
        {
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            try
            {
                string usual = Path.Combine(root, ".unity", "bin");
                string first = Path.Combine(root, "first");
                string second = Path.Combine(root, "second");
                foreach (string directory in new[] { usual, first, second })
                {
                    Directory.CreateDirectory(directory);
                    File.WriteAllText(Path.Combine(directory, "unity.exe"), string.Empty);
                }

                string path = $"\"{first}\"{Path.PathSeparator}{second}";
                Assert.That(ConvaiUnityCliProbe.FindExecutable(root, true, path), Is.EqualTo(Path.Combine(first, "unity.exe")));
                Assert.That(ConvaiUnityCliProbe.FindExecutable(root, true, ""), Is.EqualTo(Path.Combine(usual, "unity.exe")));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [TestCase(".local")]
        [TestCase(".unity")]
        [Platform(Exclude = "Win")]
        public void UnixSearchSkipsNonExecutableFilesAndUsesTheFallbackInstall(string installDirectory)
        {
            string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            try
            {
                string directory = Path.Combine(root, installDirectory, "bin");
                string cli = Path.Combine(directory, "unity");
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(root, "unity"), string.Empty);
                File.WriteAllText(cli, string.Empty);
                using (var chmod = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/chmod", "+x unity")
                       { WorkingDirectory = directory, UseShellExecute = false }))
                {
                    chmod.WaitForExit();
                    Assert.That(chmod.ExitCode, Is.Zero);
                }

                Assert.That(ConvaiUnityCliProbe.FindExecutable(root, false, root), Is.EqualTo(cli));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static ConvaiUnityCliRouteStatus Route(
            bool cliFound = true,
            string pipeline = "0.10.0-exp.1",
            bool compiling = false,
            int expected = 52,
            int missing = 0,
            ConvaiClientConfigState clientConfig = ConvaiClientConfigState.UnityCliConfigured,
            string stamp = null,
            ConvaiClientConfigState codexConfig = ConvaiClientConfigState.NotConfigured) =>
            ConvaiUnityCliProbe.Evaluate(cliFound, pipeline, compiling, expected, missing, clientConfig, codexConfig, stamp, Now);

        // Stands in for Pipeline's attribute, which this assembly cannot reference; the probe matches attributes by full name.
        [AttributeUsage(AttributeTargets.Method)]
        private sealed class CliCommandAttribute : Attribute
        {
            public CliCommandAttribute(string group, string name, string description) { }
        }

        private static class StandInCommands
        {
            [CliCommand("Convai", "First", "A public command.")]
            public static void First() { }

            [CliCommand("Convai", "Second", "A private command.")]
            private static void Second() { }

            public static void NotACommand() { }
        }
    }
}
