using Convai.Editor;
using NUnit.Framework;

namespace Convai.Tests.EditMode.AICoding
{
    /// <summary>
    ///     Codex keeps MCP servers in TOML. The fixtures follow what <c>unity mcp configure codex</c>
    ///     writes: <c>[mcp_servers.unity]</c> with an absolute <c>unity</c> command and
    ///     <c>args = ["mcp", "--project-path", "&lt;project&gt;"]</c>.
    /// </summary>
    public sealed class ConvaiCodexClientConfigProbeTests
    {
        private const string ProjectRoot = "/Users/dev/UnityProject";

        [Test]
        public void TheConfigureCommandOutputIsConfigured()
        {
            ConvaiClientConfigStatus status = Evaluate(UnityCli("unity", ProjectRoot), null);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
            Assert.That(status.ServerName, Is.EqualTo("unity"));
            Assert.That(status.Location, Is.EqualTo(ConvaiCodexClientConfigProbe.UserLocation));
        }

        [Test]
        public void MultiLineArgsWithLiteralStringsAndCommentsAreRead()
        {
            const string user =
                "# Codex settings\n" +
                "model = \"gpt-5\"\n\n" +
                "[mcp_servers.unity] # added by unity mcp configure\n" +
                "command = '/opt/homebrew/bin/unity'\n" +
                "args = [\n" +
                "  'mcp', # subcommand\n" +
                "  \"--project-path\",\n" +
                "  '" + ProjectRoot + "',\n" +
                "]\n";

            Assert.That(Evaluate(user, null).State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
        }

        [Test]
        public void AWindowsCommandWithEscapedBackslashesIsRecognized()
        {
            const string user =
                "[mcp_servers.unity]\r\n" +
                "command = \"C:\\\\Program Files\\\\Unity CLI\\\\unity.exe\"\r\n" +
                "args = [\"mcp\"]\r\n";

            Assert.That(Evaluate(user, null).State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
        }

        [Test]
        public void InlineTablesAndDottedKeysAreRead()
        {
            const string inline = "[mcp_servers]\nunity = { command = \"unity\", args = [\"mcp\"] }\n";
            const string dotted = "mcp_servers.my-unity.command = \"unity\"\nmcp_servers.my-unity.args = [\"mcp\"]\n";

            Assert.That(Evaluate(inline, null).State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
            ConvaiClientConfigStatus status = Evaluate(dotted, null);
            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
            Assert.That(status.ServerName, Is.EqualTo("my-unity"));
        }

        [Test]
        public void AnEntryPinnedElsewhereIsAWrongProjectWithoutEchoingThePath()
        {
            ConvaiClientConfigStatus status = Evaluate(UnityCli("unity", "/Users/dev/OtherProject"), null);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliWrongProject));
            Assert.That(status.Detail, Does.Not.Contain("OtherProject"));
        }

        [Test]
        public void OneEntryForThisProjectBeatsAnotherPinnedElsewhere()
        {
            string user = UnityCli("elsewhere", "/Users/dev/OtherProject") + UnityCli("here", ProjectRoot);

            ConvaiClientConfigStatus status = Evaluate(user, null);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
            Assert.That(status.ServerName, Is.EqualTo("here"));
        }

        [Test]
        public void AProjectValueReplacesTheUserValueAtTheSameKey()
        {
            string user = UnityCli("unity", "/Users/dev/OtherProject");
            const string project = "[mcp_servers.unity]\nargs = [\"mcp\"]\n";

            ConvaiClientConfigStatus status = Evaluate(user, project);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnityCliConfigured));
            Assert.That(status.Location, Is.EqualTo(ConvaiCodexClientConfigProbe.ProjectLocation));
        }

        [Test]
        public void ADisabledEntryIsIgnored() =>
            Assert.That(
                Evaluate(UnityCli("unity", ProjectRoot) + "enabled = false\n", null).State,
                Is.EqualTo(ConvaiClientConfigState.NotConfigured));

        [Test]
        public void ALeftoverRelayEntryAloneIsNotConfigured()
        {
            const string user =
                "[mcp_servers.unity_mcp]\n" +
                "command = \"/Users/dev/.unity/relay/relay_mac_arm64.app/Contents/MacOS/relay_mac_arm64\"\n" +
                "args = [\"--mcp\"]\n";

            Assert.That(Evaluate(user, null).State, Is.EqualTo(ConvaiClientConfigState.NotConfigured));
        }

        [Test]
        public void OtherTablesMultiLineStringsAndSubtablesAreNotMistakenForServers()
        {
            const string user =
                "developer_instructions = \"\"\"\n[mcp_servers.fake]\ncommand = \"unity\"\n\"\"\"\n" +
                "[[skills.config]]\ncommand = \"unity\"\nargs = [\"mcp\"]\n" +
                "[mcp_servers.unity.env]\ncommand = \"unity\"\nargs = [\"mcp\"]\n" +
                "[profiles.fast]\nmodel = \"gpt-5\"\nstartup_timeout = 2024-01-01T00:00:00Z\nsizes = [[1, 2], [3]]\n";

            Assert.That(Evaluate(user, null).State, Is.EqualTo(ConvaiClientConfigState.NotConfigured));
        }

        [Test]
        public void NoConfigurationAtAllReportsNotConfigured()
        {
            ConvaiClientConfigStatus status = Evaluate(null, null);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.NotConfigured));
            Assert.That(status.Location, Is.Null);
        }

        [TestCase("[mcp_servers.unity]\ncommand = \"sk-SECRETVALUE\n", TestName = "UnterminatedString")]
        [TestCase("[mcp_servers.unity]\nargs = [\"mcp\", \"sk-SECRETVALUE\"", TestName = "UnterminatedArray")]
        [TestCase("[mcp_servers.unity]\ncommand = \"a\\qsk-SECRETVALUE\"\n", TestName = "InvalidEscape")]
        [TestCase("[mcp_servers.unity]\ncommand = \"\\UFFFFFFFFsk-SECRETVALUE\"\n", TestName = "InvalidUnicodeScalar")]
        public void UnparseableConfigurationReportsTheLineWithoutTheValue(string user)
        {
            ConvaiClientConfigStatus status = Evaluate(user, null);

            Assert.That(status.State, Is.EqualTo(ConvaiClientConfigState.UnableToInspect));
            Assert.That(status.Detail, Does.Contain("line 2"));
            Assert.That(status.Detail, Does.Not.Contain("SECRETVALUE"));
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
            Assert.That(Evaluate(malformed + UnityCli("valid", ProjectRoot), null).ServerName, Is.EqualTo("valid"));
        }

        private static string WithArguments(string arguments) =>
            "[mcp_servers.broken]\ncommand = \"unity\"\nargs = [" + arguments + "]\n";

        private static ConvaiClientConfigStatus Evaluate(string user, string project) =>
            ConvaiCodexClientConfigProbe.Evaluate(user, project, ProjectRoot);

        private static string UnityCli(string name, string projectPath) =>
            $"[mcp_servers.{name}]\ncommand = \"/opt/homebrew/bin/unity\"\nargs = [\"mcp\", \"--project-path\", \"{projectPath}\"]\n";
    }
}
