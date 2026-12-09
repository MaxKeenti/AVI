using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Convai.Editor;
using Convai.Editor.AI.Pipeline;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Pipeline.Commands;
using Contract = Convai.Tests.EditMode.AI.ConvaiMcpInputContractTests;

namespace Convai.Tests.EditMode.AI.Pipeline
{
    public sealed class ConvaiPipelineInputContractTests
    {
        private static IEnumerable<Type> Requests => Contract.RequestTypes;

        [TestCaseSource(nameof(Requests))]
        public void CommandAndNestedArgumentsMatchTheirRequest(Type request)
        {
            ConvaiMcpToolAttribute tool = request.GetCustomAttribute<ConvaiMcpToolAttribute>();
            MethodInfo command = typeof(ConvaiPipelineCommands).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
                .Single(method => "Convai." + method.GetCustomAttribute<CliCommandAttribute>()?.Name == tool.Id);
            string sourcePath = Directory.EnumerateFiles(Path.Combine(Contract.PackageRoot, "SDK/Editor/AI/Pipeline"),
                    "ConvaiPipelineCommands.*.cs")
                .Single(path => File.ReadAllText(path).Contains($"[CliCommand(\"Convai\", \"{command.Name}\""));
            string location = Path.GetRelativePath(Contract.PackageRoot, sourcePath);
            ParameterInfo[] parameters = command.GetParameters();
            ParameterInfo[] timeouts = parameters.Where(parameter => parameter.Name == "timeout").ToArray();
            Assert.That(timeouts.Length, Is.EqualTo(tool.ClientTimeoutSeconds > 0 ? 1 : 0), location + ": client timeout declaration");
            if (timeouts.Length == 1)
            {
                Assert.That(timeouts[0].ParameterType, Is.EqualTo(typeof(double)), location);
                Assert.That(timeouts[0].DefaultValue, Is.EqualTo(tool.ClientTimeoutSeconds), location);
                Assert.That(timeouts[0].GetCustomAttribute<CliArgAttribute>().Required, Is.False, location);
            }

            var arguments = parameters.Where(parameter => parameter.Name != "timeout").ToDictionary(parameter => parameter.Name);
            Assert.That(arguments.Keys, Is.EquivalentTo(Contract.Parameters(request).Select(Contract.WireName)),
                $"Edit {location}: command arguments must match {request.Name}.");
            object defaults = Activator.CreateInstance(request);
            foreach (PropertyInfo property in Contract.Parameters(request))
            {
                ParameterInfo parameter = arguments[Contract.WireName(property)];
                Assert.That(parameter.DefaultValue, Is.Null.Or.EqualTo(DBNull.Value), location);
                AssertArgument(property, parameter.ParameterType, parameter.GetCustomAttribute<CliArgAttribute>(),
                    property.GetValue(defaults), location + ": " + tool.Id + "." + parameter.Name);
            }

            // The static CLI signature must forward every value. This also rejects a stale generic
            // request type, omitted argument, duplicate name, renamed source or constant in the bag.
            string body = Regex.Match(File.ReadAllText(sourcePath),
                "\\[CliCommand\\(\"Convai\", \"" + command.Name + "\"[\\s\\S]*?(?=\\[CliCommand|\\z)").Value;
            Match binding = Regex.Match(body, @"ConvaiPipelineRequest[.]Create<(\w+)>\(\s*new\s*\{([^}]*)\}");
            Assert.That(binding.Success, Is.True, location + ": use the shared request binder inside the result wrapper.");
            Assert.That(binding.Groups[1].Value, Is.EqualTo(request.Name), location);
            Assert.That(binding.Groups[2].Value.Split(',').Select(name => name.Trim()),
                Is.EquivalentTo(arguments.Keys), location + ": forward every command argument exactly once by name.");
        }

        private static void AssertArgument(PropertyInfo property, Type input, CliArgAttribute argument, object defaultValue, string path)
        {
            Assert.That(argument, Is.Not.Null, path);
            var metadata = property.GetCustomAttribute<ConvaiMcpParameterAttribute>();
            Assert.That(argument.Name, Is.EqualTo(Contract.WireName(property)), path);
            Assert.That(argument.Required, Is.EqualTo(metadata?.Required == true), path + ": required flag differs from the request.");
            Assert.That(argument.DefaultValue, Is.Null, path + ": CLI omission must preserve the request initializer.");
            Type inputValue = Nullable.GetUnderlyingType(input) ?? input;
            Type inputElement = Contract.ElementType(inputValue);
            Type requestElement = Contract.ElementType(property.PropertyType);
            Type requestValue = requestElement ?? Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            Type scalar = inputElement ?? inputValue;
            string actualType = scalar == typeof(long) ? "integer" : Contract.WireType(scalar);
            if (inputElement != null) actualType += "[]";
            Assert.That(actualType, Is.EqualTo(Contract.WireType(property.PropertyType)), path + ": wire type differs from the request.");
            string[] choices = scalar.IsEnum ? Enum.GetNames(scalar) : Array.Empty<string>();
            Assert.That(choices, Is.EqualTo(Contract.Choices(property)), path + ": accepted choices differ from the request.");

            Match declaredDefault = Regex.Match(argument.Description, @"Default: (.*?)(?:[.](?=\s|$))");
            if (declaredDefault.Success)
            {
                string expected = defaultValue is string text ? text : Contract.DefaultText(defaultValue);
                Assert.That(declaredDefault.Groups[1].Value, Is.EqualTo(expected), path + ": described default differs from the request.");
            }
            AssertLimit("Minimum", metadata?.Minimum ?? double.NaN, argument.Description, path);
            AssertLimit("Maximum", metadata?.Maximum ?? double.NaN, argument.Description, path);

            if (Contract.WireType(requestValue) != "object") return;
            if (requestValue == typeof(Dictionary<string, string>))
            {
                Assert.That(scalar, Is.EqualTo(typeof(JObject)), path);
                return;
            }
            Assert.That(typeof(IStructuredCommandInput).IsAssignableFrom(scalar), Is.True, path);
            PropertyInfo[] inputs = scalar.GetProperties();
            Assert.That(inputs.Select(member => member.GetCustomAttribute<CliArgAttribute>()?.Name),
                Is.EquivalentTo(Contract.Parameters(requestValue).Select(Contract.WireName)), path + ": nested argument list");
            object nestedDefaults = Activator.CreateInstance(requestValue);
            object inputDefaults = Activator.CreateInstance(scalar);
            foreach (PropertyInfo nested in Contract.Parameters(requestValue))
            {
                PropertyInfo member = inputs.Single(candidate => candidate.GetCustomAttribute<CliArgAttribute>()?.Name == Contract.WireName(nested));
                Assert.That(string.Equals(member.Name, nested.Name, StringComparison.OrdinalIgnoreCase), Is.True,
                    path + ": the binder uses CLR property names, so they must match the request.");
                Assert.That(member.GetValue(inputDefaults), Is.Null,
                    path + "." + Contract.WireName(nested) + ": an omitted nested argument must retain the request initializer.");
                Assert.That(member.GetCustomAttribute<JsonPropertyAttribute>()?.PropertyName,
                    Is.EqualTo(Contract.WireName(nested)), path + ": nested JSON name");
                AssertArgument(nested, member.PropertyType, member.GetCustomAttribute<CliArgAttribute>(),
                    nested.GetValue(nestedDefaults), path + "." + Contract.WireName(nested));
            }
        }

        private static void AssertLimit(string label, double expected, string description, string path)
        {
            Match limit = Regex.Match(description, label + @": (-?\d+(?:[.]\d+)?)(?=[.](?:\s|$))");
            Assert.That(limit.Success, Is.EqualTo(!double.IsNaN(expected)), path + ": " + label);
            if (limit.Success)
                Assert.That(limit.Groups[1].Value, Is.EqualTo(Contract.DefaultText(expected)), path + ": " + label);
        }
    }
}
