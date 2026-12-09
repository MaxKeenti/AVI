using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Convai.Editor
{
    /// <summary>Where a Claude MCP server entry was registered. Lower values win on the same name.</summary>
    internal enum ConvaiClaudeConfigScope
    {
        /// <summary><c>~/.claude.json</c> → <c>projects[&lt;project path&gt;].mcpServers</c>.</summary>
        ProjectLocal,

        /// <summary><c>&lt;project&gt;/.mcp.json</c> → <c>mcpServers</c>.</summary>
        ProjectShared,

        /// <summary><c>~/.claude.json</c> → top-level <c>mcpServers</c>.</summary>
        User
    }

    /// <summary>
    ///     Read-only check for a Claude registration of a <c>unity mcp</c> server, the one host of the
    ///     Convai tools. It reports configuration evidence only: a detected entry does not mean Claude is
    ///     connected or that the tools are usable. Convai never writes <c>~/.claude.json</c> or
    ///     <c>.mcp.json</c>, never executes a configured command, and never logs raw configuration,
    ///     secrets, or environment values.
    /// </summary>
    internal static class ConvaiClaudeClientConfigProbe
    {
        internal const string UserConfigFileName = ".claude.json";
        internal const string ProjectSharedConfigFileName = ".mcp.json";

        internal static ConvaiClientConfigStatus Inspect(string projectRoot)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(home))
                return new ConvaiClientConfigStatus(
                    ConvaiClientConfigState.UnableToInspect,
                    "Cannot determine the user's home directory, so Claude's MCP configuration cannot be read.",
                    null,
                    null);

            string userConfigPath = Path.Combine(home, UserConfigFileName);
            string projectConfigPath = Path.Combine(projectRoot, ProjectSharedConfigFileName);

            if (!ConvaiUnityMcpRegistration.TryRead(userConfigPath, out string userConfig, out string readError) ||
                !ConvaiUnityMcpRegistration.TryRead(projectConfigPath, out string projectConfig, out readError))
                return new ConvaiClientConfigStatus(ConvaiClientConfigState.UnableToInspect, readError, null, null);

            return Evaluate(userConfig, projectConfig, projectRoot);
        }

        /// <summary>
        ///     Resolves all three locations into one effective server set and looks for a
        ///     <c>unity mcp</c> entry. Same-name entries follow local &gt; project &gt; user
        ///     precedence, so an overridden lower-scope entry is never reported as effective.
        /// </summary>
        internal static ConvaiClientConfigStatus Evaluate(
            string userConfigJson,
            string projectConfigJson,
            string projectRoot)
        {
            var effective = new Dictionary<string, (ConvaiClaudeConfigScope Scope, JObject Entry)>(StringComparer.Ordinal);
            try
            {
                JObject user = Parse(userConfigJson);
                JObject project = Parse(projectConfigJson);

                Merge(effective, ReadServers(user?["mcpServers"]), ConvaiClaudeConfigScope.User);
                Merge(effective, ReadServers(project?["mcpServers"]), ConvaiClaudeConfigScope.ProjectShared);
                JObject local = FindProjectSection(user, projectRoot);
                Merge(effective, ReadServers(local?["mcpServers"]), ConvaiClaudeConfigScope.ProjectLocal);
                if (local?["disabledMcpServers"] is JArray disabled)
                    foreach (JToken name in disabled)
                        if (name.Type == JTokenType.String) effective.Remove(name.Value<string>());
            }
            catch (JsonException exception)
            {
                return new ConvaiClientConfigStatus(
                    ConvaiClientConfigState.UnableToInspect,
                    $"Claude MCP configuration could not be parsed{DescribeParseLocation(exception)}. " +
                    $"Check the JSON syntax in ~/{UserConfigFileName} and {ProjectSharedConfigFileName}.",
                    null,
                    null);
            }

            var servers = effective.Where(server => server.Value.Entry["type"] is not JToken type ||
                                                    type.Type == JTokenType.String && type.Value<string>() == "stdio")
                .OrderBy(server => server.Value.Scope)
                .ThenBy(server => server.Key, StringComparer.Ordinal)
                .Select(server => (server.Key, Describe(server.Value.Scope), ReadCommand(server.Value.Entry),
                    ReadArguments(server.Value.Entry["args"])));
            return ConvaiUnityMcpRegistration.Select(servers, projectRoot, "Claude",
                "No Unity CLI MCP server registration found in the user, project-local, or project-shared Claude configuration.");
        }

        internal static string Describe(ConvaiClaudeConfigScope scope) => scope switch
        {
            ConvaiClaudeConfigScope.ProjectLocal => $"~/{UserConfigFileName} (this project)",
            ConvaiClaudeConfigScope.ProjectShared => $"{ProjectSharedConfigFileName} (project-shared)",
            ConvaiClaudeConfigScope.User => $"~/{UserConfigFileName} (user scope)",
            _ => scope.ToString()
        };

        private static JObject Parse(string json) =>
            string.IsNullOrWhiteSpace(json) ? null : JObject.Parse(json);

        /// <summary>Finds this project's section by path, tolerating separator and trailing-slash differences.</summary>
        private static JObject FindProjectSection(JObject userConfig, string projectRoot)
        {
            if (userConfig?["projects"] is not JObject projects || string.IsNullOrWhiteSpace(projectRoot)) return null;
            foreach (KeyValuePair<string, JToken> project in projects)
                if (ConvaiUnityMcpRegistration.IsSameProjectPath(project.Key, projectRoot, ConvaiSkillSourceResolver.PathComparison))
                    return project.Value as JObject;
            return null;
        }

        private static IEnumerable<KeyValuePair<string, JObject>> ReadServers(JToken servers)
        {
            if (servers is not JObject map) yield break;
            foreach (KeyValuePair<string, JToken> entry in map)
                if (entry.Value is JObject definition)
                    yield return new KeyValuePair<string, JObject>(entry.Key, definition);
        }

        private static void Merge(
            IDictionary<string, (ConvaiClaudeConfigScope Scope, JObject Entry)> effective,
            IEnumerable<KeyValuePair<string, JObject>> servers,
            ConvaiClaudeConfigScope scope)
        {
            foreach (KeyValuePair<string, JObject> server in servers)
                effective[server.Key] = (scope, server.Value);
        }

        /// <summary>
        ///     Reads <c>command</c> only when it really is a string. A malformed definition — an
        ///     array or object where a string belongs — must not throw: one unrelated server's bad
        ///     entry would otherwise escape <see cref="Evaluate" /> and interrupt the setup UI's
        ///     status refresh, hiding a perfectly valid Unity registration. Non-string values are
        ///     skipped, just like registrations containing a non-string argument.
        /// </summary>
        private static string ReadCommand(JObject entry) =>
            entry?["command"] is { Type: JTokenType.String } command ? command.Value<string>() : null;

        /// <summary>
        ///     Newtonsoft's parse message quotes the offending token, which can be a configuration
        ///     value, so only the location is reported. <see cref="JsonReaderException.Path" /> is
        ///     left out for the same reason: it names configuration keys.
        /// </summary>
        private static string DescribeParseLocation(JsonException exception) =>
            exception is JsonReaderException reader && reader.LineNumber > 0
                ? $" at line {reader.LineNumber}, position {reader.LinePosition}"
                : string.Empty;

        private static IReadOnlyList<string> ReadArguments(JToken args) =>
            args is JArray array
                ? array.Select(value => value.Type == JTokenType.String ? value.Value<string>() : null).ToArray()
                : Array.Empty<string>();
    }
}
