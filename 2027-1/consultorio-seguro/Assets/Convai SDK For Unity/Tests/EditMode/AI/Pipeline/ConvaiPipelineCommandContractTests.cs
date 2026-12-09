using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Convai.Editor.AI;
using Convai.Editor.AI.Pipeline;
using Convai.Modules.Narrative.Editor.AI;
using NUnit.Framework;
using Unity.Pipeline.Commands;

namespace Convai.Tests.EditMode.AI.Pipeline
{
    /// <summary>Checks what Unity Pipeline requires of every Convai command and its nested inputs.</summary>
    public sealed class ConvaiPipelineCommandContractTests
    {
        private static readonly MethodInfo[] CommandMethods = typeof(ConvaiPipelineCommands)
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(method => method.GetCustomAttribute<CliCommandAttribute>() != null)
            .ToArray();

        private static IEnumerable<string> ToolIds => Convai.Editor.ConvaiMcpToolCatalog.All;

        private static IEnumerable<Type> NestedInputs => typeof(ConvaiPipelineCommands).Assembly.GetTypes()
            .Where(type => type.IsClass && typeof(IStructuredCommandInput).IsAssignableFrom(type));

        [Test]
        public void EveryCatalogToolHasExactlyOneCommand() =>
            Assert.That(CommandMethods.Select(ToolId), Is.EquivalentTo(Convai.Editor.ConvaiMcpToolCatalog.All));

        [TestCaseSource(nameof(ToolIds))]
        public void CommandReturnsATaskSoFailuresStayOutOfTheConsole(string toolId) =>
            Assert.That(Command(toolId).ReturnType, Is.EqualTo(typeof(Task<object>)));

        [TestCaseSource(nameof(ToolIds))]
        public void RequiredArgumentsAreOnesPipelineEnforces(string toolId)
        {
            foreach (ParameterInfo parameter in Command(toolId).GetParameters().Where(item => ArgumentOf(item).Required))
            {
                Assert.That(
                    !parameter.ParameterType.IsValueType || Nullable.GetUnderlyingType(parameter.ParameterType) != null,
                    Is.True,
                    $"{toolId}.{ArgumentOf(parameter).Name}: Pipeline only rejects a missing nullable or reference argument.");
            }
        }

        [TestCaseSource(nameof(ToolIds))]
        public void OptionalArgumentsDefaultToNullSoOmittingOneLeavesItAlone(string toolId)
        {
            foreach (ParameterInfo parameter in Command(toolId).GetParameters())
            {
                CliArgAttribute argument = ArgumentOf(parameter);
                if (argument.Required || argument.Name == "timeout")
                    continue;

                Assert.That(
                    parameter.HasDefaultValue && parameter.DefaultValue == null && argument.DefaultValue == null,
                    Is.True,
                    $"{toolId}.{argument.Name}: a declared default tells a client that omitting the argument asks for that value.");
            }
        }

        [TestCaseSource(nameof(ToolIds))]
        public void TimeoutIsADoubleThatOutlastsTheSixtySecondLimit(string toolId)
        {
            foreach (ParameterInfo parameter in Command(toolId).GetParameters().Where(item => ArgumentOf(item).Name == "timeout"))
            {
                Assert.That(parameter.ParameterType, Is.EqualTo(typeof(double)),
                    $"{toolId}.timeout: Pipeline only honors a timeout parameter declared as double.");
                Assert.That(parameter.DefaultValue, Is.GreaterThan(60d), $"{toolId}.timeout must outlast Convai's own limit.");
            }
        }

        [TestCaseSource(nameof(ToolIds))]
        public void CommandArgumentsAreDescribedAndCarryIdsAsStrings(string toolId)
        {
            foreach (ParameterInfo parameter in Command(toolId).GetParameters())
                AssertArgument($"{toolId}.{parameter.Name}", ArgumentOf(parameter), parameter.ParameterType);
        }

        [TestCaseSource(nameof(NestedInputs))]
        public void NestedInputsAreDescribedAndCarryIdsAsStrings(Type input)
        {
            foreach (PropertyInfo property in input.GetProperties(BindingFlags.Instance | BindingFlags.Public))
                AssertArgument($"{input.Name}.{property.Name}", property.GetCustomAttribute<CliArgAttribute>(), property.PropertyType);
        }

        [TestCase("Convai.ConfigureGaze", "characterInstanceId")]
        [TestCase("Convai.MarkGazeTarget", "gameObjectInstanceIds")]
        [TestCase("Convai.ConfigureBodyLanguage", "characterInstanceId")]
        [TestCase("Convai.ConfigureEmbodiment", "characterInstanceId")]
        [TestCase("Convai.ConfigureEmotion", "characterInstanceId")]
        [TestCase("Convai.TuneEmotionPersonality", "characterInstanceId")]
        [TestCase("Convai.ConfigureNarrative", "characterInstanceId")]
        public void CommandRequiresExactly(string toolId, string required) =>
            Assert.That(
                Command(toolId).GetParameters().Select(ArgumentOf).Where(argument => argument.Required).Select(argument => argument.Name),
                Is.EquivalentTo(new[] { required }));

        [TestCase(typeof(ConfigureNarrativeSectionInput), "sectionId")]
        [TestCase(typeof(ConfigureNarrativeTemplateKeyInput), "key")]
        [TestCase(typeof(ConfigureNarrativeTriggerInput), "triggerId")]
        public void NarrativeEntryRequiresExactly(Type input, string required) =>
            Assert.That(
                input.GetProperties().Select(property => property.GetCustomAttribute<CliArgAttribute>())
                    .Where(argument => argument.Required).Select(argument => argument.Name),
                Is.EquivalentTo(new[] { required }));

        [Test]
        public void NarrativeDefaultsAreTheOnesTheCommandsPromise()
        {
            Assert.That(new ConfigureNarrativeRequest().DryRun, Is.True);
            Assert.That(Argument("Convai.ConfigureNarrative", "dryRun").Description, Does.Contain("Default: true"));

            var diagnose = new DiagnoseNarrativeRequest();
            Assert.That(diagnose.IncludeInactive, Is.True);
            Assert.That(Argument("Convai.DiagnoseNarrative", "includeInactive").Description, Does.Contain("Default: true"));
            Assert.That(diagnose.IncludeContent, Is.False);
            Assert.That(Argument("Convai.DiagnoseNarrative", "includeContent").Description, Does.Contain("Default: false"));
        }

        // These two keep their published wire casing, so they cannot reuse the runtime types.
        [Test]
        public void EndUserIdRequirementOffersEveryRuntimeChoice() =>
            Assert.That(
                Enum.GetNames(typeof(EndUserIdRequirement)),
                Is.EquivalentTo(Enum.GetNames(typeof(Convai.PlatformApi.EndUserIdRequirement))
                    .Select(name => name.ToLowerInvariant())));

        [Test]
        public void OverrideKeyOffersEveryGroupConversationKey() =>
            Assert.That(Enum.GetNames(typeof(OverrideKey)), Is.EqualTo(ConvaiGroupConversationAuthoringService.OverrideKeys));

        private static string ToolId(MethodInfo command) =>
            "Convai." + command.GetCustomAttribute<CliCommandAttribute>().Name;

        private static MethodInfo Command(string toolId) =>
            CommandMethods.Single(method => ToolId(method) == toolId);

        private static CliArgAttribute ArgumentOf(ParameterInfo parameter) =>
            parameter.GetCustomAttribute<CliArgAttribute>();

        private static CliArgAttribute Argument(string toolId, string name) =>
            Command(toolId).GetParameters().Select(ArgumentOf).Single(argument => argument.Name == name);

        private static void AssertArgument(string path, CliArgAttribute argument, Type declared)
        {
            Assert.That(argument, Is.Not.Null, path + " has no [CliArg].");
            Assert.That(argument.Name, Is.Not.Null.And.Not.Empty, path);
            Assert.That(argument.Description, Is.Not.Null.And.Not.Empty, path);
            if (Regex.IsMatch(argument.Name, "[Ii]nstanceIds?$"))
                Assert.That(declared.IsArray ? declared.GetElementType() : declared, Is.EqualTo(typeof(string)),
                    path + ": object IDs travel as strings.");
        }
    }
}
