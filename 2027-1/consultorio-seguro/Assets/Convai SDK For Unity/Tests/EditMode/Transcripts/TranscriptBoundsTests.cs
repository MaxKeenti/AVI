using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime.Facades;
using Convai.Runtime.Transcripts;
using Convai.Tests.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Transcripts
{
    /// <summary>
    ///     The limits that keep transcript history bounded, driven through the real engine and facade: retention,
    ///     the per-entry text limit, the open-entry limit, a clear's late pieces, and a disconnect.
    /// </summary>
    public sealed class TranscriptBoundsTests
    {
        private static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private EventHub _hub;
        private RoomTranscriptEngine _engine;
        private ConvaiTranscripts _transcripts;
        private List<TranscriptChangeBatch> _batches;

        [TearDown]
        public void TearDown()
        {
            _transcripts?.Dispose();
            _engine?.Dispose();
        }

        [Test]
        public void Retention_ByClosedEntryCount_RemovesTheOldestClosedEntries()
        {
            Create(maxClosedTurns: 2);
            _hub.Publish(Voice("open words", "voice-1"));
            _hub.Publish(Typed("alpha", "typed-1"));
            _hub.Publish(Typed("bravo", "typed-2"));

            _hub.Publish(Typed("charlie", "typed-3"));

            Assert.That(Changes(_batches.Last()), Is.EqualTo(new[]
            {
                (TranscriptChangeKind.Added, "typed-3"),
                (TranscriptChangeKind.Finalized, "typed-3"),
                (TranscriptChangeKind.Removed, "typed-1")
            }));
            Assert.That(_transcripts.CurrentTimeline.Entries.Select(entry => entry.Id),
                Is.EqualTo(new[] { "voice-1", "typed-2", "typed-3" }), "The open entry is older and stays.");
            Assert.That(_transcripts.Health.EvictedEntryCount, Is.EqualTo(1));
            Assert.That(_transcripts.GetEntries().ReachedRetentionStart, Is.True);
        }

        [Test]
        public void Retention_ByTextLength_RemovesTheOldestClosedEntriesUntilTheTextFits()
        {
            Create(maxRetainedTextLength: 10);
            _hub.Publish(Typed("aaaa", "typed-1"));
            _hub.Publish(Typed("bbbb", "typed-2"));

            _hub.Publish(Typed("cccccc", "typed-3"));

            Assert.That(Changes(_batches.Last()), Is.EqualTo(new[]
            {
                (TranscriptChangeKind.Added, "typed-3"),
                (TranscriptChangeKind.Finalized, "typed-3"),
                (TranscriptChangeKind.Removed, "typed-1")
            }));
            Assert.That(_transcripts.Health.RetainedTextLength, Is.EqualTo(10));
        }

        [Test]
        public void Retention_NeverRemovesAnOpenEntry()
        {
            Create(maxRetainedTextLength: 10);
            _hub.Publish(Voice("words well past the limit", "voice-1"));

            _hub.Publish(Typed("alpha", "typed-1"));

            Assert.That(_transcripts.CurrentTimeline.Entries.Select(entry => entry.Id), Is.EqualTo(new[] { "voice-1" }));
            Assert.That(_batches.SelectMany(Changes).Contains((TranscriptChangeKind.Removed, "voice-1")), Is.False);
            Assert.That(_transcripts.Health.EvictedEntryCount, Is.EqualTo(1));
        }

        // The cut lands before a surrogate pair or a combining mark that would straddle the limit, and the reply
        // keeps its lifecycle after its text stopped growing.
        [TestCase("\U0001F600")]
        [TestCase("é")]
        public void LongReply_IsTruncatedAtASafeBoundary_AndFlagged(string straddling)
        {
            Create();
            string prefix = new string('a', RoomTranscriptEngine.MaxEntryTextLength - 1);
            _hub.Publish(ReplyDelta(prefix));
            _hub.Publish(ReplyDelta(straddling + "tail"));
            int batchesAtTheLimit = _batches.Count;
            _hub.Publish(ReplyDelta(" more"));
            _hub.Publish(ReplyDelta(" and more"));
            Assert.That(_batches, Has.Count.EqualTo(batchesAtTheLimit), "Dropped text publishes nothing.");
            _hub.Publish(CharacterTurnCompleted.Create("npc-1", string.Empty, false, turnId: "reply-1"));

            TranscriptEntry entry = _transcripts.CurrentTimeline.Entries.Single();
            Assert.That(entry.Text, Is.EqualTo(prefix));
            Assert.That((entry.Flags, entry.IsFinal, entry.Outcome),
                Is.EqualTo((TranscriptEntryFlags.Truncated, true, TranscriptOutcome.Completed)));
            Assert.That(_transcripts.Health.TruncatedEntryCount, Is.EqualTo(1));
        }

        [Test]
        public void TruncatedEntry_IsNoLongerFlagged_OnceTextThatReplacesItFits()
        {
            Create();
            _hub.Publish(Voice(new string('a', RoomTranscriptEngine.MaxEntryTextLength + 10), "voice-1"));
            Assert.That(_transcripts.Health.TruncatedEntryCount, Is.EqualTo(1));

            _hub.Publish(FinalUserTranscriptionReceived.Create("Short.", new SpeakerInfo("player-1", "You", null)));

            TranscriptEntry entry = _transcripts.CurrentTimeline.Entries.Single();
            Assert.That((entry.Text, entry.Flags), Is.EqualTo(("Short.", TranscriptEntryFlags.None)));
            Assert.That(_transcripts.Health.TruncatedEntryCount, Is.Zero);
        }

        [Test]
        public void OpenEntryLimit_ClosesTheOldestOpenEntryAsIncomplete_ButNotAReplyInProgress()
        {
            Create();
            _hub.Publish(ReplyDelta("Reply in progress."));
            for (int i = 0; i < RoomTranscriptEngine.MaxOpenTurns - 1; i++)
                _hub.Publish(Voice("words", $"voice-{i}", $"player-{i}"));

            _hub.Publish(Voice("words", "voice-new", "player-new"));

            Assert.That(Changes(_batches.Last()), Is.EqualTo(new[]
            {
                (TranscriptChangeKind.Finalized, "voice-0"),
                (TranscriptChangeKind.Added, "voice-new")
            }));
            TranscriptEntry closed = _batches.Last().Changes[0].Entry;
            Assert.That((closed.Outcome, closed.Completion),
                Is.EqualTo((TranscriptOutcome.Incomplete, TranscriptCompletion.LocalRecovery)));
            Assert.That(_transcripts.TryGetEntry("reply-1", out TranscriptEntry reply) && !reply.IsFinal, Is.True);
            Assert.That(_transcripts.Health.OpenEntryCount, Is.EqualTo(RoomTranscriptEngine.MaxOpenTurns));
        }

        [Test]
        public void LateReplyText_AfterClearHistory_DoesNotReturn_AndTheNextReplyIsANewEntry()
        {
            Create();
            _hub.Publish(ReplyDelta("Before the clear."));
            _transcripts.ClearHistory();
            _batches.Clear();

            _hub.Publish(ReplyDelta(" After the clear."));
            _hub.Publish(CharacterTurnCompleted.Create("npc-1", string.Empty, false, turnId: "reply-1"));
            _hub.Publish(ReplyDelta(" A stray piece after its end."));
            Assert.That(_batches, Is.Empty);
            Assert.That(_transcripts.CurrentTimeline.Entries, Is.Empty);

            _hub.Publish(ReplyDelta("Next reply.", "reply-2"));

            Assert.That(Changes(_batches.Single()), Is.EqualTo(new[] { (TranscriptChangeKind.Added, "reply-2") }));
        }

        [Test]
        public void LateSpeech_AfterClearHistory_DoesNotReturn()
        {
            Create();
            _hub.Publish(Voice("before", "voice-1"));
            _transcripts.ClearHistory();
            _batches.Clear();

            _hub.Publish(Voice("before and after", "voice-1"));
            _hub.Publish(Voice(string.Empty, "voice-1", phase: TranscriptionPhase.Completed));
            _hub.Publish(Voice("a stray piece after its end", "voice-1"));
            Assert.That(_batches, Is.Empty);

            _hub.Publish(Voice("new speech", "voice-2"));

            Assert.That(Changes(_batches.Single()), Is.EqualTo(new[] { (TranscriptChangeKind.Added, "voice-2") }));
        }

        // A spoken line of the cleared reply makes no caption. A line the SDK could not tie to a reply makes one,
        // which the cleared reply's completion still ends, so the next reply's caption starts clean.
        [Test]
        public void SpokenLinesOfAClearedReply_LeaveNoCaption_AndTheNextReplysCaptionStartsClean()
        {
            Create();
            _hub.Publish(ReplyDelta("First line. Second line."));
            _hub.Publish(Line("First line.", "reply-1"));
            _transcripts.ClearHistory();

            _hub.Publish(Line("Second line.", "reply-1"));
            Assert.That(_transcripts.CurrentCaptions.Captions, Is.Empty);
            _hub.Publish(Line("Stray line.", null));
            _hub.Publish(CharacterTurnCompleted.Create("npc-1", "participant-1", false, turnId: "reply-1"));
            Assert.That(_transcripts.CurrentCaptions.Captions.Single().State, Is.EqualTo(TranscriptCaptionState.Completed));

            _hub.Publish(ReplyDelta("Next reply.", "reply-2"));
            _hub.Publish(Line("Next reply.", "reply-2"));

            TranscriptCaption caption = _transcripts.CurrentCaptions.Captions.Single();
            Assert.That((caption.TurnId, caption.Text), Is.EqualTo(("reply-2", "Next reply.")));
        }

        [Test]
        public void EchoOfATypedMessage_AfterClearHistory_NeitherReturnsNorTouchesOpenSpeech()
        {
            Create();
            _hub.Publish(Typed("alpha", "typed-1"));
            _transcripts.ClearHistory();
            _hub.Publish(Voice("speech", "voice-2"));
            _batches.Clear();

            _hub.Publish(FinalUserTranscriptionReceived.Create("Alpha.", new SpeakerInfo("player-1", "You", null),
                "typed-1", TranscriptCorrelationQuality.Inferred));

            Assert.That(_batches, Is.Empty);
            TranscriptEntry speech = _transcripts.CurrentTimeline.Entries.Single();
            Assert.That((speech.Id, speech.Text, speech.IsFinal), Is.EqualTo(("voice-2", "speech", false)));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EchoOfAnEvictedTypedMessage_BecomesOneTypedEntry_AndLeavesOpenSpeechAlone(bool openSpeech)
        {
            Create(maxClosedTurns: 2);
            if (openSpeech) _hub.Publish(Voice("speech", "voice-1"));
            _hub.Publish(Typed("alpha", "typed-1"));
            _hub.Publish(Typed("bravo", "typed-2"));
            _hub.Publish(Typed("charlie", "typed-3"));
            Assert.That(_transcripts.CurrentTimeline.Entries.Select(entry => entry.Id), Does.Not.Contain("typed-1"));

            _hub.Publish(FinalUserTranscriptionReceived.Create("Alpha.", new SpeakerInfo("player-1", "You", null),
                "typed-1", TranscriptCorrelationQuality.Explicit));

            TranscriptEntry echo = _transcripts.CurrentTimeline.Entries.Single(entry => entry.Id == "typed-1");
            Assert.That((echo.Text, echo.Source, echo.IsFinal, echo.Correlation.Quality),
                Is.EqualTo(("Alpha.", TranscriptEntrySource.TypedInput, true, TranscriptCorrelationQuality.Explicit)));
            if (openSpeech)
            {
                TranscriptEntry speech = _transcripts.CurrentTimeline.Entries.Single(entry => entry.Id == "voice-1");
                Assert.That((speech.Text, speech.IsFinal), Is.EqualTo(("speech", false)));
            }
        }

        [TestCase(SessionState.Disconnected)]
        [TestCase(SessionState.Error)]
        public void Disconnect_ClosesOpenPlayerEntriesAsIncomplete(SessionState state)
        {
            Create();
            _hub.Publish(Voice("open words", "voice-1"));
            _hub.Publish(Voice(string.Empty, "voice-2", "player-2", TranscriptionPhase.Listening));
            _batches.Clear();

            _hub.Publish(new SessionStateChanged(SessionState.Connected, state, "session-1", Epoch));

            Assert.That(Changes(_batches.Single()), Is.EqualTo(new[] { (TranscriptChangeKind.Finalized, "voice-1") }),
                "The entry with text closes; the blank turn was never an entry.");
            TranscriptEntry entry = _batches.Single().Changes.Single().Entry;
            Assert.That((entry.IsFinal, entry.Outcome, entry.Completion),
                Is.EqualTo((true, TranscriptOutcome.Incomplete, TranscriptCompletion.LocalRecovery)));
            Assert.That(_transcripts.Health.OpenEntryCount, Is.Zero);
        }

        [Test]
        public void Health_CountsTheRetainedHistory()
        {
            Create();
            _hub.Publish(Typed("alpha", "typed-1"));
            _hub.Publish(Voice("open", "voice-1"));

            TranscriptHealth health = _transcripts.Health;

            Assert.That((health.RetainedEntryCount, health.RetainedTextLength, health.OpenEntryCount,
                    health.TruncatedEntryCount, health.EvictedEntryCount),
                Is.EqualTo((2, 9L, 1, 0, 0L)));
        }

        private void Create(
            int maxClosedTurns = RoomTranscriptEngine.DefaultMaxClosedTurns,
            int maxRetainedTextLength = RoomTranscriptEngine.DefaultMaxRetainedTextLength)
        {
            _hub = new EventHub(new ImmediateUnityScheduler());
            _engine = new RoomTranscriptEngine(_hub, null, () => Epoch, maxClosedTurns, maxRetainedTextLength);
            _transcripts = new ConvaiTranscripts(_engine);
            _batches = new List<TranscriptChangeBatch>();
            _transcripts.Subscribe(_batches.Add, new TranscriptSubscriptionOptions { Replay = false });
        }

        private static IEnumerable<(TranscriptChangeKind, string)> Changes(TranscriptChangeBatch batch) =>
            batch.Changes.Select(change => (change.Kind, change.EntryId));

        private static PlayerTranscriptReceived Typed(string text, string id) =>
            PlayerTranscriptReceived.CreateTypedText("player-1", "You", text, id);

        private static PlayerTranscriptReceived Voice(
            string text,
            string id,
            string playerId = "player-1",
            TranscriptionPhase phase = TranscriptionPhase.Interim) =>
            PlayerTranscriptReceived.Create(playerId, "You", text, phase,
                turnId: id, messageId: id);

        private static CharacterTranscriptReceived ReplyDelta(string text, string turnId = "reply-1") =>
            new(
                "npc-1",
                "Npc",
                text,
                TranscriptLifecycle.Streaming,
                participantId: "participant-1",
                turnId: turnId,
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview);

        private static CharacterSpokenLine Line(string text, string turnId) =>
            CharacterSpokenLine.Create("participant-1", text, characterId: "npc-1", turnId: turnId);
    }
}
