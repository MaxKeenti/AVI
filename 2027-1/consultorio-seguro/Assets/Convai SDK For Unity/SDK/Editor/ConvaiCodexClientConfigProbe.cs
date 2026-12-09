using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Convai.Editor
{
    /// <summary>
    ///     Read-only check for a Codex registration of a <c>unity mcp</c> server in the user's
    ///     <c>config.toml</c> and the project's <c>.codex/config.toml</c>. Like the Claude probe it
    ///     reports configuration evidence only. Convai never writes either file, never executes a
    ///     configured command, and never logs raw configuration, secrets, or environment values.
    /// </summary>
    internal static class ConvaiCodexClientConfigProbe
    {
        internal const string UserLocation = "~/.codex/config.toml";
        internal const string ProjectLocation = ".codex/config.toml (project)";

        private const string ConfigFileName = "config.toml";
        private const string ServersTable = "mcp_servers";

        internal static ConvaiClientConfigStatus Inspect(string projectRoot)
        {
            string codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
            string userLocation = "$CODEX_HOME/" + ConfigFileName;
            if (string.IsNullOrWhiteSpace(codexHome))
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (string.IsNullOrWhiteSpace(home))
                    return Unreadable("Cannot determine the user's home directory, so Codex's MCP configuration cannot be read.");
                codexHome = Path.Combine(home, ".codex");
                userLocation = UserLocation;
            }

            if (!ConvaiUnityMcpRegistration.TryRead(Path.Combine(codexHome, ConfigFileName), out string userConfig, out string readError) ||
                !ConvaiUnityMcpRegistration.TryRead(Path.Combine(projectRoot, ".codex", ConfigFileName), out string projectConfig, out readError))
                return Unreadable(readError);

            return Evaluate(userConfig, projectConfig, projectRoot, userLocation);
        }

        /// <summary>
        ///     Merges the user and project files the way Codex layers them: a project value replaces the
        ///     user value at the same key. Servers with <c>enabled = false</c> are ignored.
        /// </summary>
        internal static ConvaiClientConfigStatus Evaluate(
            string userConfigToml,
            string projectConfigToml,
            string projectRoot,
            string userLocation = UserLocation)
        {
            var servers = new SortedDictionary<string, Server>(StringComparer.Ordinal);
            try
            {
                ReadServers(userConfigToml, userLocation, servers);
                ReadServers(projectConfigToml, ProjectLocation, servers);
            }
            catch (FormatException exception)
            {
                return Unreadable(
                    $"Codex MCP configuration could not be parsed {exception.Message} " +
                    $"Check the TOML syntax in {userLocation} and {ProjectLocation}.");
            }

            var enabled = servers.Where(server => server.Value.Enabled)
                .Select(server => (server.Key, server.Value.Location, server.Value.Command, server.Value.Arguments));
            return ConvaiUnityMcpRegistration.Select(enabled, projectRoot, "Codex",
                $"No Unity CLI MCP server registration found in {userLocation} or {ProjectLocation}.");
        }

        private static void ReadServers(string toml, string location, IDictionary<string, Server> servers)
        {
            if (string.IsNullOrWhiteSpace(toml)) return;
            foreach ((string[] path, object value) in TomlScanner.Scan(toml))
            {
                if (path.Length != 3 || path[0] != ServersTable) continue;
                if (!servers.TryGetValue(path[1], out Server server)) servers[path[1]] = server = new Server();
                switch (path[2])
                {
                    case "command":
                        server.Command = value as string;
                        server.Location = location;
                        break;
                    case "args":
                        server.Arguments = (value as List<object>)?.Select(item => item as string).ToArray();
                        server.Location = location;
                        break;
                    case "enabled":
                        server.Enabled = value is not false;
                        break;
                }
            }
        }

        private static ConvaiClientConfigStatus Unreadable(string detail) =>
            new(ConvaiClientConfigState.UnableToInspect, detail, null, null);

        private sealed class Server
        {
            internal string Command;
            internal IReadOnlyList<string> Arguments;
            internal bool Enabled = true;
            internal string Location;
        }

        /// <summary>
        ///     Reads the TOML this probe needs: tables, dotted keys, inline tables, single- and multi-line
        ///     arrays, and basic and literal strings, with booleans kept and other scalars skipped. Errors
        ///     name a line, never a value.
        /// </summary>
        private sealed class TomlScanner
        {
            private readonly List<(string[] Path, object Value)> _assignments = new();
            private readonly string _text;
            private int _position;

            private TomlScanner(string text) => _text = text.TrimStart('﻿');

            internal static List<(string[] Path, object Value)> Scan(string text)
            {
                var scanner = new TomlScanner(text);
                scanner.Run();
                return scanner._assignments;
            }

            private void Run()
            {
                string[] table = Array.Empty<string>();
                while (true)
                {
                    SkipTrivia(true);
                    if (_position >= _text.Length) return;
                    if (Peek() == '[')
                    {
                        // Array-of-tables sections never hold MCP servers, so their keys are skipped.
                        bool arrayTable = Peek(1) == '[';
                        _position += arrayTable ? 2 : 1;
                        string[] header = ReadKey();
                        Expect(']');
                        if (arrayTable) Expect(']');
                        table = arrayTable ? null : header;
                    }
                    else
                    {
                        string[] path = Join(table, ReadKey());
                        Expect('=');
                        Record(path, ReadValue(path));
                    }

                    SkipTrivia(false);
                    if (_position < _text.Length && Peek() is not ('\n' or '\r')) throw Error("expected a new line");
                }
            }

            private string[] ReadKey()
            {
                var parts = new List<string>();
                while (true)
                {
                    SkipTrivia(false);
                    if (Peek() is '"' or '\'')
                        parts.Add(ReadString());
                    else
                    {
                        int start = _position;
                        while (_position < _text.Length && (char.IsLetterOrDigit(_text[_position]) || _text[_position] is '_' or '-'))
                            _position++;
                        if (_position == start) throw Error("expected a key");
                        parts.Add(_text.Substring(start, _position - start));
                    }

                    SkipTrivia(false);
                    if (Peek() != '.') return parts.ToArray();
                    _position++;
                }
            }

            private object ReadValue(string[] path)
            {
                SkipTrivia(false);
                switch (Peek())
                {
                    case '"' or '\'':
                        return ReadString();
                    case '[':
                        return ReadArray();
                    case '{':
                        ReadInlineTable(path);
                        return null;
                }

                int start = _position;
                while (_position < _text.Length && _text[_position] is not (',' or ']' or '}' or '#' or '\n' or '\r'))
                    _position++;
                string scalar = _text.Substring(start, _position - start).Trim();
                if (scalar.Length == 0) throw Error("expected a value");
                return scalar switch
                {
                    "true" => true,
                    "false" => false,
                    _ => null
                };
            }

            private List<object> ReadArray()
            {
                _position++;
                var items = new List<object>();
                while (true)
                {
                    SkipTrivia(true);
                    if (Peek() == ']')
                    {
                        _position++;
                        return items;
                    }

                    items.Add(ReadValue(null));
                    SkipTrivia(true);
                    if (Peek() == ',') _position++;
                    else if (Peek() != ']') throw Error("unterminated array");
                }
            }

            private void ReadInlineTable(string[] path)
            {
                _position++;
                while (true)
                {
                    SkipTrivia(true);
                    if (Peek() == '}')
                    {
                        _position++;
                        return;
                    }

                    string[] key = Join(path, ReadKey());
                    Expect('=');
                    Record(key, ReadValue(key));
                    SkipTrivia(true);
                    if (Peek() == ',') _position++;
                    else if (Peek() != '}') throw Error("unterminated inline table");
                }
            }

            private string ReadString()
            {
                char quote = _text[_position];
                bool multiline = Peek(1) == quote && Peek(2) == quote;
                _position += multiline ? 3 : 1;
                if (multiline && Peek() == '\r') _position++;
                if (multiline && Peek() == '\n') _position++;

                var value = new StringBuilder();
                while (true)
                {
                    if (_position >= _text.Length) throw Error("unterminated string");
                    char c = _text[_position];
                    if (c == quote && (!multiline || (Peek(1) == quote && Peek(2) == quote)))
                    {
                        _position += multiline ? 3 : 1;
                        return value.ToString();
                    }

                    if (!multiline && c is '\n' or '\r') throw Error("unterminated string");
                    _position++;
                    if (c == '\\' && quote == '"') value.Append(ReadEscape(multiline));
                    else value.Append(c);
                }
            }

            private string ReadEscape(bool multiline)
            {
                char c = Peek();
                _position++;
                switch (c)
                {
                    case 'b': return "\b";
                    case 't': return "\t";
                    case 'n': return "\n";
                    case 'f': return "\f";
                    case 'r': return "\r";
                    case 'e': return "\u001b";
                    case '"': return "\"";
                    case '\\': return "\\";
                    case 'u': return ReadCodePoint(4);
                    case 'U': return ReadCodePoint(8);
                }

                // A line-ending backslash in a multi-line string trims the following whitespace.
                if (multiline && char.IsWhiteSpace(c))
                {
                    while (_position < _text.Length && char.IsWhiteSpace(_text[_position])) _position++;
                    return string.Empty;
                }

                throw Error("invalid escape");
            }

            private string ReadCodePoint(int digits)
            {
                if (_position + digits > _text.Length ||
                    !int.TryParse(_text.Substring(_position, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int code) ||
                    code < 0 || code > 0x10FFFF || code is >= 0xD800 and <= 0xDFFF)
                    throw Error("invalid escape");
                _position += digits;
                return char.ConvertFromUtf32(code);
            }

            private void SkipTrivia(bool newlines)
            {
                while (_position < _text.Length)
                {
                    char c = _text[_position];
                    if (c == '#')
                        while (_position < _text.Length && _text[_position] != '\n') _position++;
                    else if (c is ' ' or '\t' || (newlines && c is '\n' or '\r'))
                        _position++;
                    else
                        return;
                }
            }

            private void Expect(char expected)
            {
                SkipTrivia(false);
                if (Peek() != expected) throw Error($"expected '{expected}'");
                _position++;
            }

            private void Record(string[] path, object value)
            {
                if (path != null && value != null) _assignments.Add((path, value));
            }

            private static string[] Join(string[] prefix, string[] key) => prefix?.Concat(key).ToArray();

            private char Peek(int offset = 0) =>
                _position + offset < _text.Length ? _text[_position + offset] : '\0';

            private FormatException Error(string problem)
            {
                int line = 1;
                for (int index = 0; index < Math.Min(_position, _text.Length); index++)
                    if (_text[index] == '\n') line++;
                return new FormatException($"at line {line} ({problem}).");
            }
        }
    }
}
