using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Runtime.Components;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     The controller turns the talk control into presses and releases of the room's push-to-talk, and ends a
    ///     held press on every path that drops it.
    /// </summary>
    public class ConvaiPushToTalkControllerTests
    {
        private readonly List<Object> _createdObjects = new();
        private ConvaiPushToTalkController _controller;
        private FakeEventHub _eventHub;
        private TurnTakingOptions _options;
        private ConvaiRoomManager _room;
        private PttTestRoom _pttRoom;

        [SetUp]
        public void SetUp()
        {
            _options = TurnTakingOptions.CreatePushToTalkDefault();
            _eventHub = new FakeEventHub();

            var managerObject = new GameObject("ConvaiManager");
            _createdObjects.Add(managerObject);
            ConvaiManager manager = managerObject.AddComponent<ConvaiManager>();

            var roomObject = new GameObject("ConvaiRoomManager");
            _createdObjects.Add(roomObject);
            _room = roomObject.AddComponent<ConvaiRoomManager>();
            _pttRoom = PttTestRoom.Connect(_room, _options);
            SetPrivateField(manager, "_roomManager", _room);

            var controllerObject = new GameObject("ConvaiPushToTalkController");
            _createdObjects.Add(controllerObject);
            _controller = controllerObject.AddComponent<ConvaiPushToTalkController>();
            _controller.InjectForTests(
                manager,
                _eventHub,
                () => TurnTakingOptionsResolver.ResolveFromSource(_options));
            _controller.SetTargetCharacterIdForTests("character-1");
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _createdObjects.Count; i++)
                if (_createdObjects[i] != null)
                    Object.DestroyImmediate(_createdObjects[i]);
            _createdObjects.Clear();
        }

        [Test]
        public void PressAndRelease_GoThroughTheRoomsPushToTalk()
        {
            Assert.IsTrue(_controller.Press(), _controller.BlockedReason);
            Assert.That(_room.PttState, Is.EqualTo(PttState.Capturing));
            Assert.That(_controller.State, Is.EqualTo(PttState.Capturing));
            Assert.That(_controller.ReleaseId, Is.EqualTo(_room.PttReleaseId).And.Not.Empty);

            Assert.IsTrue(_controller.Release());

            Assert.That(_room.PttState, Is.EqualTo(PttState.AwaitingBotTurn), "the release was committed");
            Assert.That(_controller.IsAwaitingTurnCompletion, Is.True);
        }

        [Test]
        public void PressAndRelease_ReportEachRoomStateAndTheCommit()
        {
            var states = new List<PttState>();
            var commits = new List<PttCommitResult>();
            _controller.StateChanged += states.Add;
            _controller.CommitCompleted += commits.Add;

            Assert.IsTrue(_controller.Press());
            string releaseId = _controller.ReleaseId;
            Assert.IsTrue(_controller.Release());

            Assert.That(states, Is.EqualTo(new[]
            {
                PttState.Preparing, PttState.Capturing, PttState.Draining, PttState.AwaitingCommit,
                PttState.AwaitingBotTurn
            }));
            Assert.That(commits.Count, Is.EqualTo(1));
            Assert.That(commits[0].ReleaseId, Is.EqualTo(releaseId));
            Assert.That(commits[0].Status, Is.EqualTo(PttCommitStatus.Committed));
        }

        [Test]
        public void AFailedCommit_ReportsTheRoomsError_AndRefusesTheNextPressWithIt()
        {
            _pttRoom.Reset((id, participant, ct) => Task.FromResult(
                new PttCommitResult(id, PttCommitStatus.Failed, reason: "ptt_commit_timeout", reconnectRequired: true)));
            var activity = new List<bool>();
            _eventHub.Subscribe<LocalPlayerActivityChanged>(e => activity.Add(e.IsActive));
            PttState reported = PttState.Idle;
            _controller.StateChanged += state => reported = state;

            Assert.IsTrue(_controller.Press());
            Assert.IsTrue(_controller.Release());

            Assert.That(reported, Is.EqualTo(PttState.Error));
            Assert.That(_controller.State, Is.EqualTo(PttState.Error));
            Assert.That(_controller.BlockedReason, Is.EqualTo("ptt_commit_timeout"));
            Assert.That(_controller.ErrorRequiresReconnect, Is.True);
            Assert.That(activity, Is.EqualTo(new[] { true, false }));

            Assert.IsFalse(_controller.Press(), "a commit that failed needs a reconnect");
            Assert.That(_controller.BlockedReason, Is.EqualTo("ptt_commit_timeout"));
        }

        // The room ends the wait for the answer with its own snake_case reason, which the controller reports as is.
        [TestCase("llm_no_response")]
        [TestCase("moderation_flagged")]
        [TestCase("session_error")]
        public void ANoticeThatNoAnswerIsComing_EndsTheWaitWithTheRoomsReason(string outcome)
        {
            PttTestRoom coordinator = _pttRoom.Reset();
            Assert.IsTrue(_controller.Press());
            Assert.IsTrue(_controller.Release());

            coordinator.ObserveOutcome(null, outcome);

            Assert.That(_controller.State, Is.EqualTo(PttState.Idle));
            Assert.That(_controller.IsAwaitingTurnCompletion, Is.False);
            Assert.That(_controller.BlockedReason, Is.EqualTo(outcome));
        }

        [Test]
        public void AWaitThatHearsNothing_EndsWithBotTurnTimeout()
        {
            const int timeoutMs = 7000;
            _options.PushToTalkPolicy.TurnCompletionTimeoutMs = timeoutMs;
            PttTestRoom.Apply(_room, _options);
            _pttRoom.Reset(
                delay: (ms, ct) => ms == timeoutMs ? Task.CompletedTask : Task.Delay(Timeout.Infinite, ct));

            Assert.IsTrue(_controller.Press());
            Assert.IsTrue(_controller.Release());

            Assert.That(_controller.State, Is.EqualTo(PttState.Idle));
            Assert.That(_controller.BlockedReason, Is.EqualTo("bot_turn_timeout"));
        }

        [Test]
        public void Release_WithoutPress_DoesNotEndTheTurn()
        {
            Assert.IsFalse(_controller.Release());

            Assert.That(_room.PttState, Is.EqualTo(PttState.Idle));
        }

        [Test]
        public void Press_WhenTheManagerHasNoRoomManager_IsRefused()
        {
            // The manager reports the missing room as an error, which must not fail this test.
            using QuietConsole quiet = QuietConsole.HideAll();
            var managerObject = new GameObject("ConvaiManager without a room");
            _createdObjects.Add(managerObject);
            var freshControllerObject = new GameObject("Unbound push-to-talk");
            _createdObjects.Add(freshControllerObject);
            _controller = freshControllerObject.AddComponent<ConvaiPushToTalkController>();
            _controller.InjectForTests(managerObject.AddComponent<ConvaiManager>(), _eventHub,
                () => TurnTakingOptionsResolver.ResolveFromSource(_options));

            Assert.IsFalse(_controller.Press());

            Assert.That(_controller.BlockedReason, Does.Contain("ConvaiRoomManager"));
            Assert.That(_controller.IsPressed, Is.False);
        }

        [Test]
        public void AControllerDisabledWhileItsReleaseIsCommitted_IsStillSeenByTheRoom()
        {
            _pttRoom.Reset(
                (id, participant, ct) => new TaskCompletionSource<PttCommitResult>().Task);
            SetPrivateField(_room, "_turnTakingOptions", _options);
            Assert.IsTrue(_controller.Press());

            // Play Mode stand-in: Edit Mode never calls OnDisable for this component.
            InvokePrivateMethod(_controller, "OnDisable");

            Assert.That(_room.PttState, Is.EqualTo(PttState.AwaitingCommit));
            Assert.That(_room.PushToTalk.IsUtteranceInProgress, Is.True);
        }

        [Test]
        public void AControllerBoundBeforeItsRoomExists_RegistersWhenItFirstPresses()
        {
            // Binding before the room exists makes the manager report the missing room as an error.
            using QuietConsole quiet = QuietConsole.HideAll();
            var managerObject = new GameObject("ConvaiManager added before its room");
            _createdObjects.Add(managerObject);
            var controllerObject = new GameObject("Early ConvaiPushToTalkController");
            _createdObjects.Add(controllerObject);
            var controller = controllerObject.AddComponent<ConvaiPushToTalkController>();
            controller.InjectForTests(managerObject.AddComponent<ConvaiManager>(), _eventHub,
                () => TurnTakingOptionsResolver.ResolveFromSource(_options));
            controller.SetTargetCharacterIdForTests("character-1");

            var room = managerObject.AddComponent<ConvaiRoomManager>();
            PttTestRoom.Connect(room, _options);
            SetPrivateField(room, "_turnTakingOptions", _options);
            Assert.That(room.PushToTalk.IsUtteranceInProgress, Is.False);

            Assert.IsTrue(controller.Press(), controller.BlockedReason);

            Assert.That(room.PushToTalk.IsUtteranceInProgress, Is.True);
        }

        [Test]
        public void ConversationInputModeTransition_WhilePressed_ReleasesThePressAndEndsTheTurn()
        {
            Assert.IsTrue(_controller.Press());

            bool prepared = _controller.PrepareForConversationInputModeTransition(
                TurnTakingOptionsResolver.ResolveFromSource(TurnTakingOptions.CreateHandsFreeDefault()),
                "test:handsfree-switch");

            Assert.That(prepared, Is.True);
            Assert.That(_controller.IsPressed, Is.False);
            Assert.That(_room.PttState, Is.EqualTo(PttState.Idle), "the committed turn is cleared for the new mode");
            Assert.That(_controller.BlockedReason, Is.EqualTo("test:handsfree-switch"));
        }

        [Test]
        public void ConversationInputModeTransition_WhileTheReleaseIsCommitting_IsRefused()
        {
            var commit = new TaskCompletionSource<PttCommitResult>();
            _pttRoom.Reset((id, participant, ct) => commit.Task);
            Assert.IsTrue(_controller.Press());

            bool prepared = _controller.PrepareForConversationInputModeTransition(
                TurnTakingOptionsResolver.ResolveFromSource(TurnTakingOptions.CreateHandsFreeDefault()),
                "test:handsfree-switch");

            Assert.That(prepared, Is.False);
            Assert.That(_controller.IsPressed, Is.False, "the held press was released into the commit");
            Assert.That(_room.PttState, Is.EqualTo(PttState.AwaitingCommit));
            Assert.That(_controller.BlockedReason, Does.Contain("finishing"));
            commit.SetResult(new PttCommitResult(_room.PttReleaseId, PttCommitStatus.Committed));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TargetRouting_WhileTheReleaseIsCommitting_IsRefused(bool preservesCurrentTurnBoundary)
        {
            var commit = new TaskCompletionSource<PttCommitResult>();
            _pttRoom.Reset((id, participant, ct) => commit.Task);
            Assert.IsTrue(_controller.Press());
            Assert.IsTrue(_controller.Release());

            bool prepared = _controller.PrepareForConversationTargetRouting("test:route-while-committing",
                preservesCurrentTurnBoundary);

            Assert.That(prepared, Is.False);
            Assert.That(_room.PttState, Is.EqualTo(PttState.AwaitingCommit));
            Assert.That(_controller.ActiveTargetCharacterId, Is.EqualTo("character-1"), "the target is kept");
            Assert.That(_controller.BlockedReason, Does.Contain("finishing"));
            commit.SetResult(new PttCommitResult(_room.PttReleaseId, PttCommitStatus.Committed));
        }

        // Routing to the character that is already the target keeps the wait for its answer standing.
        [Test]
        public void PreparedRoutingWithoutCanonicalMove_KeepsTheWaitForTheAnswer()
        {
            _options.PushToTalkPolicy.InterruptBotOnPress = false;
            _options.PushToTalkPolicy.RequireTurnCompletionBeforeNextPress = true;
            PttTestRoom.Apply(_room, _options);
            Assert.IsTrue(_controller.Press());
            Assert.IsTrue(_controller.Release());

            bool prepared = _controller.PrepareForConversationTargetRouting(
                "test:no-op-target",
                preservesCurrentTurnBoundary: true);

            Assert.That(prepared, Is.True);
            Assert.That(_room.PttState, Is.EqualTo(PttState.AwaitingBotTurn));
            Assert.That(_controller.Press(), Is.False,
                "with the interrupt off, the wait still refuses the next press");
        }

        [Test]
        public void CanonicalTargetMove_EndsThePreviousCharactersWait()
        {
            _options.PushToTalkPolicy.InterruptBotOnPress = false;
            _options.PushToTalkPolicy.RequireTurnCompletionBeforeNextPress = true;
            PttTestRoom.Apply(_room, _options);
            Assert.IsTrue(_controller.Press());
            Assert.IsTrue(_controller.Release());
            _controller.PrepareForConversationTargetRouting(
                "test:target-send",
                preservesCurrentTurnBoundary: true);

            Assert.That(_room.PttState, Is.EqualTo(PttState.AwaitingBotTurn), "a request alone keeps the wait");

            _controller.CommitConversationTargetChange("test:target-confirmed");

            Assert.That(_room.PttState, Is.EqualTo(PttState.Idle),
                "Only an authoritative move may end the previous character's wait.");
            Assert.That(_controller.ActiveTargetCharacterId, Is.Empty);
            Assert.That(_controller.BlockedReason, Is.EqualTo("test:target-confirmed"));
        }

        /// <summary>
        ///     While the application holds the player's speech, a press must be refused before it
        ///     sends anything: a backend STT toggle followed by a held microphone leaves the service
        ///     listening to silence with no press to close it.
        /// </summary>
        [Test]
        public void Press_WhilePlayerSpeechIsHeld_IsRefusedWithoutTouchingTheService()
        {
            bool held = true;
            _controller.SetPlayerSpeechHeldProviderForTests(() => held);

            Assert.IsFalse(_controller.Press());

            Assert.That(_controller.IsPressed, Is.False);
            Assert.That(_controller.BlockedReason, Is.Not.Empty);
            Assert.That(_room.PttState, Is.EqualTo(PttState.Idle), "A refused press opens no capture.");

            held = false;
            Assert.IsTrue(_controller.Press(), "Releasing the hold makes the next press ordinary again.");
        }

        /// <summary>
        ///     A text-only session (<c>LocalAudioPolicy.AllowMicrophone</c> off, or
        ///     <c>ConvaiRoomManager.SetMicrophoneAllowed(false)</c>) refuses a press before it sends
        ///     anything: backend speech recognition turned on and a held control shown over a microphone
        ///     that never opens would leave the service listening to nothing.
        /// </summary>
        [Test]
        public void Press_InATextOnlySession_IsRefusedWithoutTouchingTheService()
        {
            _options.LocalAudioPolicy.AllowMicrophone = false;

            Assert.IsFalse(_controller.Press());

            Assert.That(_controller.IsPressed, Is.False);
            Assert.That(_controller.BlockedReason, Does.Contain("text-only"));
            Assert.That(_room.PttState, Is.EqualTo(PttState.Idle), "A refused press opens no capture.");

            _options.LocalAudioPolicy.AllowMicrophone = true;
            Assert.IsTrue(_controller.Press(), "Allowing the microphone makes the next press ordinary again.");
        }

        /// <summary>
        ///     The room is what forbids the microphone, so it has to reach the press a controller is holding.
        /// </summary>
        [Test]
        public void TheRoomForbiddingTheMicrophone_EndsAHeldPress()
        {
            Assert.IsTrue(_controller.Press());

            _room.SetMicrophoneAllowed(false);

            Assert.That(_controller.IsPressed, Is.False);
            Assert.That(_room.PttState, Is.Not.EqualTo(PttState.Capturing), "The press was released.");
        }

        /// <summary>
        ///     Holding the talk control publishes a local rising edge, and every path that drops
        ///     the press has to publish the falling one.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         <see cref="ConvaiPushToTalkController.Release" /> refuses to run once
        ///         <c>IsPressed</c> is false, so a press cleared quietly by one of these paths is
        ///         never followed by a falling edge from anywhere: the player's physical release is
        ///         rejected, and every listener goes on believing the control is held. Routing is
        ///         the visible case — the button is still down while the conversation moves, and
        ///         the character it moves to reads as being addressed.
        ///     </para>
        /// </remarks>
        [Test]
        public void RoutingAwayWhileHeld_LetsGoOfThePress()
        {
            var activity = new List<bool>();
            _eventHub.Subscribe<LocalPlayerActivityChanged>(e => activity.Add(e.IsActive));

            Assert.IsTrue(_controller.Press());
            Assert.That(activity, Is.EqualTo(new[] { true }));

            _controller.PrepareForConversationTargetRouting("test:route-away-while-held");

            Assert.That(activity, Is.EqualTo(new[] { true, false }),
                "The conversation moved while the button was down; the hold has to end with it.");
            Assert.That(_controller.Release(), Is.False,
                "And nothing else will say it: the physical release is refused from here.");
        }

        [TestCase(SessionState.Disconnected)]
        [TestCase(SessionState.Error)]
        public void SessionEndingWhileHeld_LetsGoOfThePress(SessionState terminalState)
        {
            var activity = new List<bool>();
            _eventHub.Subscribe<LocalPlayerActivityChanged>(e => activity.Add(e.IsActive));

            Assert.IsTrue(_controller.Press());
            Assert.That(activity, Is.EqualTo(new[] { true }));

            _eventHub.Publish(SessionStateChanged.Create(
                SessionState.Connected,
                terminalState,
                "mock-session"));

            Assert.That(activity, Is.EqualTo(new[] { true, false }),
                "A session that ends under a held button still ends the hold.");
            Assert.That(_controller.ActiveTargetCharacterId, Is.Empty);
        }

        /// <summary>
        ///     A key let go while another window has the focus is never seen, so a press ends when the focus
        ///     goes unless its caller said it sees the control without focus.
        /// </summary>
        [Test]
        public void FocusLostWhileHeld_ReleasesAnOrdinaryPress()
        {
            var activity = new List<bool>();
            _eventHub.Subscribe<LocalPlayerActivityChanged>(e => activity.Add(e.IsActive));
            Assert.IsTrue(_controller.Press());

            InvokePrivateMethod(_controller, "OnApplicationFocus", false);

            Assert.That(_controller.IsPressed, Is.False);
            Assert.That(activity, Is.EqualTo(new[] { true, false }));
            Assert.That(_room.PttState, Is.EqualTo(PttState.AwaitingBotTurn), "The focus loss released the press.");
        }

        [Test]
        public void FocusLostWhileHeld_ReleasesAPressMadeThroughSetPressed()
        {
            Assert.IsTrue(_controller.SetPressed(true));

            InvokePrivateMethod(_controller, "OnApplicationFocus", false);

            Assert.That(_controller.IsPressed, Is.False);
        }

        /// <summary>
        ///     A host that holds the talk key from outside the application (a global hotkey, while another
        ///     window has the focus) ends its own press: the focus going must not send the turn for it.
        /// </summary>
        [Test]
        public void FocusLostWhileHeld_LeavesAPressItsCallerKeeps_UntilTheCallerReleasesIt()
        {
            var activity = new List<bool>();
            _eventHub.Subscribe<LocalPlayerActivityChanged>(e => activity.Add(e.IsActive));
            Assert.IsTrue(_controller.Press(keepThroughFocusLoss: true));

            InvokePrivateMethod(_controller, "OnApplicationFocus", false);
            InvokePrivateMethod(_controller, "OnApplicationFocus", true);
            InvokePrivateMethod(_controller, "OnApplicationFocus", false);

            Assert.That(_controller.IsPressed, Is.True, "The caller's key is still down.");
            Assert.That(activity, Is.EqualTo(new[] { true }));
            Assert.That(_room.PttState, Is.EqualTo(PttState.Capturing), "The turn was not sent.");

            Assert.IsTrue(_controller.Release(), "The caller still ends the press itself.");

            Assert.That(activity, Is.EqualTo(new[] { true, false }));
            Assert.That(_room.PttState, Is.EqualTo(PttState.AwaitingBotTurn));
        }

        /// <summary>
        ///     A paused application captures nothing, so a pause ends the press whatever its caller asked for.
        /// </summary>
        [Test]
        public void ApplicationPausedWhileHeld_ReleasesAPressItsCallerKeepsThroughFocusLoss()
        {
            Assert.IsTrue(_controller.Press(keepThroughFocusLoss: true));

            InvokePrivateMethod(_controller, "OnApplicationPause", true);

            Assert.That(_controller.IsPressed, Is.False);
            Assert.That(_room.PttState, Is.EqualTo(PttState.AwaitingBotTurn));
        }

        /// <summary>
        ///     Keeping a press through a focus loss is a choice about that press. Left standing, it would keep
        ///     the next one too, whose key the application cannot see let go: an open microphone nobody ends.
        /// </summary>
        [TestCase("release")]
        [TestCase("routing")]
        [TestCase("input-mode")]
        [TestCase("disable")]
        [TestCase("disconnect")]
        public void KeepingAPressThroughFocusLoss_EndsWithThatPress(string howThePressEnds)
        {
            // The next press starts while the room still waits for the first one's answer.
            _options.PushToTalkPolicy.InterruptBotOnPress = false;
            _options.PushToTalkPolicy.RequireTurnCompletionBeforeNextPress = false;
            PttTestRoom.Apply(_room, _options);
            Assert.IsTrue(_controller.Press(keepThroughFocusLoss: true));

            switch (howThePressEnds)
            {
                case "release":
                    Assert.IsTrue(_controller.Release());
                    break;
                case "routing":
                    _controller.PrepareForConversationTargetRouting("test:route-away-while-kept");
                    break;
                case "input-mode":
                    _controller.PrepareForConversationInputModeTransition(
                        TurnTakingOptionsResolver.ResolveFromSource(_options), "test:mode-while-kept");
                    // The switch cleared the room's push-to-talk; the next press finds a new one.
                    _pttRoom.Reset();
                    break;
                case "disable":
                    InvokePrivateMethod(_controller, "OnDisable");
                    InvokePrivateMethod(_controller, "OnEnable");
                    break;
                case "disconnect":
                    _eventHub.Publish(SessionStateChanged.Create(
                        SessionState.Connected, SessionState.Disconnected, "mock-session"));
                    // A disconnect resets the room's push-to-talk, and the next connection's press finds a new one.
                    _pttRoom.Reset();
                    break;
            }

            Assert.That(_controller.IsPressed, Is.False);
            Assert.IsTrue(_controller.Press(), _controller.BlockedReason);

            InvokePrivateMethod(_controller, "OnApplicationFocus", false);

            Assert.That(_controller.IsPressed, Is.False, "The next press is an ordinary one.");
        }

        [Test]
        public void ARefusedSecondPress_DoesNotChangeWhetherTheHeldPressIsKept()
        {
            Assert.IsTrue(_controller.Press());
            Assert.IsFalse(_controller.Press(keepThroughFocusLoss: true), "A press is already held.");

            InvokePrivateMethod(_controller, "OnApplicationFocus", false);

            Assert.That(_controller.IsPressed, Is.False, "The held press was an ordinary one and stays one.");
        }

        [Test]
        public void ARefusedSecondPress_DoesNotEndTheKeepingOfTheHeldPress()
        {
            Assert.IsTrue(_controller.Press(keepThroughFocusLoss: true));
            Assert.IsFalse(_controller.Press(), "A press is already held.");

            InvokePrivateMethod(_controller, "OnApplicationFocus", false);

            Assert.That(_controller.IsPressed, Is.True);
        }

        [Test]
        public void RoomResetsSynthesizedIdleWithNoReason_KeepsTheBlockedReasonFromAnEarlierError()
        {
            _pttRoom.Reset((id, participant, ct) => Task.FromResult(
                new PttCommitResult(id, PttCommitStatus.Failed, reason: "bot_turn_timeout")));
            _controller.Press();
            _controller.Release();
            Assert.That(_controller.BlockedReason, Is.EqualTo("bot_turn_timeout"));

            // ResetPttSession clears the coordinator before publishing its synthetic Idle, so PttError
            // reads back empty; that must not overwrite the reason from the earlier Error.
            _room.PushToTalk.ResetPttSession();

            Assert.That(_controller.BlockedReason, Is.EqualTo("bot_turn_timeout"),
                "the reason must survive a reset's Idle notification until the next press");
        }

        [Test]
        public void AControllerDestroyedWhileHeld_NoLongerCountsAsAnUtteranceInProgress()
        {
            _room.UpdateConnectedSessionTurnTakingState(_options, TurnTakingOptionsResolver.ResolveFromSource(_options));
            Assert.IsTrue(_controller.Press(), _controller.BlockedReason);
            Assert.That(_room.PushToTalk.IsUtteranceInProgress, Is.True);

            Object.DestroyImmediate(_controller.gameObject);

            Assert.That(_room.PushToTalk.IsUtteranceInProgress, Is.False,
                "the room drops a destroyed controller even when it never unregistered");
            Assert.That(_room.PushToTalk.PrepareControllersForDisconnect(), Is.True);
        }

        [Test]
        public void RetryAfterTheRoomWasDestroyed_ReportsThatTheRoomIsUnavailable()
        {
            Object.DestroyImmediate(_room);
            var failure = Assert.ThrowsAsync<System.InvalidOperationException>(async () =>
                await _controller.RetryAsync().AsTask());
            Assert.That(failure.Message, Is.EqualTo("The conversation room is unavailable for Push To Talk."));
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"Missing private field {fieldName}.");
            field.SetValue(target, value);
        }

        private static void InvokePrivateMethod(object target, string methodName, params object[] arguments)
        {
            MethodInfo method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, $"Missing private method {methodName}.");
            method.Invoke(target, arguments);
        }
    }
}
