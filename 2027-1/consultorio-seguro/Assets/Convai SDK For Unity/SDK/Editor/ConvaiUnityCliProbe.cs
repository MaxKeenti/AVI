using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Convai.Editor
{
    internal enum ConvaiUnityCliRouteState
    {
        CliNotFound,
        PipelineMissing,
        PipelineUnsupported,
        Compiling,
        CommandsAbsent,
        ClientNotConfigured,
        ClientConfigUnreadable,
        ClientWrongProject,

        /// <summary>A client is configured, but the Editor has no recorded handler result.</summary>
        AwaitingHandlerResult,

        /// <summary>A Convai handler returned to Pipeline for response processing during this Editor session.</summary>
        HandlerReturned
    }

    internal readonly struct ConvaiUnityCliRouteStatus
    {
        internal ConvaiUnityCliRouteStatus(ConvaiUnityCliRouteState state, string detail)
        {
            State = state;
            Detail = detail;
        }

        internal ConvaiUnityCliRouteState State { get; }

        /// <summary>What the user should do next, or when the last call happened.</summary>
        internal string Detail { get; }

        internal bool HasHandlerResult => State == ConvaiUnityCliRouteState.HandlerReturned;

        /// <summary>The project side is ready to serve a client; anything left is client setup.</summary>
        internal bool IsUsable => State is ConvaiUnityCliRouteState.ClientNotConfigured
            or ConvaiUnityCliRouteState.ClientConfigUnreadable
            or ConvaiUnityCliRouteState.ClientWrongProject
            or ConvaiUnityCliRouteState.AwaitingHandlerResult
            or ConvaiUnityCliRouteState.HandlerReturned;

        internal string Label => State switch
        {
            ConvaiUnityCliRouteState.CliNotFound => "Unity CLI not found",
            ConvaiUnityCliRouteState.PipelineMissing => "Pipeline missing",
            ConvaiUnityCliRouteState.PipelineUnsupported => "Pipeline version unsupported",
            ConvaiUnityCliRouteState.Compiling => "Scripts compiling",
            ConvaiUnityCliRouteState.CommandsAbsent => "Convai commands absent",
            ConvaiUnityCliRouteState.ClientNotConfigured => "Client not configured",
            ConvaiUnityCliRouteState.ClientConfigUnreadable => "Client configuration unreadable",
            ConvaiUnityCliRouteState.ClientWrongProject => "Client on a different project",
            ConvaiUnityCliRouteState.AwaitingHandlerResult => "Waiting for a Convai result",
            ConvaiUnityCliRouteState.HandlerReturned => "Convai handler returned a result",
            _ => throw new ArgumentOutOfRangeException()
        };
    }

    /// <summary>Decides where the Unity CLI route stands. Only the CLI search and the command reflection touch the machine.</summary>
    internal static class ConvaiUnityCliProbe
    {
        /// <summary>Written when a handler returns to Pipeline, before its result is serialized or classified.</summary>
        internal const string LastHandlerResultSessionKey = "Convai.Pipeline.LastCommandUtc";

        private const string CommandsTypeName =
            "Convai.Editor.AI.Pipeline.ConvaiPipelineCommands, Convai.Editor.AI.Pipeline";

        internal const string CliCommandAttributeName = "Unity.Pipeline.Commands.CliCommandAttribute";
        // Unity's .NET profile predates File.GetUnixFileMode. X_OK asks the OS whether this user can execute the file.
        [DllImport("libc", EntryPoint = "access", CharSet = CharSet.Ansi)]
        private static extern int UnixAccess(string path, int mode);

        internal static ConvaiUnityCliRouteStatus Evaluate(
            bool cliFound,
            string pipelineVersion,
            bool compiling,
            int expectedCommandCount,
            int missingCommandCount,
            ConvaiClientConfigState claudeConfigState,
            ConvaiClientConfigState codexConfigState,
            string lastHandlerResultUtc,
            DateTime utcNow)
        {
            bool hasResult = DateTime.TryParse(
                lastHandlerResultUtc,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTime lastResult);

            // Keep observed Pipeline activity visible even when the CLI search misses the executable.
            if (!cliFound && !hasResult)
                return Status(
                    ConvaiUnityCliRouteState.CliNotFound,
                    "Unity CLI was not found on PATH or in the usual install folders. Install it, then click Recheck.");

            if (string.IsNullOrWhiteSpace(pipelineVersion))
                return Status(
                    ConvaiUnityCliRouteState.PipelineMissing,
                    $"Click Fix to add {ConvaiPipelineSupport.PackageId}. Installing it needs a Unity sign-in.");

            if (!ConvaiPipelineSupport.IsSupported(pipelineVersion))
                return Status(
                    ConvaiUnityCliRouteState.PipelineUnsupported,
                    $"Pipeline {pipelineVersion} is not supported. Supported versions are {ConvaiPipelineSupport.RangeLabel}. Click Fix to install {ConvaiPipelineSupport.PackageId}.");

            if (compiling)
                return Status(
                    ConvaiUnityCliRouteState.Compiling,
                    "Unity is compiling scripts. The compiled command declarations are checked when it finishes.");

            if (expectedCommandCount == 0)
                return Status(
                    ConvaiUnityCliRouteState.CommandsAbsent,
                    "The Convai tool catalog did not load, so the commands cannot be checked. Check the Console for compile errors.");

            if (missingCommandCount > 0)
                return Status(
                    ConvaiUnityCliRouteState.CommandsAbsent,
                    $"{missingCommandCount} of {expectedCommandCount} Convai command declarations are missing from the compiled Pipeline adapter. Check the Console for compile errors, then reimport the Convai SDK if they remain.");

            if (hasResult)
                return Status(
                    ConvaiUnityCliRouteState.HandlerReturned,
                    $"Last result {DescribeElapsed(utcNow - lastResult)}. A shell command or any client can produce this result. Verify the connection in each client.");

            string configured = NameClients(claudeConfigState, codexConfigState, ConvaiClientConfigState.UnityCliConfigured);
            string wrongProject = NameClients(claudeConfigState, codexConfigState, ConvaiClientConfigState.UnityCliWrongProject);

            // One client configured for this project is enough; an entry pinned elsewhere only matters without one.
            if (configured == null && wrongProject != null)
                return Status(
                    ConvaiUnityCliRouteState.ClientWrongProject,
                    $"The unity mcp entry for {wrongProject} is pinned to a different project. Run the setup command in the matching card below, then click Recheck.");

            if (configured != null)
                return Status(
                    ConvaiUnityCliRouteState.AwaitingHandlerResult,
                    $"{configured} is configured. The Editor is waiting for a Convai handler to return. Ask your client to run GetProjectStatus from its Convai tool group or call Convai_GetProjectStatus if listed individually.");

            return claudeConfigState == ConvaiClientConfigState.UnableToInspect &&
                   codexConfigState == ConvaiClientConfigState.UnableToInspect
                ? Status(
                    ConvaiUnityCliRouteState.ClientConfigUnreadable,
                    "Neither the Claude Code nor the Codex configuration could be read, so neither connection can be checked. See their MCP configuration rows.")
                : Status(
                    ConvaiUnityCliRouteState.ClientNotConfigured,
                    "Run the setup command in your client's card below, then click Recheck. See the Claude Code and Codex registration results below.");
        }

        private static string NameClients(ConvaiClientConfigState claude, ConvaiClientConfigState codex, ConvaiClientConfigState state) =>
            (claude == state, codex == state) switch
            {
                (true, true) => "Claude Code and Codex",
                (true, false) => "Claude Code",
                (false, true) => "Codex",
                _ => null
            };

        /// <summary>Also checks the usual install folders, since a GUI Editor may not inherit the shell's PATH.</summary>
        internal static string FindExecutable(string home, bool windows)
        {
            string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            // An install made while the Editor is open only reaches the stored Windows PATH.
            if (windows)
                path = string.Join(
                    Path.PathSeparator.ToString(),
                    path,
                    Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? string.Empty,
                    Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) ?? string.Empty);

            return FindExecutable(home, windows, path);
        }

        internal static string FindExecutable(string home, bool windows, string path)
        {
            var candidates = new List<string>();
            string name = windows ? "unity.exe" : "unity";
            foreach (string entry in path.Split(Path.PathSeparator))
            {
                // Windows PATH entries are often quoted; entries with other invalid characters are skipped.
                string directory = windows ? entry.Trim().Trim('"') : entry;
                try
                {
                    if (directory.Length > 0 && Path.IsPathRooted(directory))
                        candidates.Add(Path.Combine(directory, name));
                }
                catch (ArgumentException) { }
            }

            candidates.Add(Path.Combine(home, ".unity", "bin", name));
            if (!windows)
            {
                candidates.Add(Path.Combine(home, ".local/bin/unity"));
                candidates.Add("/opt/homebrew/bin/unity");
                candidates.Add("/usr/local/bin/unity");
            }

            return candidates.FirstOrDefault(candidate => File.Exists(candidate) && (windows || UnixAccess(candidate, 1) == 0));
        }

        internal static string[] GetDeclaredCommandNames() =>
            ReadCommandNames(Type.GetType(CommandsTypeName, throwOnError: false));

        /// <summary>
        ///     Reads <c>[CliCommand(group, name, ...)]</c> as MCP tool names. The attribute is matched by
        ///     name because this assembly must compile without Pipeline installed. Tests pass a stand-in's name.
        /// </summary>
        internal static string[] ReadCommandNames(Type commandsType, string attributeName = CliCommandAttributeName)
        {
            if (commandsType == null) return Array.Empty<string>();
            return commandsType
                .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .SelectMany(method => method.GetCustomAttributesData())
                .Where(attribute => attribute.AttributeType.FullName == attributeName &&
                                    attribute.ConstructorArguments.Count >= 2)
                .Select(attribute => $"{attribute.ConstructorArguments[0].Value}_{attribute.ConstructorArguments[1].Value}")
                .ToArray();
        }

        internal static int CountMissingCommands(IEnumerable<string> expected, IEnumerable<string> declared) =>
            expected.Except(declared, StringComparer.Ordinal).Count();

        /// <summary>The command a user runs themselves; the SDK never writes client configuration.</summary>
        internal static string BuildConfigureCommand(ConvaiAgentClient client, string executable, string projectRoot, bool windows, bool groupedTools = true)
        {
            if (string.IsNullOrEmpty(executable) || string.IsNullOrEmpty(projectRoot)) return null;
            string register = client == ConvaiAgentClient.Codex
                ? "codex mcp add unity"
                : "claude mcp add --scope user --transport stdio unity-editor-mcp";
            string toolGroups = groupedTools ? " --tool-groups" : string.Empty;
            return $"{register} -- {QuoteForShell(executable, windows)} mcp{toolGroups} --project-path {QuoteForShell(projectRoot, windows)}";
        }

        // Both clients receive the quoted executable as an argument. PowerShell needs no call operator here.
        private static string QuoteForShell(string value, bool windows)
        {
            if (!windows) return "'" + value.Replace("'", "'\\''") + "'";
            // PowerShell also treats typographic single quotes as string delimiters.
            return "'" + value.Replace("'", "''").Replace("‘", "'‘").Replace("’", "'’")
                .Replace("‚", "'‚").Replace("‛", "'‛") + "'";
        }

        internal static string DescribeElapsed(TimeSpan elapsed)
        {
            if (elapsed.TotalMinutes < 1d) return "just now";
            if (elapsed.TotalHours < 1d) return $"{(int)elapsed.TotalMinutes} min ago";
            if (elapsed.TotalDays < 1d) return $"{(int)elapsed.TotalHours} h ago";
            return $"{(int)elapsed.TotalDays} d ago";
        }

        private static ConvaiUnityCliRouteStatus Status(ConvaiUnityCliRouteState state, string detail) => new(state, detail);
    }
}
