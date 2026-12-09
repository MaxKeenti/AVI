using System;
using Convai.Editor;
using NUnit.Framework;

namespace Convai.Tests.EditMode.AICoding
{
    /// <summary>
    ///     The probe must find a <c>unity mcp</c> entry in any of Claude's three configuration
    ///     locations and respect local &gt; project &gt; user precedence. The entry key is never the
    ///     matcher: Unity's generated entry is often called <c>unity-mcp</c>, but a differently named
    ///     entry with the same command is just as effective.
    /// </summary>
    public sealed class ConvaiClaudeClientConfigProbeTests
    {
        private const string ProjectRoot = "/Users/dev/UnityProject";

        [Test]
        public void ProjectLocalEntryIsConfigured()
        {
            string user = "{\"projects\":{\"" + ProjectRoot + "\":{\"mcpServers\":{" + UnityCli("unity-mcp") + "}}}}";

            ConvaiClientConfigStatus status = Evaluate(user, null);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
            Assert.That(status.Location, Is.EqualTo(At(ConvaiClaudeConfigScope.ProjectLocal)));
            Assert.That(status.ServerName, Is.EqualTo("unity-mcp"));
        }

        [Test]
        public void AnEntryDisabledForThisProjectIsIgnored()
        {
            string user = "{\"mcpServers\":{" + UnityCli("unity") + "},\"projects\":{\"" +
                          ProjectRoot + "\":{\"disabledMcpServers\":[\"unity\"]}}}";

            Assert.That(Evaluate(user, null).State, Is.EqualTo(ConvaiClientConfigState.NotConfigured));
        }

        [Test]
        public void AUserEntryWithAnyNameIsConfigured()
        {
            string user = "{\"mcpServers\":{" + UnityCli("my-unity") + "}}";

            ConvaiClientConfigStatus status = Evaluate(user, null);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
            Assert.That(status.Location, Is.EqualTo(At(ConvaiClaudeConfigScope.User)));
            Assert.That(status.ServerName, Is.EqualTo("my-unity"));
        }

        [Test]
        public void ProjectSharedMcpJsonEntryIsConfigured()
        {
            string project = "{\"mcpServers\":{" + UnityCli("shared-unity") + "}}";

            ConvaiClientConfigStatus status = Evaluate(null, project);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
            Assert.That(status.Location, Is.EqualTo(At(ConvaiClaudeConfigScope.ProjectShared)));
        }

        [TestCase(ProjectRoot, TestName = "ExactPath")]
        [TestCase(ProjectRoot + "/", TestName = "TrailingSlash")]
        [TestCase(ProjectRoot + "//", TestName = "RepeatedTrailingSlash")]
        public void AUnityCliEntryPinnedToThisProjectIsConfigured(string pinned)
        {
            string project = "{\"mcpServers\":{" + UnityCli("unity-mcp", pinned) + "}}";

            ConvaiClientConfigStatus status = Evaluate(null, project);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
            Assert.That(status.Location, Is.EqualTo(At(ConvaiClaudeConfigScope.ProjectShared)));
        }

        [Test]
        public void ARelativePinThatResolvesToThisProjectIsConfigured()
        {
            string project = $"{{\"mcpServers\":{{\"unity\":{{\"command\":\"unity\",\"args\":[\"mcp\",\"--project-path\",\".\"]}}}}}}";

            ConvaiClientConfigStatus status = Evaluate(null, project);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
        }

        [Test]
        public void ARelativePinToAnotherFolderIsAWrongProject()
        {
            string project = $"{{\"mcpServers\":{{\"unity\":{{\"command\":\"unity\",\"args\":[\"mcp\",\"--project-path\",\"../Other\"]}}}}}}";

            ConvaiClientConfigStatus status = Evaluate(null, project);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliWrongProject));
        }

        [Test]
        public void AUnityCliEntryPinnedElsewhereIsAWrongProjectWithoutEchoingThePath()
        {
            string user = "{\"mcpServers\":{" + UnityCli("unity-mcp", "/Users/dev/OtherProject") + "}}";

            ConvaiClientConfigStatus status = Evaluate(user, null);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliWrongProject));
            Assert.That(status.ServerName, Is.EqualTo("unity-mcp"));
            Assert.That(status.Detail, Does.Not.Contain("OtherProject"));
        }

        [Test]
        public void OneEntryForThisProjectBeatsAnotherPinnedElsewhere()
        {
            string user = "{\"mcpServers\":{" + UnityCli("elsewhere", "/Users/dev/OtherProject") + "," + UnityCli("here", ProjectRoot) + "}}";

            ConvaiClientConfigStatus status = Evaluate(user, null);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
            Assert.That(status.ServerName, Is.EqualTo("here"));
        }

        [Test]
        public void ALeftoverRelayEntryAloneIsNotConfigured() =>
            Assert.That(Evaluate("{\"mcpServers\":{" + Relay("unity-mcp") + "}}", null).State, Is.EqualTo(ConvaiClientConfigState.NotConfigured));

        [Test]
        public void ALeftoverRelayBesideAUnityCliEntryIsIgnored()
        {
            string user = "{\"mcpServers\":{" + Relay("a-relay") + "," + UnityCli("unity-cli") + "}}";

            ConvaiClientConfigStatus status = Evaluate(user, null);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
            Assert.That(status.ServerName, Is.EqualTo("unity-cli"));
        }

        [TestCase("/Users/dev/Project/", "/Users/dev/Project", true, TestName = "TrailingSlash")]
        [TestCase("C:\\Users\\Dev\\Project\\", "c:/users/dev/project", true, TestName = "WindowsSeparatorsAndCase")]
        [TestCase("/Users/dev/Project", "/Users/dev/Other", false, TestName = "DifferentPath")]
        public void ProjectPathsCompareThroughTheWindowsRules(string left, string right, bool expected) =>
            Assert.That(
                ConvaiUnityMcpRegistration.IsSameProjectPath(left, right, StringComparison.OrdinalIgnoreCase),
                Is.EqualTo(expected));

        [Test]
        public void ProjectPathsKeepCaseOutsideWindows() =>
            Assert.That(
                ConvaiUnityMcpRegistration.IsSameProjectPath("/Users/dev/Project", "/users/dev/project", StringComparison.Ordinal),
                Is.False);

        [Test]
        public void AProjectLocalOverrideHidesTheUserEntryItReplaces()
        {
            string user =
                "{\"mcpServers\":{" + UnityCli("unity-mcp", "/Users/dev/OtherProject") + "}," +
                "\"projects\":{\"" + ProjectRoot + "\":{\"mcpServers\":{" +
                "\"unity-mcp\":{\"command\":\"/usr/local/bin/unity\",\"args\":[\"mcp\"]}}}}}";

            ConvaiClientConfigStatus status = Evaluate(user, null);

            Assert.That(
                status.State,
                Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured),
                "The project-local entry overrides the user entry of the same name, so the user entry's pin is not effective.");
            Assert.That(status.Location, Is.EqualTo(At(ConvaiClaudeConfigScope.ProjectLocal)));
        }

        [Test]
        public void AProjectSharedEntryOverridesTheUserEntryOfTheSameName()
        {
            string user = "{\"mcpServers\":{" + UnityCli("unity-mcp") + "}}";
            string project = "{\"mcpServers\":{" + UnityCli("unity-mcp", "/Users/dev/OtherProject") + "}}";

            ConvaiClientConfigStatus status = Evaluate(user, project);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliWrongProject));
            Assert.That(status.Location, Is.EqualTo(At(ConvaiClaudeConfigScope.ProjectShared)));
        }

        [Test]
        public void ALeftoverRelayOfTheSameNameHidesTheUserEntry()
        {
            string user = "{\"mcpServers\":{" + UnityCli("unity-mcp") + "}}";
            string project = "{\"mcpServers\":{" + Relay("unity-mcp") + "}}";

            Assert.That(Evaluate(user, project).State, Is.EqualTo(ConvaiClientConfigState.NotConfigured));
        }

        [Test]
        public void AnEntryForAnotherProjectIsNotUsed()
        {
            string user = "{\"projects\":{\"/Users/dev/OtherProject\":{\"mcpServers\":{" + UnityCli("unity-mcp") + "}}}}";

            Assert.That(Evaluate(user, null).State, Is.EqualTo(ConvaiClientConfigState.NotConfigured));
        }

        [Test]
        public void TheProjectKeyMatchesDespiteATrailingSeparator()
        {
            string user = "{\"projects\":{\"" + ProjectRoot + "/\":{\"mcpServers\":{" + UnityCli("unity-mcp") + "}}}}";

            Assert.That(Evaluate(user, null).State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
        }

        [Test]
        public void NoConfigurationAtAllReportsNotConfigured()
        {
            ConvaiClientConfigStatus status = Evaluate(null, null);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.NotConfigured));
            Assert.That(status.Location, Is.Null);
        }

        [Test]
        public void UnparseableConfigurationReportsUnableToInspectWithoutEchoingIt()
        {
            ConvaiClientConfigStatus status = Evaluate("{ not json", null);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnableToInspect));
            Assert.That(status.Detail, Does.Not.Contain("not json"));
        }

        [Test]
        public void AParseErrorDetailReportsTheLocationWithoutTheOffendingValue()
        {
            // Newtonsoft's own message is "Input string '123DEADBEEF' is not a valid number.
            // Path 'apiKey', ...", which copies a configuration value into the UI diagnostic.
            ConvaiClientConfigStatus status = Evaluate("{\"apiKey\":123DEADBEEF}", null);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnableToInspect));
            Assert.That(status.Detail, Does.Not.Contain("DEADBEEF"));
            Assert.That(status.Detail, Does.Not.Contain("apiKey"));
            Assert.That(status.Detail, Does.Contain("line 1"), "The location is the useful part and is safe to show.");
        }

        [TestCase("[]", TestName = "CommandIsAnArray")]
        [TestCase("{}", TestName = "CommandIsAnObject")]
        [TestCase("7", TestName = "CommandIsANumber")]
        [TestCase("null", TestName = "CommandIsNull")]
        public void AMalformedCommandOnAnUnrelatedEntryDoesNotHideTheUnityCliEntry(string command)
        {
            string user =
                "{\"mcpServers\":{" +
                "\"other\":{\"command\":" + command + ",\"args\":[]}," +
                UnityCli("unity-mcp") + "}}";

            ConvaiClientConfigStatus status = Evaluate(user, null);

            Assert.That(
                status.State,
                Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured),
                "A malformed neighbour must be skipped, not throw out of the inspection.");
            Assert.That(status.ServerName, Is.EqualTo("unity-mcp"));
        }

        [TestCase("[]", TestName = "CommandIsAnArray")]
        [TestCase("{}", TestName = "CommandIsAnObject")]
        public void AMalformedCommandAloneReportsNotConfiguredRatherThanThrowing(string command)
        {
            string user = "{\"mcpServers\":{\"other\":{\"command\":" + command + ",\"args\":[\"mcp\"]}}}";

            Assert.That(Evaluate(user, null).State, Is.EqualTo(ConvaiClientConfigState.NotConfigured));
        }

        [TestCase("\"stdio\"", ExpectedResult = "UnityCliConfigured")]
        [TestCase("\"http\"", ExpectedResult = "NotConfigured")]
        [TestCase("{}", ExpectedResult = "NotConfigured")]
        public string ExplicitTransportDeterminesWhetherClaudeLaunchesTheCommand(string transport)
        {
            string config = "{\"mcpServers\":{\"unity\":{\"type\":" + transport +
                            ",\"command\":\"unity\",\"args\":[\"mcp\"]}}}";
            return Evaluate(config, null).State.ToString();
        }

        [TestCase("\"mcp\", \"configure\", \"codex\"", ExpectedResult = "NotConfigured")]
        [TestCase("\"help\", \"mcp\"", ExpectedResult = "NotConfigured")]
        [TestCase("\"mcp\", \"--help\"", ExpectedResult = "NotConfigured")]
        [TestCase("\"mcp\", \"--project-path\"", ExpectedResult = "NotConfigured")]
        [TestCase("\"mcp\", \"--project-path=\"", ExpectedResult = "NotConfigured")]
        [TestCase("\"mcp\", \"--project-path\", \"--tool-groups\"", ExpectedResult = "NotConfigured")]
        [TestCase("\"mcp\", \"--project-path\", 7", ExpectedResult = "NotConfigured")]
        [TestCase("\"mcp\", \"--project-path=../Other\"", ExpectedResult = "UnityCliWrongProject")]
        [TestCase("\"--quiet\", \"mcp\", \"--tool-groups\", \"--project-path=.\"", ExpectedResult = "UnityCliConfigured")]
        public string OnlyServerLaunchesCount(string arguments)
        {
            var status = Evaluate(WithArguments(arguments), null);
            Assert.That(status.Detail, Does.Not.Contain("Other"));
            return status.State.ToString();
        }

        [Test]
        public void AnInvalidPathDoesNotHideAValidServer()
        {
            string malformed = WithArguments("\"mcp\", \"--project-path\", \"bad\\u0000path\"");
            string valid = "{\"mcpServers\":{" + UnityCli("valid") + "}}";
            Assert.That(Evaluate(valid, malformed).ServerName, Is.EqualTo("valid"));
        }

        private static string WithArguments(string arguments) =>
            "{\"mcpServers\":{\"broken\":{\"command\":\"unity\",\"args\":[" + arguments + "]}}}";

        private static ConvaiClientConfigStatus Evaluate(string userConfig, string projectConfig) =>
            ConvaiClaudeClientConfigProbe.Evaluate(userConfig, projectConfig, ProjectRoot);

        private static string At(ConvaiClaudeConfigScope scope) => ConvaiClaudeClientConfigProbe.Describe(scope);

        private static string Relay(string name) =>
            "\"" + name + "\":{\"command\":\"/Users/dev/.unity/relay/relay_mac_arm64\",\"args\":[\"--mcp\"]}";

        private static string UnityCli(string name, string projectPath = null) =>
            "\"" + name + "\":{\"command\":\"/opt/homebrew/bin/unity\",\"args\":[\"mcp\"" +
            (projectPath == null ? string.Empty : ",\"--project-path\",\"" + projectPath + "\"") + "]}";
    }
}
