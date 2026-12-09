// No `using System;`: it would make `Object` ambiguous against UnityEngine.Object, which this
// fixture uses constantly for cleanup. Matches the sibling Actions fixtures.
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Convai.Domain.Logging;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Logging;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Covers the <see cref="ConvaiActionConfigValidator" /> diagnostic for a Convai Character
    ///     that declares actions but has no <see cref="ConvaiActionDispatcher" /> to run them.
    /// </summary>
    /// <remarks>
    ///     Declaring actions and running them are separate steps, and a character that does the
    ///     first without the second fails silently. Project code subscribing to
    ///     <see cref="ConvaiCharacter.OnActionsReceived" /> is a valid alternative that cannot be
    ///     seen at authoring time, so the finding is a warning, never an error.
    /// </remarks>
    [TestFixture]
    public class ConvaiActionDispatcherValidationTests
    {
        private const string NamePrefix = "ConvaiActionDispatcherValidationTests_";

        private QuietConsole _quiet;

        [OneTimeTearDown]
        public void OneTimeTearDown() => ConvaiLogger.ResetSession();

        [SetUp]
        public void SetUp()
        {
            // Characters are created without a ConvaiManager, so ConvaiCharacter.OnValidate warns.
            _quiet = QuietConsole.HideWarnings();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject gameObject in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (gameObject != null && gameObject.name.StartsWith(NamePrefix, System.StringComparison.Ordinal))
                    Object.DestroyImmediate(gameObject);
            }

            _quiet.Dispose();
        }

        [Test]
        public void Validator_ReportsWarning_WhenThereIsNoDispatcher()
        {
            GameObject gameObject = CreateCharacterGameObject("dispatcher-missing");
            try
            {
                ConvaiActionConfigSource source = AuthorOneRunnableAction(gameObject);

                IReadOnlyList<ConvaiActionConfigDiagnostic> diagnostics =
                    ConvaiActionConfigValidator.Validate(source);

                Assert.That(
                    diagnostics.Any(d =>
                        d.Severity == ConvaiActionConfigDiagnosticSeverity.Warning &&
                        d.Message.Contains("no Convai Action Runner")),
                    Is.True,
                    "Without this the health readout says Ready while nothing runs. It is a warning " +
                    "because project code handling OnActionsReceived needs no dispatcher.");
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void Validator_ReportsNoDispatcherWarning_WhenDispatcherIsPresent()
        {
            GameObject gameObject = CreateCharacterGameObject("dispatcher-present");
            try
            {
                ConvaiActionConfigSource source = AuthorOneRunnableAction(gameObject);
                gameObject.AddComponent<ConvaiActionDispatcher>();

                Assert.That(HasMissingDispatcherFinding(source), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void Validator_FindsDispatcherOnAChildObject()
        {
            GameObject gameObject = CreateCharacterGameObject("dispatcher-on-child");
            var child = new GameObject($"{NamePrefix}child");
            try
            {
                ConvaiActionConfigSource source = AuthorOneRunnableAction(gameObject);
                child.transform.SetParent(gameObject.transform);
                child.AddComponent<ConvaiCharacter>();
                child.AddComponent<ConvaiActionDispatcher>();

                Assert.That(
                    HasMissingDispatcherFinding(source),
                    Is.False,
                    "Every other Actions surface resolves the dispatcher with GetComponentInChildren; " +
                    "this check must agree with them or it contradicts the Troubleshooter.");
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        [TestCase(ConvaiActionTargetRequirement.Either, false)]
        [TestCase(ConvaiActionTargetRequirement.Object, true)]
        public void Validator_WarnsAboutTargetlessBehavior_OnlyWhenRequirementDiffersFromArchetypeSeed(
            ConvaiActionTargetRequirement requirement,
            bool expectWarning)
        {
            GameObject gameObject = CreateCharacterGameObject($"seed-{requirement}");
            try
            {
                ConvaiActionConfigSource source = gameObject.AddComponent<ConvaiActionConfigSource>();
                // Play Sound seeds Either and works without a target.
                ConvaiPlaySoundActionExecutor executor = gameObject.AddComponent<ConvaiPlaySoundActionExecutor>();
                source.SetDefinitions(new List<ConvaiActionDefinition>
                {
                    new()
                    {
                        ActionName = "Play Sound",
                        Description = "Plays a sound.",
                        TargetRequirement = requirement,
                        Executor = executor
                    }
                });

                bool warned = ConvaiActionConfigValidator.Validate(source)
                    .Any(d => d.Message.Contains("asks for a target"));

                Assert.That(warned, Is.EqualTo(expectWarning));
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        private static bool HasMissingDispatcherFinding(ConvaiActionConfigSource source) =>
            ConvaiActionConfigValidator.Validate(source)
                .Any(d => d.Message.Contains("no Convai Action Runner"));

        /// <summary>
        ///     A source carrying one fully bound, runnable action, so the only thing a diagnostic can
        ///     legitimately complain about is who runs it.
        /// </summary>
        private static ConvaiActionConfigSource AuthorOneRunnableAction(GameObject gameObject)
        {
            ConvaiActionConfigSource source = gameObject.AddComponent<ConvaiActionConfigSource>();
            DispatcherValidationTestExecutor executor = gameObject.AddComponent<DispatcherValidationTestExecutor>();
            source.SetDefinitions(new List<ConvaiActionDefinition>
            {
                new()
                {
                    ActionName = "Wave",
                    Description = "Waves at whoever is nearby.",
                    Executor = executor
                }
            });
            return source;
        }

        private static GameObject CreateCharacterGameObject(string suffix)
        {
            GameObject gameObject = new($"{NamePrefix}{suffix}");
            ConvaiCharacter character = gameObject.AddComponent<ConvaiCharacter>();
            SetPrivateField(character, "_characterId", $"char-{suffix}");
            SetPrivateField(character, "_characterName", suffix);
            return gameObject;
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(
                fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"Expected a private field '{fieldName}'.");
            field.SetValue(target, value);
        }
    }

    /// <summary>Minimal bound behavior so the fixture's actions are runnable, never run.</summary>
    internal sealed class DispatcherValidationTestExecutor : ConvaiActionExecutorBase
    {
        public override System.Threading.Tasks.Task<ConvaiActionExecutionResult> ExecuteAsync(
            ConvaiActionInvocation invocation,
            System.Threading.CancellationToken cancellationToken) =>
            System.Threading.Tasks.Task.FromResult(ConvaiActionExecutionResult.Succeeded());
    }
}
