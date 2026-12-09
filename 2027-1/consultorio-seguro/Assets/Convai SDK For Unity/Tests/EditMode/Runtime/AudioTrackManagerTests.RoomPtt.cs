using System;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.EventSystem;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>Room push-to-talk outcome wiring, driven through the room manager's event bridges.</summary>
    public partial class AudioTrackManagerTests
    {
        [Test]
        public async Task BeginPttCapture_ForwardsLlmNoResponseToObserveOutcome()
        {
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            ConvaiRoomManager room = CreateRoomWithPtt(eventHub);
            PttTestRoom coordinator = await PressAndReleaseUnderTestControlAsync(room);

            eventHub.Publish(LlmNoResponseReceived.Create("character-1", "participant-1", "abstain"));

            Assert.That(coordinator.State, Is.EqualTo(PttState.Idle));
            Assert.That(coordinator.Error, Is.EqualTo("llm_no_response"));
        }

        [Test]
        public async Task BeginPttCapture_ForwardsFlaggedModerationOnly_ToObserveOutcome()
        {
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            ConvaiRoomManager room = CreateRoomWithPtt(eventHub);
            PttTestRoom coordinator = await PressAndReleaseUnderTestControlAsync(room);

            eventHub.Publish(ModerationResponseReceived.Create(false, "player input", string.Empty));
            Assert.That(coordinator.State, Is.EqualTo(PttState.AwaitingBotTurn),
                "an unflagged moderation notice must not end the wait");

            eventHub.Publish(ModerationResponseReceived.Create(true, "player input", "flagged",
                "character-2", "participant-2"));
            Assert.That(coordinator.State, Is.EqualTo(PttState.AwaitingBotTurn),
                "another character's moderation notice must not end the wait");

            eventHub.Publish(ModerationResponseReceived.Create(true, "player input", "flagged",
                "character-1", "participant-1"));
            Assert.That(coordinator.State, Is.EqualTo(PttState.Idle));
            Assert.That(coordinator.Error, Is.EqualTo("moderation_flagged"));
        }

        [Test]
        public async Task BeginPttCapture_ForwardsServerSessionErrorToObserveOutcome()
        {
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            ConvaiRoomManager room = CreateRoomWithPtt(eventHub);
            PttTestRoom coordinator = await PressAndReleaseUnderTestControlAsync(room);

            eventHub.Publish(SessionError.Create(SessionErrorCodes.ServerFatalError, "pipeline down",
                characterId: "character-2", participantId: "participant-2"));
            Assert.That(coordinator.State, Is.EqualTo(PttState.AwaitingBotTurn),
                "another character's error must not end the wait");

            eventHub.Publish(SessionError.Create(SessionErrorCodes.ServerFatalError, "pipeline down"));

            Assert.That(coordinator.State, Is.EqualTo(PttState.Idle));
            Assert.That(coordinator.Error, Is.EqualTo("session_error"));
        }

        [Test]
        public async Task BeginPttCapture_AnotherCharactersModerationOrSessionError_DoesNotEndTheWait()
        {
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            ConvaiRoomManager room = CreateRoomWithPtt(eventHub);
            PttTestRoom coordinator = await PressAndReleaseUnderTestControlAsync(room);

            eventHub.Publish(ModerationResponseReceived.Create(true, "player input", "flagged", "character-2",
                "participant-2"));
            eventHub.Publish(SessionError.Create(SessionErrorCodes.ServerFatalError, "pipeline down",
                characterId: "character-2", participantId: "participant-2"));
            Assert.That(coordinator.State, Is.EqualTo(PttState.AwaitingBotTurn));

            eventHub.Publish(ModerationResponseReceived.Create(true, "player input", "flagged", "character-1",
                "participant-1"));
            Assert.That(coordinator.State, Is.EqualTo(PttState.Idle));
            Assert.That(coordinator.Error, Is.EqualTo("moderation_flagged"));
        }

        [Test]
        public async Task BeginPttCapture_ForwardsTheTargetsToolCallsToObserveToolCall()
        {
            var eventHub = new EventHub(new ImmediateUnityScheduler());
            ConvaiRoomManager room = CreateRoomWithPtt(eventHub);
            PttTestRoom coordinator = await PressAndReleaseUnderTestControlAsync(room);
            var replies = new CharacterResponseState.Decisions();
            replies.ObserveLlmStarted("participant-1");
            string answer = replies.ResolveTranscriptIdentity("participant-1", null, null, null).TurnId;

            eventHub.Publish(CharacterToolCallChanged.Create("character-2", "participant-2", answer,
                CharacterToolCallStage.InProgress, "call-1", null, null, null, false));
            Assert.That(coordinator.TurnId, Is.Null, "another character's tool call");

            eventHub.Publish(CharacterToolCallChanged.Create("character-1", "participant-1", answer,
                CharacterToolCallStage.InProgress, "call-1", null, null, null, false));
            Assert.That(coordinator.TurnId, Is.EqualTo(answer), "the answer's tool call binds the answer");
        }

        [Test]
        public void BeginPttCapture_InATextOnlySession_IsRefusedBeforeACaptureIsBuilt()
        {
            // The press would turn backend speech recognition on for a microphone that may not open.
            TurnTakingOptions textOnly = TurnTakingOptions.CreatePushToTalkDefault();
            textOnly.LocalAudioPolicy.AllowMicrophone = false;
            ConvaiRoomManager room = CreateRoomWithPtt(new EventHub(new ImmediateUnityScheduler()), textOnly);

            Assert.That(room.PushToTalk.BeginPttCapture("character-1"), Is.False);
            Assert.That(PttReleaseOf(room), Is.Null, "A refused press builds no capture.");

            room.SetMicrophoneAllowed(true);
            room.PushToTalk.BeginPttCapture("character-1");
            Assert.That(PttReleaseOf(room), Is.Not.Null,
                "With the microphone allowed the same press reaches the capture.");
            Assert.That(_pttRooms[room].Host.SubscriptionCount, Is.EqualTo(6));
        }

        // Session construction installs its six listeners even when no participant can take the press.
        // Observe that effect, rather than a release id which can stay empty after construction.
        private object PttReleaseOf(ConvaiRoomManager room) =>
            _pttRooms[room].Host.SubscriptionCount == 0 ? null : room.PushToTalk;

        // Keep the real press/session wiring, with an in-process commit response and controllable capture.
        private readonly System.Collections.Generic.Dictionary<ConvaiRoomManager, PttTestRoom> _pttRooms = new();

        private ConvaiRoomManager CreateRoomWithPtt(IEventHub eventHub, TurnTakingOptions options = null)
        {
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            ConvaiRoomManager room = go.AddComponent<ConvaiRoomManager>();
            room.InjectDependencies(TestRoomManagerDependencies.Create(eventHub, _logger));
            PttTestRoom fixture = PttTestRoom.Connect(room,
                options ?? TurnTakingOptions.CreatePushToTalkDefault(), events: eventHub);
            _pttRooms[room] = fixture;
            // The initial admission attempt still happens here, including the text-only refusal.
            fixture.Press();
            return room;
        }

        private async Task<PttTestRoom> PressAndReleaseUnderTestControlAsync(ConvaiRoomManager room)
        {
            PttTestRoom fixture = _pttRooms[room];
            await fixture.ReleaseAsync();
            Assert.That(fixture.State, Is.EqualTo(PttState.AwaitingBotTurn));
            return fixture;
        }
    }
}
