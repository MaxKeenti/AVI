using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Convai.Editor;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.AI
{
    /// <summary>Request declarations are the input contract, including when Pipeline is not installed.</summary>
    public sealed class ConvaiMcpInputContractTests
    {
        public static string PackageRoot => Convai.Editor.ConvaiSdkLocation.SdkRoot;

        public static IEnumerable<Type> RequestTypes => Directory
            .EnumerateFiles(Path.Combine(PackageRoot, "SDK"), "*.asmdef", SearchOption.AllDirectories)
            .Select(path => (string)JObject.Parse(File.ReadAllText(path))["name"])
            .Where(name => name.StartsWith("Convai.", StringComparison.Ordinal) && name.EndsWith(".AI", StringComparison.Ordinal))
            .SelectMany(name => Assembly.Load(name).GetTypes())
            .Where(type => type.GetCustomAttribute<ConvaiMcpToolAttribute>() != null)
            .OrderBy(type => type.GetCustomAttribute<ConvaiMcpToolAttribute>().Id, StringComparer.Ordinal);

        [Test]
        public void RequestsMatchCatalogDocumentationAndPublishedVersion()
        {
            const string reference = "AgentSkills/convai-unity-sdk/resources/foundation-tools.md";
            const string manifestPath = "AgentSkills/convai-unity-sdk/skill-manifest.json";
            Type[] requests = RequestTypes.ToArray();
            string[] ids = requests.Select(type => type.GetCustomAttribute<ConvaiMcpToolAttribute>().Id)
                .Append("Convai.GetProjectStatus").ToArray();
            string documentation = File.ReadAllText(Path.Combine(PackageRoot, reference));
            JObject manifest = JObject.Parse(File.ReadAllText(Path.Combine(PackageRoot, manifestPath)));
            int version = JObject.FromObject(Convai.Editor.AI.ConvaiMcpTools.GetProjectStatus())["data"]
                .Value<int>("toolContractVersion");
            string[] expected = ContractRows();
            string[] actual = DocumentationRows(documentation);

            Assert.That(ids.Distinct().Count(), Is.EqualTo(ids.Length), "Request tool IDs must be unique.");
            Assert.That(ConvaiMcpToolCatalog.All, Is.EquivalentTo(ids),
                "Edit SDK/Editor/ConvaiMcpToolCatalog.cs to match the [ConvaiMcpTool] request declarations. " +
                $"In the catalog only: {string.Join(", ", ConvaiMcpToolCatalog.All.Except(ids))}. " +
                $"Declared only: {string.Join(", ", ids.Except(ConvaiMcpToolCatalog.All))}. " +
                "A request is found only in an SDK assembly named Convai.*.AI.");
            Assert.That(actual, Is.EquivalentTo(expected),
                $"Edit {reference}: each row must match the request's name, wire type, default, required flag, choices and numeric limits.\n" +
                $"Rows the requests need:\n{string.Join("\n", expected.Except(actual))}\n" +
                $"Rows to remove or correct:\n{string.Join("\n", actual.Except(expected))}");
            JObject versions = (JObject)manifest["toolContracts"];
            Assert.That(versions, Is.Not.Null, $"Edit {manifestPath}: record the accepted contract version, skill version and input digest.");
            Assert.That(versions.Properties().Select(entry => int.Parse(entry.Name, CultureInfo.InvariantCulture)).Max(),
                Is.EqualTo(version), $"Edit SDK/Editor/AI/ConvaiMcpTools.cs and {manifestPath} together for an accepted contract change.");
            JToken accepted = versions[version.ToString(CultureInfo.InvariantCulture)];
            Assert.That(accepted, Is.Not.Null, $"Edit {manifestPath}: missing the accepted contract {version}.");
            Assert.That(accepted.Value<string>("inputSha256"), Is.EqualTo(InputFingerprint()),
                $"Input contract changed. Review the request declaration and SDK/Editor/ConvaiMcpToolCatalog.cs; update {reference}, " +
                $"SDK/Editor/AI/ConvaiMcpTools.cs, CHANGELOG.md and {manifestPath} for an accepted surface change. " +
                "Retain accepted toolContracts entries; add the new version, an advanced skill version and the reviewed digest. " +
                "A correction to declared metadata that changes nothing a tool accepts keeps the version and replaces its digest.");
            Assert.That(manifest.Value<string>("version"), Is.EqualTo(accepted.Value<string>("skillVersion")),
                $"Edit {manifestPath}: the published skill version must match the accepted tool contract.");
            // Each contract ships under its own skill version, so a mirrored skill shows that it moved.
            // Why each version was raised: 7 added multi-character setup, simulation, readiness and
            // event-driven state waits; 8 group conversation authoring; 10 character memory settings and
            // memory status in conversation diagnosis; 11 the Scene Auto Tagger tools; 12 moved the tools to
            // Unity CLI MCP, where failures are real errors, and added pipelineVersion to status; 13 removed
            // Convai.BootstrapScene in favour of Convai.SetupConversationScene; 14 lists modules in display
            // order, counts only warnings and errors in findingCount, and DiagnoseActions reports the Actions
            // setup report's finding ids as issue codes; 15 added previewed runtime text submission without
            // exposing conversation text; 16 unified feature authoring success and failure payloads.
            Version Skill(JProperty entry) => Version.Parse(entry.Value.Value<string>("skillVersion"));
            Assert.That(versions.Properties()
                    .Where(entry => int.Parse(entry.Name, CultureInfo.InvariantCulture) < version)
                    .All(entry => Skill(entry) < Version.Parse(accepted.Value<string>("skillVersion"))), Is.True,
                $"Edit {manifestPath}: a new tool contract also advances the skill version.");
            AssertVersion(documentation, @"Contract version: (\d+)", version, reference);

        }

        // Shared with the optional Pipeline tests. No Pipeline type or dependency belongs here.
        public static PropertyInfo[] Parameters(Type type) => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanRead && property.CanWrite &&
                               property.GetCustomAttribute<ConvaiMcpParameterAttribute>()?.Excluded != true)
            .OrderBy(WireName, StringComparer.Ordinal).ToArray();

        public static string WireName(PropertyInfo property) =>
            char.ToLowerInvariant(property.Name[0]) + property.Name.Substring(1);

        public static Type ElementType(Type type) => type.IsArray ? type.GetElementType() :
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : null;

        public static string WireType(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            Type element = ElementType(type);
            if (element != null) return WireType(element) + "[]";
            if (type == typeof(string) || type == typeof(long) || type.IsEnum) return "string";
            if (type == typeof(bool)) return "boolean";
            if (type == typeof(int)) return "integer";
            if (type == typeof(float) || type == typeof(double)) return "number";
            return "object";
        }

        public static string[] Choices(PropertyInfo property)
        {
            ConvaiMcpParameterAttribute metadata = property.GetCustomAttribute<ConvaiMcpParameterAttribute>();
            Type type = ElementType(property.PropertyType) ?? Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            Type choices = metadata?.ChoiceType ?? type;
            return metadata?.Choices ?? (choices.IsEnum ? Enum.GetNames(choices) : Array.Empty<string>());
        }

        public static string DefaultText(object value)
        {
            if (value == null) return "null";
            if (value is string text) return JsonConvert.SerializeObject(text);
            if (value is Enum) return value.ToString();
            if (value is bool flag) return flag ? "true" : "false";
            if (value is IFormattable number) return number.ToString(null, CultureInfo.InvariantCulture);
            return JsonConvert.SerializeObject(value, Formatting.None);
        }

        public static string[] ContractRows()
        {
            var rows = new List<string> { "| Convai.GetProjectStatus | (none) | - | - | - | - | - |" };
            foreach (Type request in RequestTypes)
            {
                ConvaiMcpToolAttribute tool = request.GetCustomAttribute<ConvaiMcpToolAttribute>();
                AddRows(rows, tool.Id, request, "");
                if (tool.ClientTimeoutSeconds > 0)
                    rows.Add($"| {tool.Id} | timeout | number | {DefaultText(tool.ClientTimeoutSeconds)} | no | - | - |");
            }
            return rows.OrderBy(row => row, StringComparer.Ordinal).ToArray();
        }

        public static string InputFingerprint()
        {
            using SHA256 hash = SHA256.Create();
            return string.Concat(hash.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", ContractRows())))
                .Select(value => value.ToString("x2", CultureInfo.InvariantCulture)));
        }

        public static string[] DocumentationRows(string contents)
        {
            Match block = Regex.Match(contents, @"<!-- MCP INPUT CONTRACT -->\s*([\s\S]*?)<!-- END MCP INPUT CONTRACT -->");
            return block.Groups[1].Value.Split('\n').Select(line => line.Trim())
                .Where(line => line.StartsWith("| Convai.", StringComparison.Ordinal)).ToArray();
        }

        private static void AddRows(List<string> rows, string tool, Type type, string prefix)
        {
            object defaults = Activator.CreateInstance(type);
            foreach (PropertyInfo property in Parameters(type))
            {
                var metadata = property.GetCustomAttribute<ConvaiMcpParameterAttribute>();
                string name = prefix + WireName(property);
                string choices = string.Join(", ", Choices(property));
                var limits = new List<string>();
                if (metadata != null && !double.IsNaN(metadata.Minimum)) limits.Add("min " + DefaultText(metadata.Minimum));
                if (metadata != null && !double.IsNaN(metadata.Maximum)) limits.Add("max " + DefaultText(metadata.Maximum));
                rows.Add($"| {tool} | {name} | {WireType(property.PropertyType)} | {DefaultText(property.GetValue(defaults))} | " +
                         $"{(metadata?.Required == true ? "yes" : "no")} | {(choices.Length == 0 ? "-" : choices)} | " +
                         $"{(limits.Count == 0 ? "-" : string.Join(", ", limits))} |");
                Type element = ElementType(property.PropertyType);
                Type nested = element ?? property.PropertyType;
                if (WireType(nested) == "object" && nested != typeof(Dictionary<string, string>))
                    AddRows(rows, tool, nested, name + (element == null ? "." : "[]."));
            }
        }

        private static void AssertVersion(string contents, string pattern, int version, string path) =>
            Assert.That(Regex.Match(contents, pattern).Groups[1].Value, Is.EqualTo(version.ToString(CultureInfo.InvariantCulture)),
                $"Edit {path} to name the published tool contract version.");
    }
}
