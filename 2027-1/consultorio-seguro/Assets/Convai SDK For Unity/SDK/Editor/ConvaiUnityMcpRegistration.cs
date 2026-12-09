using System;
using System.Collections.Generic;
using System.IO;

namespace Convai.Editor
{
    /// <summary>What a client's MCP configuration says about the Unity CLI route. Shared by the Claude and Codex probes.</summary>
    internal enum ConvaiClientConfigState
    {
        NotConfigured,

        /// <summary>A configuration file exists but could not be read or parsed.</summary>
        UnableToInspect,

        /// <summary>A <c>unity mcp</c> entry can serve this project. This is configuration evidence, not a connection.</summary>
        UnityCliConfigured,

        /// <summary>Every <c>unity mcp</c> entry is pinned to a different project with <c>--project-path</c>.</summary>
        UnityCliWrongProject
    }

    internal readonly struct ConvaiClientConfigStatus
    {
        internal ConvaiClientConfigStatus(
            ConvaiClientConfigState state,
            string detail,
            string location,
            string serverName)
        {
            State = state;
            Detail = detail;
            Location = location;
            ServerName = serverName;
        }

        internal ConvaiClientConfigState State { get; }
        internal string Detail { get; }

        /// <summary>The configuration file holding the reported entry, for display. Null when no entry was found.</summary>
        internal string Location { get; }

        internal string ServerName { get; }
    }

    internal static class ConvaiUnityMcpRegistration
    {
        internal static bool TryRead(string path, out string content, out string error)
        {
            content = null;
            error = string.Empty;
            if (!File.Exists(path)) return true;
            try
            {
                content = File.ReadAllText(path);
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The message names the file, never its contents.
                error = $"'{ConvaiSkillSourceResolver.Normalize(path)}' could not be read.";
                return false;
            }
        }

        internal static ConvaiClientConfigStatus Select(
            IEnumerable<(string Name, string Location, string Command, IReadOnlyList<string> Arguments)> servers,
            string projectRoot,
            string client,
            string missingDetail)
        {
            var result = new ConvaiClientConfigStatus(ConvaiClientConfigState.NotConfigured, missingDetail, null, null);
            foreach (var server in servers)
            {
                ConvaiClientConfigState state = Classify(server.Command, server.Arguments, projectRoot);
                if (state == ConvaiClientConfigState.UnityCliConfigured)
                    return new ConvaiClientConfigStatus(state,
                        $"Unity CLI MCP server '{server.Name}' is registered in {server.Location}. " +
                        $"Configuration evidence only; it does not prove {client} is connected or that the tools are usable.",
                        server.Location, server.Name);

                if (state == ConvaiClientConfigState.UnityCliWrongProject && result.State == ConvaiClientConfigState.NotConfigured)
                    result = new ConvaiClientConfigStatus(state,
                        $"Unity CLI MCP server '{server.Name}' in {server.Location} is pinned to a different project.",
                        server.Location, server.Name);
            }
            return result;
        }

        private static ConvaiClientConfigState Classify(string command, IReadOnlyList<string> arguments, string projectRoot)
        {
            const ConvaiClientConfigState invalid = ConvaiClientConfigState.NotConfigured;
            if (string.IsNullOrWhiteSpace(command) || command.IndexOf('\0') >= 0 || arguments == null) return invalid;
            string executable = command.Trim().Trim('"').Replace('\\', '/');
            string name = executable.Substring(executable.LastIndexOf('/') + 1);
            StringComparison comparison = ConvaiSkillSourceResolver.PathComparison;
            if (!string.Equals(name, "unity", comparison) && !string.Equals(name, "unity.exe", comparison)) return invalid;

            bool mcp = false;
            string pin = null;
            for (int i = 0; i < arguments.Count; i++)
            {
                string token = arguments[i];
                if (token == "mcp" && !mcp)
                {
                    mcp = true;
                    continue;
                }
                if (string.IsNullOrEmpty(token)) return invalid;
                int equals = token.IndexOf('=');
                string option = equals < 0 ? token : token.Substring(0, equals);
                switch (option)
                {
                    case "--cli-tools": case "--tool-groups":
                        if (!mcp || equals >= 0) return invalid;
                        continue;
                    case "--quiet": case "--verbose": case "--json": case "--no-banner": case "--no-header":
                    case "--no-pager": case "--non-interactive": case "--no-color": case "--proxy-disable":
                    case "--log-proxy": case "--no-log-proxy":
                        if (equals >= 0) return invalid;
                        continue;
                    case "--project-path": case "--runtime": case "--runtime-path": case "--port": case "--pid":
                    case "--instance": case "--tools": case "--exclude-tools": case "--exclude-annotations":
                    case "--exclude-tool-groups":
                        if (!mcp) return invalid;
                        break;
                    case "--format": case "--color": case "--proxy":
                        break;
                    default:
                        return invalid;
                }
                string value;
                if (equals >= 0)
                    value = token.Substring(equals + 1);
                else
                {
                    if (++i == arguments.Count) return invalid;
                    value = arguments[i];
                }
                if (string.IsNullOrWhiteSpace(value) || value.StartsWith("-", StringComparison.Ordinal) || value.IndexOf('\0') >= 0)
                    return invalid;
                if (option == "--project-path")
                {
                    if (pin != null) return invalid;
                    pin = value;
                }
            }

            if (!mcp) return invalid;
            if (pin == null) return ConvaiClientConfigState.UnityCliConfigured;
            try
            {
                string path = Normalize(pin);
                if (string.IsNullOrWhiteSpace(path)) return invalid;
                path = Path.GetFullPath(Path.Combine(projectRoot, path));
                return IsSameProjectPath(path, Path.GetFullPath(projectRoot), comparison)
                    ? ConvaiClientConfigState.UnityCliConfigured
                    : ConvaiClientConfigState.UnityCliWrongProject;
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException or System.Security.SecurityException)
            {
                return invalid;
            }
        }

        internal static bool IsSameProjectPath(string left, string right, StringComparison comparison) =>
            string.Equals(Normalize(left).TrimEnd('/'), Normalize(right).TrimEnd('/'), comparison);

        private static string Normalize(string value)
        {
            string path = value.Trim().Trim('"').Replace('\\', '/');
            if (path.StartsWith("~/", StringComparison.Ordinal))
                path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).Replace('\\', '/') + path.Substring(1);
            string prefix = path.StartsWith("//", StringComparison.Ordinal) ? "//" : string.Empty;
            string body = path.Substring(prefix.Length);
            while (body.Contains("//", StringComparison.Ordinal)) body = body.Replace("//", "/");
            return prefix + body;
        }
    }
}
