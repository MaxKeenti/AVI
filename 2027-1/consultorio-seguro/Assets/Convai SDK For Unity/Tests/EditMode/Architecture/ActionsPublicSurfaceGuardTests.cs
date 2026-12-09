using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Convai.Domain.Types;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Shared.Actions;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Architecture
{
    /// <summary>
    ///     Positive public-surface guard for the actions feature (mirrors
    ///     <c>EmbodimentPublicSurfaceGuardTests</c>). Everything public in a package runtime
    ///     assembly is customer API, so adding a public actions type is a deliberate review
    ///     gate: extend the approved list here in the same change, with docs and CHANGELOG.
    /// </summary>
    public sealed class ActionsPublicSurfaceGuardTests
    {
        private static readonly string[] ApprovedRuntimeActionTypes =
        {
            "Convai.Runtime.Actions.ConvaiActionArchetypeAttribute",
            "Convai.Runtime.Actions.ConvaiActionAsyncUtility",
            "Convai.Runtime.Actions.ConvaiActionBatchEndReason",
            "Convai.Runtime.Actions.ConvaiActionBatchFailurePolicy",
            "Convai.Runtime.Actions.ConvaiActionBatchPolicy",
            "Convai.Runtime.Actions.ConvaiActionConfigDiagnostic",
            "Convai.Runtime.Actions.ConvaiActionConfigDiagnosticCodes",
            "Convai.Runtime.Actions.ConvaiActionConfigDiagnosticSeverity",
            "Convai.Runtime.Actions.ConvaiActionConfigValidator",
            "Convai.Runtime.Actions.ConvaiActionDefinition",
            "Convai.Runtime.Actions.ConvaiActionDispatcher",
            "Convai.Runtime.Actions.ConvaiActionExecutionResult",
            "Convai.Runtime.Actions.ConvaiActionExecutionStatus",
            "Convai.Runtime.Actions.ConvaiActionExecutorBase",
            "Convai.Runtime.Actions.ConvaiActionAnswerDelivery",
            "Convai.Runtime.Actions.ConvaiActionFailurePolicyOverride",
            "Convai.Runtime.Actions.ConvaiActionFailureReason",
            "Convai.Runtime.Actions.ConvaiActionFeedbackMode",
            "Convai.Runtime.Actions.ConvaiActionFeedbackRelay",
            "Convai.Runtime.Actions.ConvaiActionFeedbackScriptedLine",
            "Convai.Runtime.Actions.ConvaiActionFrameClock",
            "Convai.Runtime.Actions.ConvaiActionInvocation",
            "Convai.Runtime.Actions.ConvaiActionInvocationUnityEvent",
            "Convai.Runtime.Actions.ConvaiActionParameterDefinition",
            "Convai.Runtime.Actions.ConvaiActionStepReport",
            "Convai.Runtime.Actions.ConvaiActionStepReportUnityEvent",
            "Convai.Runtime.Actions.ConvaiActionTarget",
            "Convai.Runtime.Actions.ConvaiActionTargetApplyScope",
            "Convai.Runtime.Actions.ConvaiActionTargetGroup",
            "Convai.Runtime.Actions.ConvaiActionTargetRequirement",
            "Convai.Runtime.Actions.ConvaiActionTargetSnapshot",
            "Convai.Runtime.Actions.ConvaiAnimatorStateActionExecutor",
            "Convai.Runtime.Actions.ConvaiCharacterActionExecutor`1",
            "Convai.Runtime.Actions.ConvaiCharacterActions",
            "Convai.Runtime.Actions.ConvaiCountTargetGroupActionExecutor",
            "Convai.Runtime.Actions.ConvaiInspectorSectionAttribute",
            "Convai.Runtime.Actions.ConvaiMeasureDistanceActionExecutor",
            "Convai.Runtime.Actions.ConvaiPlaySoundActionExecutor",
            "Convai.Runtime.Actions.ConvaiResolvedActionTarget",
            "Convai.Runtime.Actions.ConvaiSequenceActionExecutor",
            "Convai.Runtime.Actions.ConvaiSetActiveActionExecutor",
            "Convai.Runtime.Actions.ConvaiShowHideMode",
            "Convai.Runtime.Actions.ConvaiTargetedActionExecutor",
            "Convai.Runtime.Actions.ConvaiUnityEventActionExecutor",
            "Convai.Runtime.Actions.ConvaiWaitActionExecutor",
            "Convai.Runtime.Actions.IConvaiActionExecutor"
        };

        private static readonly string[] ApprovedDomainActionTypes =
        {
            "Convai.Domain.Types.ConvaiActionCommand",
            "Convai.Domain.Types.ConvaiActionParameterPresence",
            "Convai.Domain.Types.ConvaiActionParameterReference",
            "Convai.Domain.Types.ConvaiActionParameterType",
            "Convai.Domain.Types.ConvaiActionParameterValue",
            "Convai.Domain.Types.ConvaiActionTargetKind"
        };

        private static readonly string[] ApprovedSharedUnityActionTypes =
        {
            "Convai.Shared.Actions.ConvaiActionCharacterDefinition",
            "Convai.Shared.Actions.ConvaiActionConfig",
            "Convai.Shared.Actions.ConvaiActionConfigPatch",
            "Convai.Shared.Actions.ConvaiActionObjectDefinition"
        };

        // Module-hosted Action Behaviors are customer API exactly like their Runtime siblings; this
        // list guards every public type in a Convai.Modules.*.Executors namespace across all module
        // assemblies.
        private static readonly string[] ApprovedModuleExecutorTypes =
        {
            "Convai.Modules.BodyAnimation.Executors.ConvaiFollowMode",
            "Convai.Modules.BodyAnimation.Executors.ConvaiFollowPlayerActionExecutor",
            "Convai.Modules.BodyAnimation.Executors.ConvaiLeadPlayerActionExecutor",
            "Convai.Modules.BodyAnimation.Executors.ConvaiPlayGestureActionExecutor",
            "Convai.Modules.BodyAnimation.Executors.ConvaiPointAtActionExecutor",
            "Convai.Modules.BodyAnimation.Executors.ConvaiReturnToStartActionExecutor",
            "Convai.Modules.BodyAnimation.Executors.ConvaiTurnStyle",
            "Convai.Modules.BodyAnimation.Executors.ConvaiTurnToFaceActionExecutor",
            "Convai.Modules.BodyAnimation.Executors.ConvaiWalkToActionExecutor",
            "Convai.Modules.BodyLanguage.Executors.ConvaiHeadResponseActionExecutor",
            "Convai.Modules.Emotion.Executors.ConvaiReactActionExecutor",
            "Convai.Modules.Emotion.Executors.ConvaiSetMoodActionExecutor",
            "Convai.Modules.Gaze.Executors.ConvaiGazeLookMode",
            "Convai.Modules.Gaze.Executors.ConvaiLookAtActionExecutor",
            "Convai.Modules.Gaze.Executors.ConvaiScanEnvironmentActionExecutor",
            "Convai.Modules.Gaze.Executors.ConvaiWatchPlayerActionExecutor",
            "Convai.Modules.Gaze.Executors.ConvaiWatchPlayerMode"
        };

        [Test]
        [Category("Architecture")]
        public void RuntimeActionsNamespace_PublicTypes_MatchApprovedList()
        {
            AssertPublicTypesMatch(
                typeof(ConvaiActionDispatcher).Assembly,
                type => type.Namespace != null && type.Namespace.StartsWith("Convai.Runtime.Actions", StringComparison.Ordinal),
                ApprovedRuntimeActionTypes);
        }

        [Test]
        [Category("Architecture")]
        public void ModuleExecutorNamespaces_PublicTypes_MatchApprovedList()
        {
            var actual = new List<string>();
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name = assembly.GetName().Name;
                if (name == null || !name.StartsWith("Convai.Modules.", StringComparison.Ordinal))
                    continue;

                actual.AddRange(SafeGetTypes(assembly)
                    .Where(type => type.IsPublic && !type.IsNested && type.Namespace != null &&
                                   type.Namespace.Contains(".Executors"))
                    .Select(type => type.FullName));
            }

            string[] actualSorted = actual.OrderBy(n => n, StringComparer.Ordinal).ToArray();
            string[] expected = ApprovedModuleExecutorTypes.OrderBy(n => n, StringComparer.Ordinal).ToArray();

            string[] unexpected = actualSorted.Except(expected).ToArray();
            string[] missing = expected.Except(actualSorted).ToArray();

            Assert.IsEmpty(unexpected,
                "New public module executor API detected. Public surface is customer API: if intentional, add " +
                "the type to ApprovedModuleExecutorTypes in the same change, with XML docs, actions-extending.md, and a " +
                "CHANGELOG entry:\n" + string.Join(Environment.NewLine, unexpected));
            Assert.IsEmpty(missing,
                "Approved public module executor API is gone. Removals are breaking changes needing a CHANGELOG " +
                "Breaking Changes entry; update ApprovedModuleExecutorTypes in the same change:\n" +
                string.Join(Environment.NewLine, missing));
        }

        [Test]
        [Category("Architecture")]
        public void DomainActionTypes_PublicTypes_MatchApprovedList()
        {
            AssertPublicTypesMatch(
                typeof(ConvaiActionCommand).Assembly,
                type => type.Namespace == "Convai.Domain.Types" &&
                        type.Name.Contains("Action"),
                ApprovedDomainActionTypes);
        }

        [Test]
        [Category("Architecture")]
        public void SharedUnityActionTypes_PublicTypes_MatchApprovedList()
        {
            AssertPublicTypesMatch(
                typeof(ConvaiActionConfig).Assembly,
                type => type.Namespace == "Convai.Shared.Actions",
                ApprovedSharedUnityActionTypes);
        }

        [Test]
        [Category("Architecture")]
        public void ShippedActionExecutors_UseConvaiActionsComponentMenu()
        {
            var violations = new List<string>();

            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name = assembly.GetName().Name;
                if (name == null || !(name == "Convai.Runtime" || name.StartsWith("Convai.Modules.", StringComparison.Ordinal)))
                    continue;

                foreach (Type type in SafeGetTypes(assembly))
                {
                    if (!type.IsPublic || type.IsAbstract || !typeof(IConvaiActionExecutor).IsAssignableFrom(type))
                        continue;
                    if (!typeof(MonoBehaviour).IsAssignableFrom(type))
                        continue;

                    var menu = type.GetCustomAttribute<AddComponentMenu>();
                    if (menu == null || !menu.componentMenu.StartsWith("Convai/Actions/", StringComparison.Ordinal))
                        violations.Add($"{type.FullName}: AddComponentMenu '{menu?.componentMenu ?? "<missing>"}'");
                }
            }

            Assert.IsEmpty(violations,
                "Shipped action executors must live under the 'Convai/Actions/' component menu:\n" +
                string.Join(Environment.NewLine, violations));
        }

        [Test]
        [Category("Architecture")]
        public void CoreActionsComponents_UseFriendlyComponentMenuNames()
        {
            AssertComponentMenu<ConvaiActionConfigSource>("Convai/Convai Actions");
            AssertComponentMenu<ConvaiActionDispatcher>("Convai/Convai Action Runner");
        }

        private static void AssertComponentMenu<T>(string expected)
        {
            var menu = typeof(T).GetCustomAttribute<AddComponentMenu>();
            Assert.That(menu, Is.Not.Null, $"{typeof(T).Name} must declare AddComponentMenu.");
            Assert.That(menu.componentMenu, Is.EqualTo(expected));
        }

        private static void AssertPublicTypesMatch(Assembly assembly, Func<Type, bool> scope, string[] approved)
        {
            string[] actual = SafeGetTypes(assembly)
                .Where(type => type.IsPublic && !type.IsNested && scope(type))
                .Select(type => type.FullName)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            string[] expected = approved.OrderBy(name => name, StringComparer.Ordinal).ToArray();

            string[] unexpected = actual.Except(expected).ToArray();
            string[] missing = expected.Except(actual).ToArray();

            Assert.IsEmpty(unexpected,
                "New public actions API detected. Public surface is customer API: if intentional, add the type " +
                "to the approved list here in the same change, with XML docs, actions-extending.md, and a CHANGELOG entry:\n" +
                string.Join(Environment.NewLine, unexpected));
            Assert.IsEmpty(missing,
                "Approved public actions API is gone. Removals are breaking changes needing a CHANGELOG " +
                "Breaking Changes entry; update the approved list in the same change:\n" +
                string.Join(Environment.NewLine, missing));
        }

        private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                return ex.Types.Where(type => type != null);
            }
        }
    }
}
