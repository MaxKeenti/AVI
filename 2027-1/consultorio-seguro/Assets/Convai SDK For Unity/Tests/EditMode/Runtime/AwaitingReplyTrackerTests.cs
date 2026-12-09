using System;
using System.Collections.Generic;
using System.Reflection;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Errors;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime.Facades;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     The room reports that the character the player is talking to owes them a reply, from the end
    ///     of their turn until the reply to it (the target's first reply opened after the turn) starts.
    /// </summary>
    internal sealed class AwaitingReplyTrackerTests
    {
        private const string Target = "character";

        private EventHub _hub;
        private List<bool> _changes;
        private double _now;
        private string _target;
        private long _latestTurn;
        private AwaitingReplyTracker _tracker;
        private PlayerConversationInput _input;

        [SetUp]
        public void SetUp()
        {
            _hub = new EventHub(new ImmediateUnityScheduler());
            _changes = new List<bool>();
            _now = 100d;
            _target = Target;
            _latestTurn = 100;
            _hub.Subscribe<AwaitingReplyChanged>(e => _changes.Add(e.IsAwaiting));
            _tracker = new AwaitingReplyTracker(() => _now, () => _target, () => _latestTurn);
            _tracker.Attach(_hub);
        }

        [TearDown]
        public void TearDown()
        {
            _input?.Reset();
            _tracker.Detach();
        }

        /// <summary>
        ///     A reply's turn id, <paramref name="afterLatest" /> turns after the latest one handed out when
        ///     the test began, in the format <see cref="CharacterResponseState" /> gives them.
        /// </summary>
        private static string Reply(int afterLatest) => $"participant:character-response-{100 + afterLatest:D6}";

        // The room publishes a usage limit as this SessionError, next to UsageLimitReached.
        private static SessionError UsageLimit(string characterId) =>
            SessionError.Create(SessionErrorCodes.ServerUsageLimitReached, "limit reached", isRecoverable: false,
                characterId: characterId);

        private void PlayerStarts() => _hub.Publish(PlayerSpeakingStateChanged.StartedSpeaking("session"));

        private void PlayerStops() => _hub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking("session"));

        private void AsrFinal(string text) =>
            _hub.Publish(PlayerTranscriptReceived.Create("player", "Player", text, TranscriptionPhase.AsrFinal));

        private void Interim(string text) =>
            _hub.Publish(PlayerTranscriptReceived.Create("player", "Player", text, TranscriptionPhase.Interim));

        private void ServerFinal(string text) =>
            _hub.Publish(FinalUserTranscriptionReceived.Create(text, SpeakerInfo.Empty));

        private void Speaks(string turnId, string character = Target) =>
            _hub.Publish(new CharacterSpeechStateChanged(character, true, DateTime.UtcNow, null, turnId));

        private void Completes(string turnId, string character = Target) =>
            _hub.Publish(CharacterTurnCompleted.Create(character, "participant", false, turnId: turnId));

        private void ToolCall(string turnId, CharacterToolCallStage stage, string id) =>
            _hub.Publish(CharacterToolCallChanged.Create(Target, "participant", turnId, stage, id, "lookup", "{}",
                null, false));

        private void PushToTalk(bool held) =>
            _hub.Publish(LocalPlayerActivityChanged.Create(held, LocalPlayerActivitySource.PushToTalk));

        /// <summary>A spoken turn, finished: the wait is on.</summary>
        private void AskAndFinish(string text = "What is this?")
        {
            PlayerStarts();
            AsrFinal(text);
            PlayerStops();
        }

        // --- When the wait starts ---------------------------------------------------------------------

        [Test]
        public void ASpokenTurn_StartsTheWaitOnceThePlayerHasFinished()
        {
            PlayerStarts();
            AsrFinal("What is this?");
            Assert.IsFalse(_tracker.IsAwaiting, "The player is still speaking.");

            PlayerStops();

            Assert.IsTrue(_tracker.IsAwaiting);
            Assert.That(_changes, Is.EqualTo(new[] { true }));
        }

        [Test]
        public void AFinalAtAPauseMidSentence_DoesNotStartTheWait()
        {
            PlayerStarts();
            AsrFinal("What is");
            AsrFinal("this thing");

            Assert.IsFalse(_tracker.IsAwaiting, "Hands-free reports a final per segment; the player is not done.");
        }

        [Test]
        public void ThePlayerGoingOn_ClearsTheWait_UntilTheyFinishAgain()
        {
            AskAndFinish("What is");

            PlayerStarts();
            Assert.IsFalse(_tracker.IsAwaiting, "The player is talking again; nothing is owed yet.");

            AsrFinal("this thing");
            PlayerStops();
            Assert.IsTrue(_tracker.IsAwaiting);
            Assert.That(_changes, Is.EqualTo(new[] { true, false, true }));
        }

        [Test]
        public void WithoutSpeechEvents_APauseShowsTheWait_UntilRecognitionGoesOn()
        {
            // Hands-free sessions whose service sends no speech start or stop: only recognition marks the
            // turn, so a final at a pause looks like the end of it until partial text shows otherwise.
            Interim("what is");
            AsrFinal("What is");
            Assert.IsTrue(_tracker.IsAwaiting);

            Interim("this");
            Assert.IsFalse(_tracker.IsAwaiting, "Recognition going on means the player is talking.");

            AsrFinal("this thing");
            Assert.IsTrue(_tracker.IsAwaiting);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ConversationInput_WithoutVadStartsAndStops_FinalStartsTheWait(bool processedFinal)
        {
            PlayerConversationInput input = CreateConversationInput();
            input.HandleTranscription(new UserTranscriptionPayload { Text = "what is", IsFinal = false });
            Final("What is");
            Assert.IsTrue(_tracker.IsAwaiting, "The production input infers a speech start from the interim.");

            input.HandleTranscription(new UserTranscriptionPayload { Text = "this", IsFinal = false });
            Assert.IsFalse(_tracker.IsAwaiting, "More recognition clears the wait.");
            Final("this thing");
            Assert.IsTrue(_tracker.IsAwaiting);
            Assert.That(_changes, Is.EqualTo(new[] { true, false, true }));

            void Final(string text)
            {
                if (processedFinal)
                    input.HandleProcessedFinal(new FinalUserTranscriptionPayload { Text = text });
                else
                    input.HandleTranscription(new UserTranscriptionPayload { Text = text, IsFinal = true });
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ConversationInput_WithVadStart_WaitsForItsStop(bool vadAfterInterim)
        {
            PlayerConversationInput input = CreateConversationInput();
            if (!vadAfterInterim) input.HandleStartedSpeaking();
            input.HandleTranscription(new UserTranscriptionPayload { Text = "what is", IsFinal = false });
            if (vadAfterInterim) input.HandleStartedSpeaking();
            input.HandleTranscription(new UserTranscriptionPayload { Text = "What is this?", IsFinal = true });

            Assert.IsFalse(_tracker.IsAwaiting, "An explicit VAD start takes precedence over an inferred start.");

            input.HandleStoppedSpeaking();
            Assert.IsTrue(_tracker.IsAwaiting);
            Assert.That(_changes, Is.EqualTo(new[] { true }));
        }

        [Test]
        public void ConversationInput_WithoutVad_StillWaitsForTheTalkButtonRelease()
        {
            PlayerConversationInput input = CreateConversationInput();
            PushToTalk(true);
            input.HandleTranscription(new UserTranscriptionPayload { Text = "what is", IsFinal = false });
            input.HandleTranscription(new UserTranscriptionPayload { Text = "What is this?", IsFinal = true });
            Assert.IsFalse(_tracker.IsAwaiting);

            PushToTalk(false);
            Assert.IsTrue(_tracker.IsAwaiting);
        }

        private PlayerConversationInput CreateConversationInput()
        {
            _input = new PlayerConversationInput(new TestPlayerSession(), new RecordingUnityScheduler(), _hub,
                TestLogger.Silent);
            return _input;
        }

        private sealed class TestPlayerSession : IPlayerSession
        {
            public string PlayerId => "player";
            public string PlayerName => "Player";
        }

        [Test]
        public void PartialRecognition_OpensATurn()
        {
            Interim("what is");
            AsrFinal("What is this?");

            Assert.IsTrue(_tracker.IsAwaiting, "A service that sent no speech start still opened a turn.");
        }

        [Test]
        public void AnEmptyFinal_DoesNotStartTheWait()
        {
            PlayerStarts();
            AsrFinal("   ");
            PlayerStops();

            Assert.IsFalse(_tracker.IsAwaiting, "A silent turn earns no reply.");
        }

        [Test]
        public void AFinalWhileTheTalkButtonIsHeld_WaitsForTheRelease()
        {
            PushToTalk(true);
            AsrFinal("First half");
            Assert.IsFalse(_tracker.IsAwaiting, "The player is still holding the button.");

            PushToTalk(false);

            Assert.IsTrue(_tracker.IsAwaiting);
        }

        [Test]
        public void ASilentPress_StartsNoWait()
        {
            PushToTalk(true);
            PushToTalk(false);

            Assert.IsFalse(_tracker.IsAwaiting);
        }

        [Test]
        public void ATypedMessage_StartsTheWaitWhenSent()
        {
            _tracker.BeginTypedTurn();
            Assert.IsTrue(_tracker.IsAwaiting);

            Speaks(Reply(1));
            Assert.IsFalse(_tracker.IsAwaiting);
        }

        [Test]
        public void AnAnswerThatStartsBeforeThePlayerFinishes_StartsNoWait()
        {
            PlayerStarts();
            Speaks(Reply(1));
            AsrFinal("What is this?");
            PlayerStops();

            Assert.IsFalse(_tracker.IsAwaiting);
            Assert.IsEmpty(_changes, "The reply was already under way; there was nothing to think about.");
        }

        [Test]
        public void ALateFinalAfterTheAnswer_StartsNoWait()
        {
            AskAndFinish();
            Speaks(Reply(1));

            ServerFinal("What is this?");

            Assert.That(_changes, Is.EqualTo(new[] { true, false }));
        }

        // --- The answer ---------------------------------------------------------------------------------

        [Test]
        public void TheAnswersFirstSpeech_EndsTheWait()
        {
            AskAndFinish();

            Speaks(Reply(1));

            Assert.IsFalse(_tracker.IsAwaiting);
        }

        [Test]
        public void TheAnswerCompletingWithoutSpeech_EndsTheWait()
        {
            AskAndFinish();

            Completes(Reply(1));

            Assert.IsFalse(_tracker.IsAwaiting, "With character speech off the completion is the answer.");
        }

        [Test]
        public void AReplyOpenedBeforeTheTurn_IsNotTheAnswer()
        {
            AskAndFinish();

            Speaks(Reply(0));
            Completes(Reply(0));

            Assert.IsTrue(_tracker.IsAwaiting,
                "An earlier reply resuming or completing (an interrupted one closed late) is not the answer.");
        }

        [Test]
        public void OnceBound_OnlyTheAnswerCounts()
        {
            AskAndFinish();
            ToolCall(Reply(1), CharacterToolCallStage.InProgress, "tool-1");

            Speaks(Reply(2));
            Assert.IsTrue(_tracker.IsAwaiting, "The answer is the reply calling the tool.");

            Completes(Reply(1));
            Assert.IsFalse(_tracker.IsAwaiting);
        }

        [Test]
        public void AToolCallRound_DoesNotEndTheWait_AndHoldsTheDeadline()
        {
            AskAndFinish();
            ToolCall(Reply(1), CharacterToolCallStage.InProgress, "tool-1");

            _now += AwaitingReplyTracker.TimeoutSeconds + 5;
            _tracker.Tick();
            Assert.IsTrue(_tracker.IsAwaiting, "The answer is still working while its tool runs.");

            ToolCall(Reply(1), CharacterToolCallStage.Stopped, "tool-1");
            _now += AwaitingReplyTracker.TimeoutSeconds - 1;
            _tracker.Tick();
            Assert.IsTrue(_tracker.IsAwaiting, "The deadline restarts when the last tool returns.");

            _now += 2;
            _tracker.Tick();
            Assert.IsFalse(_tracker.IsAwaiting);
        }

        [Test]
        public void AnotherCharacter_NeitherAnswersNorEndsTheWait()
        {
            AskAndFinish();

            Speaks(Reply(1), "someone-else");
            Completes(Reply(1), "someone-else");
            _hub.Publish(LlmNoResponseReceived.Create("someone-else", "participant", "nothing"));
            _hub.Publish(ModerationResponseReceived.Create(true, "Hello", "flagged", "someone-else"));
            _hub.Publish(SessionError.Create(SessionErrorCodes.ServerFatalError, "pipeline failed",
                characterId: "someone-else"));
            _hub.Publish(UsageLimit("someone-else"));

            Assert.IsTrue(_tracker.IsAwaiting, "Only the character the player is talking to answers.");

            Speaks(Reply(2));
            Assert.IsFalse(_tracker.IsAwaiting);
        }

        [Test]
        public void WithNoTargetKnown_AnyCharacterAnswers()
        {
            _target = null;
            AskAndFinish();

            Speaks(Reply(1), "someone-else");

            Assert.IsFalse(_tracker.IsAwaiting);
        }

        [Test]
        public void EachChange_IsPublishedOnTheHub_NamingTheTarget()
        {
            var published = new List<AwaitingReplyChanged>();
            SubscriptionToken token = _hub.Subscribe<AwaitingReplyChanged>(published.Add);

            AskAndFinish();
            Speaks(Reply(1));
            _target = "  ";
            AskAndFinish();
            _tracker.Detach();
            _hub.Unsubscribe(token);

            Assert.That(published.ConvertAll(e => (e.CharacterId, e.IsAwaiting)), Is.EqualTo(new[]
            {
                (Target, true), (Target, false),
                ((string)null, true),
                ((string)null, false) // Detaching ends the wait on the hub too.
            }));
        }

        [Test]
        public void AddingToAnUnansweredTurn_KeepsItsAnswer()
        {
            AskAndFinish("First question");
            _latestTurn = 101; // The answer to it has opened, not yet spoken.
            PlayerStarts();
            AsrFinal("and another thing");
            PlayerStops();
            Assert.IsTrue(_tracker.IsAwaiting, "Still the same unanswered question.");

            Speaks(Reply(1));
            Assert.IsFalse(_tracker.IsAwaiting, "A reply opened between the two turns still answers the first.");
        }

        [Test]
        public void AReplyCutOffUnspokenByThePlayerGoingOn_IsNotTheAnswer()
        {
            AskAndFinish("What is");
            _latestTurn = 101; // The service took the pause for the end and opened a reply.

            PlayerStarts();
            Completes(Reply(1)); // The player went on before it spoke; the service dropped it.
            Assert.IsFalse(_tracker.IsAwaiting, "The player is still talking.");

            AsrFinal("this thing");
            PlayerStops();
            Assert.IsTrue(_tracker.IsAwaiting, "The reply to the whole turn is still owed.");

            Speaks(Reply(2));
            Assert.IsFalse(_tracker.IsAwaiting);
        }

        [Test]
        public void AReplyThatClosedUnspokenBeforeThePlayerWentOn_LeavesTheNextTurnItsWait()
        {
            AskAndFinish("What is");
            Completes(Reply(1)); // Closed before any sign of the player going on reached the room.
            _latestTurn = 101;

            PlayerStarts();
            AsrFinal("this thing");
            PlayerStops();
            Assert.IsTrue(_tracker.IsAwaiting);

            Speaks(Reply(2));
            Assert.IsFalse(_tracker.IsAwaiting);
        }

        // --- Other endings ------------------------------------------------------------------------------

        [Test]
        public void NoReplyFromTheTarget_EndsTheWait()
        {
            AskAndFinish();

            _hub.Publish(LlmNoResponseReceived.Create(Target, "participant", "nothing to say"));

            Assert.IsFalse(_tracker.IsAwaiting);
        }

        [Test]
        public void AFlaggedInput_EndsTheWait_AndAnUnflaggedOneDoesNot()
        {
            AskAndFinish();

            _hub.Publish(ModerationResponseReceived.Create(false, "Hello", string.Empty));
            Assert.IsTrue(_tracker.IsAwaiting);

            _hub.Publish(ModerationResponseReceived.Create(true, "Hello", "flagged"));
            Assert.IsFalse(_tracker.IsAwaiting);
        }

        [Test]
        public void ARecoverableError_DoesNotEndTheWait_AndANonRecoverableOneDoes()
        {
            AskAndFinish();

            _hub.Publish(SessionError.Create(SessionErrorCodes.ServerError, "pipeline hiccup", isRecoverable: true));
            Assert.IsTrue(_tracker.IsAwaiting, "The server still finishes the turn after a recoverable error.");

            _hub.Publish(SessionError.Create(SessionErrorCodes.ServerFatalError, "pipeline failed"));
            Assert.IsFalse(_tracker.IsAwaiting);
        }

        [Test]
        public void ANonRecoverableErrorThatIsNotTheServers_DoesNotEndTheWait()
        {
            AskAndFinish();

            _hub.Publish(SessionError.Create("lipsync.contract_conflict", "conflict", isRecoverable: false));
            _hub.Publish(SessionError.Create(SessionErrorCodes.AudioMicUnavailable, "no microphone",
                isRecoverable: false));

            Assert.IsTrue(_tracker.IsAwaiting, "Push-to-talk and this wait end on the same errors.");
        }

        [Test]
        public void TheTargetsFlagErrorOrUsageLimit_EndsTheWait()
        {
            AskAndFinish();
            Assert.IsTrue(_tracker.IsAwaiting);
            _hub.Publish(ModerationResponseReceived.Create(true, "Hello", "flagged", Target));
            Assert.IsFalse(_tracker.IsAwaiting, "A flagged input.");

            AskAndFinish();
            Assert.IsTrue(_tracker.IsAwaiting);
            _hub.Publish(SessionError.Create(SessionErrorCodes.ServerFatalError, "pipeline failed",
                characterId: Target));
            Assert.IsFalse(_tracker.IsAwaiting, "A non-recoverable error.");

            AskAndFinish();
            Assert.IsTrue(_tracker.IsAwaiting);
            _hub.Publish(UsageLimit(Target));
            Assert.IsFalse(_tracker.IsAwaiting, "A usage limit.");
        }

        [Test]
        public void AUsageLimit_EndsTheWait_EvenIfMarkedRecoverable()
        {
            AskAndFinish();

            _hub.Publish(SessionError.Create(SessionErrorCodes.ServerUsageLimitReached, "limit reached",
                isRecoverable: true));

            Assert.IsFalse(_tracker.IsAwaiting);
        }

        [Test]
        public void AnAnswerWithNoSign_IsGivenUpOnAtTheDeadline()
        {
            AskAndFinish();

            _now += AwaitingReplyTracker.TimeoutSeconds - 0.01;
            _tracker.Tick();
            Assert.IsTrue(_tracker.IsAwaiting);

            _now += 0.02;
            _tracker.Tick();
            Assert.IsFalse(_tracker.IsAwaiting, "A reply the service dropped must not leave the interface thinking.");
        }

        [Test]
        public void Reset_EndsTheWait_AndForgetsTheTurn()
        {
            AskAndFinish();
            _tracker.Reset();
            Assert.IsFalse(_tracker.IsAwaiting);

            PlayerStarts();
            _tracker.Reset();
            ServerFinal("From the old session");
            Assert.IsFalse(_tracker.IsAwaiting, "A turn opened before the reset is not owed a reply after it.");
        }

        // --- Lifecycle ----------------------------------------------------------------------------------

        [Test]
        public void AfterDetach_EventsAreIgnored()
        {
            _tracker.Detach();

            AskAndFinish();

            Assert.IsFalse(_tracker.IsAwaiting);
            Assert.IsEmpty(_changes);
        }

        [Test]
        public void AttachingToTheSameHubAgain_DoesNotReportTwice()
        {
            _tracker.Attach(_hub);

            AskAndFinish();

            Assert.That(_changes, Is.EqualTo(new[] { true }));
        }

        [Test]
        public void AttachingToAnotherHub_LeavesTheFirst()
        {
            var other = new EventHub(new ImmediateUnityScheduler());
            _tracker.Attach(other);

            AskAndFinish();
            Assert.IsFalse(_tracker.IsAwaiting);

            other.Publish(PlayerSpeakingStateChanged.StartedSpeaking("session"));
            other.Publish(FinalUserTranscriptionReceived.Create("On the new hub", SpeakerInfo.Empty));
            other.Publish(PlayerSpeakingStateChanged.StoppedSpeaking("session"));
            Assert.IsTrue(_tracker.IsAwaiting);
        }
    }

    /// <summary>The room manager exposes the wait, and a session that goes down takes it with it.</summary>
    internal sealed class AwaitingReplyRoomManagerTests
    {
        private GameObject _go;

        [TearDown]
        public void TearDown()
        {
            if (_go != null) Object.DestroyImmediate(_go);
        }

        private (ConvaiRoomManager, EventHub) CreateRoomManager(string name)
        {
            _go = new GameObject(name);
            var roomManager = _go.AddComponent<ConvaiRoomManager>();
            var hub = new EventHub(new ImmediateUnityScheduler());
            Set(roomManager, "_eventHub", hub);
            Invoke(roomManager, "AttachRuntimeEventBridges");
            return (roomManager, hub);
        }

        private static void AskAndFinish(EventHub hub, string text)
        {
            hub.Publish(PlayerSpeakingStateChanged.StartedSpeaking("session"));
            hub.Publish(FinalUserTranscriptionReceived.Create(text, SpeakerInfo.Empty));
            hub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking("session"));
        }

        [Test]
        public void TheRoomManager_ReportsTheWait_AndClearsItWhenTheSessionLeavesConnected()
        {
            (ConvaiRoomManager roomManager, EventHub hub) = CreateRoomManager("RoomManager-awaiting-reply");
            var changes = new List<bool>();
            using var events = new ConvaiEvents(hub);
            events.OnAwaitingReplyChanged += changes.Add;

            AskAndFinish(hub, "What is this?");
            Assert.IsTrue(roomManager.IsAwaitingReply);

            Invoke(roomManager, "HandleCoordinatorStateChanged",
                SessionStateChanged.Create(SessionState.Connected, SessionState.Disconnected, "session"));

            Assert.IsFalse(roomManager.IsAwaitingReply, "Nothing is owed a reply once the session is gone.");
            Assert.That(changes, Is.EqualTo(new[] { true, false }));

            Invoke(roomManager, "DetachRuntimeEventBridges");
            AskAndFinish(hub, "After detach");
            Assert.IsFalse(roomManager.IsAwaitingReply);
        }

        [Test]
        public void DisposingTheComposition_EndsTheWait()
        {
            (ConvaiRoomManager roomManager, EventHub hub) = CreateRoomManager("RoomManager-awaiting-reply-dispose");
            AskAndFinish(hub, "What is this?");

            roomManager.DisposeCurrentComposition();

            Assert.IsFalse(roomManager.IsAwaitingReply);
        }

        [Test]
        public void ATypedMessageThatIsNotSent_DoesNotStartTheWait()
        {
            (ConvaiRoomManager roomManager, _) = CreateRoomManager("RoomManager-awaiting-reply-text");

            Assert.IsFalse(roomManager.TrySendText("Hello", out string refusal));
            StringAssert.Contains("not connected", refusal);
            Assert.IsFalse(roomManager.IsAwaitingReply, "Not connected: the message was refused, nothing is owed.");
        }

        private static void Set(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"Missing private field {name}.");
            field.SetValue(target, value);
        }

        private static void Invoke(object target, string name, params object[] args)
        {
            MethodInfo method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, $"Missing private method {name}.");
            method.Invoke(target, args.Length == 0 ? null : args);
        }
    }
}
