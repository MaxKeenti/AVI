using System;
using System.Linq;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime.Events;
using Convai.Runtime.Facades;
using Convai.Runtime.Transcripts;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Transcripts
{
    /// <summary>Player turns in rooms with several players or several characters.</summary>
    public class RoomTranscriptEngineMultiUserTests
    {
        [Test]
        public void PlayerTurn_KeepsTheServerSpeakerIdAfterLaterUpdatesWithoutIt()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "hi", TranscriptionPhase.AsrFinal,
                speakerInfo: new SpeakerInfo("speaker-9", "Server Name", "PA_1"),
                turnId: "session-1", messageId: "session-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", string.Empty, TranscriptionPhase.Completed,
                turnId: "session-1", messageId: "session-1"));

            Assert.AreEqual("speaker-9", PlayerTurns(engine).Single().Participant.SpeakerId);
        }

        [Test]
        public void PlayerTurn_KeepsTheServerSpeakerIdWhenItsNextWordsArriveWithoutIt()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "hi", TranscriptionPhase.AsrFinal,
                speakerInfo: new SpeakerInfo("speaker-9", "Server Name", "PA_1"),
                turnId: "session-1", messageId: "session-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "hi there", TranscriptionPhase.Interim,
                turnId: "session-1", messageId: "session-1"));

            Assert.AreEqual("speaker-9", PlayerTurns(engine).Single().Participant.SpeakerId);
        }

        [Test]
        public void SpeakerFilter_MatchesAPlayerTurnByItsServerSpeakerId()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "hi", TranscriptionPhase.AsrFinal,
                speakerInfo: new SpeakerInfo("speaker-9", "Server Name", "PA_1"),
                turnId: "session-1", messageId: "session-1"));

            TranscriptEntry entry = TranscriptModelMapper.FromSnapshot(PlayerTurns(engine).Single());
            Assert.IsTrue(new TranscriptSubscriptionOptions { SpeakerId = "speaker-9" }.Matches(entry));
            Assert.IsTrue(new TranscriptSubscriptionOptions { SpeakerId = entry.Speaker.Id }.Matches(entry));
        }

        [Test]
        public void SpeakerFilter_MatchesAnEntryByItsPlayerIdOrItsServerSpeakerId()
        {
            var entry = new TranscriptEntry("session-1", 1, 1, PlayerWithServerSpeakerId(), TranscriptEntrySource.Asr,
                "hi", true, TranscriptOutcome.Completed, null, TranscriptCompletion.InputBoundary, null,
                TranscriptSpokenExtent.Unknown, null, null, TranscriptEntryFlags.None, DateTime.UtcNow, DateTime.UtcNow);

            Assert.IsTrue(new TranscriptSubscriptionOptions { SpeakerId = "player-1" }.Matches(entry));
            Assert.IsTrue(new TranscriptSubscriptionOptions { SpeakerId = "speaker-9" }.Matches(entry));
            Assert.IsFalse(new TranscriptSubscriptionOptions { SpeakerId = "speaker-8" }.Matches(entry));
        }

        [Test]
        public void SpeakerFilter_MatchesACaptionByItsPlayerIdOrItsServerSpeakerId()
        {
            var caption = new TranscriptCaption("session-1", PlayerWithServerSpeakerId(), "hi",
                TranscriptCaptionState.Active, DateTime.UtcNow);

            Assert.IsTrue(new TranscriptCaptionSubscriptionOptions { SpeakerId = "player-1" }.Matches(caption));
            Assert.IsTrue(new TranscriptCaptionSubscriptionOptions { SpeakerId = "speaker-9" }.Matches(caption));
            Assert.IsFalse(new TranscriptCaptionSubscriptionOptions { SpeakerId = "speaker-8" }.Matches(caption));
        }

        [Test]
        public void PlayerCaption_KeepsTheServerSpeakerIdWhenItsNextWordsArriveWithoutIt()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "hi", TranscriptionPhase.AsrFinal,
                speakerInfo: new SpeakerInfo("speaker-9", "Server Name", "PA_1"),
                turnId: "session-1", messageId: "session-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "hi there", TranscriptionPhase.Interim,
                turnId: "session-1", messageId: "session-1"));

            TranscriptCaption caption = engine.CurrentCaptions.Captions.Single();
            Assert.AreEqual("hi there", caption.Text);
            Assert.AreEqual("speaker-9", caption.Speaker.SpeakerId);
            Assert.IsTrue(new TranscriptCaptionSubscriptionOptions { SpeakerId = "speaker-9" }.Matches(caption));
        }

        [Test]
        public void TranscriptRelay_ReportsThePlayersServerSpeakerId()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var go = new GameObject("TranscriptRelay");
            try
            {
                var relay = go.AddComponent<ConvaiTranscriptEventRelay>();
                relay.ConfigureForTesting();
                relay.BindForTesting(transcripts);
                TranscriptEntryRelayData last = null;
                relay.OnEntryUpdated.AddListener(data => last = data);

                eventHub.Publish(PlayerTranscriptReceived.Create(
                    "player-1", "You", "hi", TranscriptionPhase.AsrFinal,
                    speakerInfo: new SpeakerInfo("speaker-9", "Server Name", "PA_1"),
                    turnId: "session-1", messageId: "session-1"));

                Assert.NotNull(last);
                Assert.AreEqual("speaker-9", last.SpeakerId);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void AnotherCharacterSpeaking_BeforeThePlayersFinal_DoesNotSplitTheirTurn()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerSpeakingStateChanged.StartedSpeaking("session-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "open the", TranscriptionPhase.Interim,
                turnId: "session-1", messageId: "session-1"));
            eventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking("session-1"));
            eventHub.Publish(CharacterSpeechStateChanged.Create("char-b", true));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Open the gate.", TranscriptionPhase.AsrFinal,
                turnId: "session-1", messageId: "session-1"));

            TranscriptTurnSnapshot turn = PlayerTurns(engine).Single();
            Assert.AreEqual("Open the gate.", turn.DisplayText);
        }

        [Test]
        public void CharacterSpeaking_AfterThePlayersFinal_StillEndsTheirTurn()
        {
            EventHub eventHub = CreateEventHub();
            using var engine = new RoomTranscriptEngine(eventHub);

            eventHub.Publish(PlayerSpeakingStateChanged.StartedSpeaking("session-1"));
            eventHub.Publish(PlayerTranscriptReceived.Create(
                "player-1", "You", "Open the gate.", TranscriptionPhase.AsrFinal,
                turnId: "session-1", messageId: "session-1"));
            eventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking("session-1"));
            eventHub.Publish(CharacterSpeechStateChanged.Create("char-a", true));

            Assert.AreEqual(TranscriptTurnState.Committed, PlayerTurns(engine).Single().State);
        }

        private static TranscriptTurnSnapshot[] PlayerTurns(RoomTranscriptEngine engine) =>
            engine.CurrentTimeline.ActiveTurns
                .Concat(engine.CurrentTimeline.CommittedTurns)
                .Where(turn => turn.Participant.Kind == TranscriptParticipantKind.Player)
                .ToArray();

        // A player turn's speaker whose configured id and server speaker id differ.
        private static TranscriptSpeaker PlayerWithServerSpeakerId() =>
            new(TranscriptSpeakerType.Player, "player-1", "You", "PA_1", "speaker-9");

        private static EventHub CreateEventHub() => new(new ImmediateUnityScheduler());
    }
}
