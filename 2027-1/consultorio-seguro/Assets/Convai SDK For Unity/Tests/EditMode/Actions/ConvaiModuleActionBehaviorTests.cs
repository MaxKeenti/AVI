using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Types;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Core.Diagnostics;
using Convai.Modules.BodyAnimation.Data;
using Convai.Modules.BodyAnimation.Executors;
using Convai.Modules.BodyLanguage.Components;
using Convai.Modules.BodyLanguage.Executors;
using Convai.Modules.Emotion.Components;
using Convai.Modules.Emotion.Executors;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Executors;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Shared.Actions;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Actions
{
    /// <summary>
    ///     EditMode coverage for the module-backed Action Behaviors: Attention (Gaze), Expression
    ///     (Emotion, Body Language), Gesture and Movement (Body Animation).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         What these tests can prove without a rig is the contract every one of them shares: a
    ///         behavior whose module is absent <em>declines</em> rather than failing or throwing, it
    ///         declines without side effects, and it reads the words a language model actually sends.
    ///         That contract is what makes a character degrade gracefully when a module is not
    ///         installed, and it is exactly what regresses silently.
    ///     </para>
    ///     <para>
    ///         What they deliberately do not attempt: whether a gaze settles, whether a nod looks
    ///         like a nod, whether a walk paths around an obstacle. Those need a rigged character, a
    ///         baked NavMesh, and a human watching — they belong to the manual scene pass, and
    ///         asserting a fake version of them here would buy confidence that is not real.
    ///     </para>
    /// </remarks>
    [TestFixture]
    public class ConvaiModuleActionBehaviorTests
    {
        [OneTimeTearDown]
        public void OneTimeTearDown() => Convai.Runtime.Logging.ConvaiLogger.ClearSinks();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject gameObject in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (gameObject != null && gameObject.name.StartsWith(NamePrefix, StringComparison.Ordinal))
                    UnityEngine.Object.DestroyImmediate(gameObject);
            }
        }

        // ── Every module behavior declines when its module is not on the character ────────

        [Test]
        public async Task LookAtTarget_WithoutGaze_Declines()
        {
            var behavior = NewBehavior<ConvaiLookAtActionExecutor>();
            GameObject target = NewGameObject("Target");

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(
                InvocationWithTarget("Look At", target), CancellationToken.None);

            AssertDeclinedNaming(result, "ConvaiGazeController");
        }

        [Test]
        public async Task WatchThePlayer_WithoutGaze_Declines()
        {
            var behavior = NewBehavior<ConvaiWatchPlayerActionExecutor>();

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(null, CancellationToken.None);

            AssertDeclinedNaming(result, "ConvaiGazeController");
        }

        [Test]
        public async Task ScanEnvironment_WithoutGaze_Declines()
        {
            var behavior = NewBehavior<ConvaiScanEnvironmentActionExecutor>();

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(null, CancellationToken.None);

            AssertDeclinedNaming(result, "ConvaiGazeController");
        }

        [Test]
        public async Task SetMood_WithoutEmotion_Declines()
        {
            var behavior = NewBehavior<ConvaiSetMoodActionExecutor>();

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(null, CancellationToken.None);

            AssertDeclinedNaming(result, "ConvaiEmotionController");
        }

        [Test]
        public async Task React_WithoutEmotion_Declines()
        {
            var behavior = NewBehavior<ConvaiReactActionExecutor>();

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(null, CancellationToken.None);

            AssertDeclinedNaming(result, "ConvaiEmotionController");
        }

        [Test]
        public async Task NodOrShakeHead_WithoutBodyLanguage_Declines()
        {
            var behavior = NewBehavior<ConvaiHeadResponseActionExecutor>();

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(null, CancellationToken.None);

            AssertDeclinedNaming(result, "ConvaiBodyLanguageController");
        }

        [Test]
        public async Task PlayGesture_WithoutBodyAnimation_Declines()
        {
            var behavior = NewBehavior<ConvaiPlayGestureActionExecutor>();

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(
                InvocationForAction("Wave"), CancellationToken.None);

            AssertDeclinedNaming(result, "ConvaiBodyAnimationController");
        }

        [Test]
        public async Task PlayGesture_BeforeTheGraphIsBuilt_DeclinesWithTheDeferredExplanation()
        {
            var behavior = NewBehavior<ConvaiPlayGestureActionExecutor>();
            behavior.gameObject.AddComponent<ConvaiCharacter>();
            var bodyAnimation = behavior.gameObject.AddComponent<ConvaiBodyAnimationController>();

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(
                InvocationForAction("Wave"), CancellationToken.None);

            Assert.That(result.Status, Is.EqualTo(ConvaiActionExecutionStatus.Unhandled));
            Assert.That(bodyAnimation.LastActionRequest.Outcome, Is.EqualTo(BodyAnimationActionRequestOutcome.Deferred));
            Assert.That(result.Message, Does.Contain("before the character's body animation was ready"),
                "The decline must read the controller's record, not guess that the gesture is missing.");
            Assert.That(result.Message, Does.Not.Contain("no gesture called"));
        }

        [Test]
        public async Task PointAtTarget_WithoutBodyAnimation_Declines()
        {
            var behavior = NewBehavior<ConvaiPointAtActionExecutor>();
            GameObject target = NewGameObject("Target");

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(
                InvocationWithTarget("Point At", target), CancellationToken.None);

            AssertDeclinedNaming(result, "ConvaiBodyAnimationController");
        }

        [Test]
        public async Task LeadPlayer_WithoutLocomotion_Declines()
        {
            var behavior = NewBehavior<ConvaiLeadPlayerActionExecutor>();
            GameObject target = NewGameObject("Target");

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(
                InvocationWithTarget("Lead Player", target), CancellationToken.None);

            AssertDeclinedNaming(result, "ConvaiNavMeshLocomotion");
        }

        [Test]
        public async Task WalkToTarget_WithoutLocomotion_Declines()
        {
            var behavior = NewBehavior<ConvaiWalkToActionExecutor>();
            GameObject target = NewGameObject("Target");

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(
                InvocationWithTarget("Walk To", target), CancellationToken.None);

            AssertDeclinedNaming(result, "ConvaiNavMeshLocomotion");
        }

        [Test]
        public async Task TurnToFaceTarget_WithoutBodyAnimation_Declines()
        {
            var behavior = NewBehavior<ConvaiTurnToFaceActionExecutor>();
            GameObject target = NewGameObject("Target");

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(
                InvocationWithTarget("Turn To Face", target), CancellationToken.None);

            AssertDeclinedNaming(result, "ConvaiBodyAnimationController");
        }

        [Test]
        public async Task FollowThePlayer_WithoutLocomotion_Declines()
        {
            var behavior = NewBehavior<ConvaiFollowPlayerActionExecutor>();

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(null, CancellationToken.None);

            AssertDeclinedNaming(result, "ConvaiNavMeshLocomotion");
            Assert.That(behavior.IsFollowing, Is.False, "A declined follow must not leave the character following.");
        }

        [Test]
        public async Task ReturnToStart_WithoutLocomotion_Declines()
        {
            var behavior = NewBehavior<ConvaiReturnToStartActionExecutor>();

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(null, CancellationToken.None);

            AssertDeclinedNaming(result, "ConvaiNavMeshLocomotion");
        }

        // ── Missing target is a decline too, not a crash ──────────────────────────────────

        [Test]
        public async Task LookAtTarget_WithNothingToLookAt_Declines()
        {
            var behavior = NewBehavior<ConvaiLookAtActionExecutor>();

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(
                InvocationWithTarget("Look At", null), CancellationToken.None);

            Assert.That(result.Status, Is.EqualTo(ConvaiActionExecutionStatus.Unhandled));
        }

        [Test]
        public async Task WalkToTarget_WithNowhereToGo_Declines()
        {
            var behavior = NewBehavior<ConvaiWalkToActionExecutor>();

            ConvaiActionExecutionResult result = await behavior.ExecuteAsync(
                InvocationWithTarget("Walk To", null), CancellationToken.None);

            Assert.That(result.Status, Is.EqualTo(ConvaiActionExecutionStatus.Unhandled));
        }

        // ── The words a language model actually sends ────────────────────────────────────

        [TestCase("glance", ConvaiGazeLookMode.Glance)]
        [TestCase("quick", ConvaiGazeLookMode.Glance)]
        [TestCase("sustained", ConvaiGazeLookMode.Sustained)]
        [TestCase("stare", ConvaiGazeLookMode.Sustained)]
        [TestCase("sideways", ConvaiGazeLookMode.Sustained)]
        public void LookAtTarget_ReadsTheEverydayWordsForHowLongToLook(string requested, ConvaiGazeLookMode expected)
        {
            Assert.That(ConvaiLookAtActionExecutor.ParseMode(requested, ConvaiGazeLookMode.Sustained), Is.EqualTo(expected));
        }

        [TestCase("watch", ConvaiWatchPlayerMode.Watch)]
        [TestCase("stop", ConvaiWatchPlayerMode.StopWatching)]
        [TestCase("stop_watching", ConvaiWatchPlayerMode.StopWatching)]
        [TestCase("away", ConvaiWatchPlayerMode.StopWatching)]
        public void WatchThePlayer_ReadsBothStartingAndStopping(string requested, ConvaiWatchPlayerMode expected)
        {
            Assert.That(ConvaiWatchPlayerActionExecutor.ParseMode(requested, ConvaiWatchPlayerMode.Watch), Is.EqualTo(expected));
        }

        [TestCase("yes", HeadGestureKind.Nod)]
        [TestCase("agree", HeadGestureKind.Nod)]
        [TestCase("no", HeadGestureKind.Shake)]
        [TestCase("refuse", HeadGestureKind.Shake)]
        [TestCase("maybe", HeadGestureKind.Tilt)]
        [TestCase("think", HeadGestureKind.Tilt)]
        public void NodOrShakeHead_IsAskedForAMeaning_NotForAMotion(string requested, HeadGestureKind expected)
        {
            Assert.That(ConvaiHeadResponseActionExecutor.ParseResponse(requested, HeadGestureKind.Nod), Is.EqualTo(expected));
        }

        [TestCase("follow", ConvaiFollowMode.Follow)]
        [TestCase("come", ConvaiFollowMode.Follow)]
        [TestCase("stop", ConvaiFollowMode.Stop)]
        [TestCase("stay", ConvaiFollowMode.Stop)]
        [TestCase("wait", ConvaiFollowMode.Stop)]
        public void FollowThePlayer_ReadsBothStartingAndStopping(string requested, ConvaiFollowMode expected)
        {
            Assert.That(ConvaiFollowPlayerActionExecutor.ParseMode(requested, ConvaiFollowMode.Follow), Is.EqualTo(expected));
        }

        /// <summary>
        ///     Following outlives the action that started it, so it is still re-aiming while later
        ///     actions arrive. Without standing down it would overwrite their destination four times a
        ///     second, and a character asked to walk somewhere while following would take two steps
        ///     and come straight back.
        /// </summary>
        [TestCase(true, TestName = "FollowThePlayer_StandsAsideForAnotherWalk_AndResumesWhenItArrives")]
        [TestCase(false, TestName = "FollowThePlayer_StandsAsideForAnotherWalk_AndResumesWhenItIsCutShort")]
        public void FollowThePlayer_StandsAsideForAnotherWalk(bool otherWalkArrived)
        {
            var behavior = NewBehavior<ConvaiFollowPlayerActionExecutor>();

            Assert.That(behavior.IsStandingDown, Is.False,
                "A follow that has never seen another walk is driving its own legs.");

            behavior.HandleMoveStarted(Vector3.zero);
            Assert.That(behavior.IsStandingDown, Is.True,
                "A move this follow did not order belongs to another action, which has to be allowed to finish it.");

            behavior.HandleMoveEnded(otherWalkArrived);
            Assert.That(behavior.IsStandingDown, Is.False,
                "Once the other action's move is over nobody else is steering, arrived or not, so the follow resumes.");
        }

        [Test]
        public void PlayGesture_FallsBackToTheActionsOwnName_SoOneActionPerGestureNeedsNoParameters()
        {
            ConvaiActionInvocation invocation = InvocationForAction("Bow");

            Assert.That(ConvaiPlayGestureActionExecutor.ResolveGestureName(invocation, string.Empty), Is.EqualTo("Bow"));
            Assert.That(ConvaiPlayGestureActionExecutor.ResolveGestureName(invocation, "Wave"), Is.EqualTo("Wave"),
                "An authored default outranks the action name.");
        }

        [Test]
        public void PlayGesture_ReportsWhereTheGestureNameCameFrom()
        {
            ConvaiPlayGestureActionExecutor.ResolveGestureName(
                InvocationForAction("Bow"), string.Empty, out GestureNameSource fromActionName);
            ConvaiPlayGestureActionExecutor.ResolveGestureName(
                InvocationForAction("Bow"), "Wave", out GestureNameSource fromDefault);
            ConvaiPlayGestureActionExecutor.ResolveGestureName(
                InvocationWithGesture("Play Gesture", "shrug"), "Wave", out GestureNameSource fromParameter);
            ConvaiPlayGestureActionExecutor.ResolveGestureName(
                InvocationWithGesture("Play Gesture", null), "Wave", out GestureNameSource declaredButNotSent);

            Assert.That(fromActionName, Is.EqualTo(GestureNameSource.ActionName));
            Assert.That(fromDefault, Is.EqualTo(GestureNameSource.DefaultGesture));
            Assert.That(fromParameter, Is.EqualTo(GestureNameSource.Parameter));
            Assert.That(declaredButNotSent, Is.EqualTo(GestureNameSource.None));
        }

        [Test]
        public void PlayGesture_AuthoredNames_FollowTheSameOrderAsTheRuntime()
        {
            var names = new List<string>();

            Assert.That(ConvaiPlayGestureActionExecutor.CollectAuthoredGestureNames(
                    new ConvaiActionDefinition { ActionName = "Gesture" }, string.Empty, names),
                Is.EqualTo(GestureNameSource.ActionName));
            Assert.That(names, Is.EqualTo(new[] { "Gesture" }),
                "No parameter and no default: the action's own name is what the runtime asks for.");

            names.Clear();
            Assert.That(ConvaiPlayGestureActionExecutor.CollectAuthoredGestureNames(
                    new ConvaiActionDefinition { ActionName = "Gesture" }, "Wave", names),
                Is.EqualTo(GestureNameSource.DefaultGesture));
            Assert.That(names, Is.EqualTo(new[] { "Wave" }));
        }

        [Test]
        public void PlayGesture_AuthoredNames_UseChoiceValues_AndSkipFreeTextParameters()
        {
            var names = new List<string>();

            ConvaiActionDefinition choice = GestureDefinition(ConvaiActionParameterType.Choice, "wave", " bow ", "");
            Assert.That(ConvaiPlayGestureActionExecutor.CollectAuthoredGestureNames(choice, "Nod", names),
                Is.EqualTo(GestureNameSource.Parameter));
            Assert.That(names, Is.EqualTo(new[] { "wave", "bow" }),
                "Every choice is a gesture the character may pick; the default never applies to a declared parameter.");

            names.Clear();
            ConvaiActionDefinition freeText = GestureDefinition(ConvaiActionParameterType.String);
            Assert.That(ConvaiPlayGestureActionExecutor.CollectAuthoredGestureNames(freeText, "Nod", names),
                Is.EqualTo(GestureNameSource.None));
            Assert.That(names, Is.Empty, "A free-text gesture is chosen at run time and cannot be checked ahead of it.");
        }

        [Test]
        public void PlayGesture_DeclineForTheActionNameFallback_ExplainsTheFallbackAndListsTheSetsGestures()
        {
            var set = ScriptableObject.CreateInstance<ConvaiBodyAnimationSet>();
            var clip = new AnimationClip { name = "wave" };
            try
            {
                var wave = new ActionEntry();
                wave.Initialize("Wave", clip, ActionMaskMode.UpperBody);
                set.InitializeContent(
                    "Starter", null, null,
                    new List<ActionEntry> { wave }, null);
                var request = new BodyAnimationActionRequest(
                    "Gesture",
                    BodyAnimationActionRequestOutcome.NotInAnimationSet,
                    null, 0f, 1);

                string message = ConvaiPlayGestureActionExecutor.DescribeDecline(
                    "Gesture", GestureNameSource.ActionName, "Gesture", in request, "unknown action", set);

                Assert.That(message, Does.Contain("Default Gesture"), "The fix options must be named.");
                Assert.That(message, Does.Contain("'gesture' parameter"));
                Assert.That(message, Does.Contain("Wave"), "The gestures the set does have must be listed.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(set);
                UnityEngine.Object.DestroyImmediate(clip);
            }
        }

        [Test]
        public void PlayGesture_DeclineForABlockedGesture_DoesNotClaimTheGestureIsMissing()
        {
            var request = new BodyAnimationActionRequest(
                "wave",
                BodyAnimationActionRequestOutcome.BlockedByActiveAction,
                "Sit Down", 0f, 1);

            string message = ConvaiPlayGestureActionExecutor.DescribeDecline(
                "wave", GestureNameSource.Parameter, "Play Gesture", in request,
                "an active non-interruptible action is still playing", null);

            Assert.That(message, Does.Contain("Sit Down"));
            Assert.That(message, Does.Not.Contain("no gesture called"),
                "The gesture exists; telling the user otherwise sends them to fix the wrong thing.");
        }

        // ── Movement geometry, which is pure maths and worth pinning down ─────────────────

        [Test]
        public void WalkToTarget_StopsShortOfItsDestination_OnTheGroundPlane()
        {
            Vector3 standingSpot = ConvaiWalkDestination.StandingSpot(
                Vector3.zero, new Vector3(10f, 0f, 0f), 1f);

            Assert.That(standingSpot.x, Is.EqualTo(9f).Within(0.001f));
        }

        [Test]
        public void WalkToTarget_IgnoresHeight_SoAWallMountedTargetIsStillApproachedAcrossTheFloor()
        {
            Vector3 standingSpot = ConvaiWalkDestination.StandingSpot(
                Vector3.zero, new Vector3(10f, 5f, 0f), 1f);

            Assert.That(standingSpot.x, Is.EqualTo(9f).Within(0.001f),
                "The approach is measured flat; height must not shorten the walk.");
            Assert.That(standingSpot.y, Is.EqualTo(5f).Within(0.001f), "The destination's own height is preserved.");
        }

        [Test]
        public void WalkToTarget_AlreadyCloseEnough_DoesNotWalkPastTheTarget()
        {
            Vector3 standingSpot = ConvaiWalkDestination.StandingSpot(
                Vector3.zero, new Vector3(0.5f, 0f, 0f), 1f);

            Assert.That(standingSpot, Is.EqualTo(new Vector3(0.5f, 0f, 0f)),
                "Standing inside the arrival distance must not push the destination behind the character.");
        }

        // ── Catalog metadata ─────────────────────────────────────────────────────────────

        [Test]
        public void EveryModuleBehavior_IsPickableFromTheCatalogUnderAPlainEnglishName()
        {
            AssertArchetype<ConvaiLookAtActionExecutor>("Look At Target", typeof(ConvaiGazeController));
            AssertArchetype<ConvaiWatchPlayerActionExecutor>("Watch The Player", typeof(ConvaiGazeController));
            AssertArchetype<ConvaiScanEnvironmentActionExecutor>("Scan Environment", typeof(ConvaiGazeController));
            AssertArchetype<ConvaiSetMoodActionExecutor>("Set Mood", typeof(ConvaiEmotionController));
            AssertArchetype<ConvaiReactActionExecutor>("React", typeof(ConvaiEmotionController));
            AssertArchetype<ConvaiHeadResponseActionExecutor>("Nod Or Shake Head", typeof(ConvaiBodyLanguageController));
            AssertArchetype<ConvaiPlayGestureActionExecutor>("Play Gesture", typeof(ConvaiBodyAnimationController));
            AssertArchetype<ConvaiPointAtActionExecutor>("Point At Target", typeof(ConvaiBodyAnimationController));
            AssertArchetype<ConvaiLeadPlayerActionExecutor>("Lead Player To Target", typeof(ConvaiNavMeshLocomotion));
            AssertArchetype<ConvaiWalkToActionExecutor>("Walk To Target", typeof(ConvaiNavMeshLocomotion));
            AssertArchetype<ConvaiTurnToFaceActionExecutor>("Turn To Face Target", typeof(ConvaiBodyAnimationController));
            AssertArchetype<ConvaiFollowPlayerActionExecutor>("Follow The Player", typeof(ConvaiNavMeshLocomotion));
            AssertArchetype<ConvaiReturnToStartActionExecutor>("Return To Start", typeof(ConvaiNavMeshLocomotion));
        }

        // ── Fixture helpers ──────────────────────────────────────────────────────────────

        private const string NamePrefix = "ModuleActionBehaviorTests_";

        private static GameObject NewGameObject(string suffix) => new($"{NamePrefix}{suffix}");

        private static T NewBehavior<T>() where T : Component => NewGameObject(typeof(T).Name).AddComponent<T>();

        /// <summary>
        ///     A decline names the component the author has to add. A message that only says "cannot
        ///     run" turns a two-second fix into a hunt, which is why the name is asserted rather than
        ///     just the status.
        /// </summary>
        private static void AssertDeclinedNaming(ConvaiActionExecutionResult result, string expectedComponentName)
        {
            Assert.That(result.Status, Is.EqualTo(ConvaiActionExecutionStatus.Unhandled),
                "A missing module is a soft decline: another behavior may still answer this action.");
            Assert.That(result.Message, Does.Contain(expectedComponentName),
                "The message must name the component that is missing.");
        }

        private static ConvaiActionInvocation InvocationWithTarget(string actionName, GameObject targetObject)
        {
            ConvaiResolvedActionTarget resolvedTarget = targetObject == null
                ? null
                : ConvaiResolvedActionTarget.FromObject(new ConvaiActionObjectDefinition
                {
                    Name = targetObject.name,
                    GameObjectReference = targetObject
                });

            return new ConvaiActionInvocation(new ConvaiActionCommand(actionName), null, resolvedTarget, null, 0, 0);
        }

        private static ConvaiActionInvocation InvocationForAction(string actionName) =>
            new(new ConvaiActionCommand(actionName), new ConvaiActionDefinition { ActionName = actionName }, null, null, 0, 0);

        /// <summary>
        ///     An invocation of an action that declares a <c>gesture</c> parameter. A null
        ///     <paramref name="gesture" /> models the Convai Character leaving it unanswered.
        /// </summary>
        private static ConvaiActionInvocation InvocationWithGesture(string actionName, string gesture)
        {
            var command = new ConvaiActionCommand(actionName);
            if (gesture != null)
            {
                command.Parameters["gesture"] = new ConvaiActionParameterValue
                {
                    Type = ConvaiActionParameterType.String,
                    StringValue = gesture,
                    RawValue = gesture
                };
            }

            ConvaiActionDefinition definition = GestureDefinition(ConvaiActionParameterType.String);
            definition.ActionName = actionName;
            return new ConvaiActionInvocation(command, definition, null, null, 0, 0);
        }

        private static ConvaiActionDefinition GestureDefinition(ConvaiActionParameterType type, params string[] choices) =>
            new()
            {
                ActionName = "Play Gesture",
                Parameters =
                {
                    new ConvaiActionParameterDefinition
                    {
                        Name = "gesture",
                        Type = type,
                        Choices = new List<string>(choices)
                    }
                }
            };

        private static void AssertArchetype<T>(string expectedDisplayName, Type expectedPeerHint)
        {
            var archetype = typeof(T).GetCustomAttribute<ConvaiActionArchetypeAttribute>();
            Assert.That(archetype, Is.Not.Null, $"{typeof(T).Name} must carry [ConvaiActionArchetype].");
            Assert.That(archetype.DisplayName, Is.EqualTo(expectedDisplayName));
            Assert.That(archetype.RequiredPeerHint, Is.EqualTo(expectedPeerHint),
                "The peer hint is what lets the editor offer to add the missing component.");
            Assert.That(archetype.Description, Is.Not.Null.And.Not.Empty);

            var menu = typeof(T).GetCustomAttribute<AddComponentMenu>();
            Assert.That(menu, Is.Not.Null, $"{typeof(T).Name} must be findable under Add Component.");
            StringAssert.StartsWith("Convai/Actions/", menu.componentMenu);
        }
    }
}
