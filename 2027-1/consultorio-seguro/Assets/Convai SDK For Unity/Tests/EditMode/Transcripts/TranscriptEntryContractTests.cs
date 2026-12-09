using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime.Facades;
using Convai.Runtime.Transcripts;
using Convai.Tests.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Transcripts
{
    /// <summary>
    ///     The public entry contract of <see cref="ConvaiTranscripts" />, driven through the real
    ///     <see cref="RoomTranscriptEngine" />: which changes arrive, in which order, and with what entry state.
    /// </summary>
    public sealed class TranscriptEntryContractTests
    {
        private static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private EventHub _hub;
        private RoomTranscriptEngine _engine;
        private ConvaiTranscripts _transcripts;
        private List<TranscriptChangeBatch> _batches;

        [SetUp]
        public void SetUp()
        {
            _hub = new EventHub(new ImmediateUnityScheduler());
            _engine = new RoomTranscriptEngine(_hub);
            _transcripts = new ConvaiTranscripts(_engine);
            _batches = new List<TranscriptChangeBatch>();
        }

        [TearDown]
        public void TearDown()
        {
            _transcripts.Dispose();
            _engine.Dispose();
        }

        [Test]
        public void BlankListeningTurn_ProducesNothingUntilItHasText()
        {
            using IDisposable subscription = _transcripts.Subscribe(_batches.Add);

            _hub.Publish(Voice("", TranscriptionPhase.Listening));
            Assert.That(_batches, Is.Empty, "A turn without text is not an entry.");
            Assert.That(_transcripts.CurrentTimeline.Entries, Is.Empty);

            _hub.Publish(Voice("alpha", TranscriptionPhase.Interim));

            TranscriptChange added = _batches.Single().Changes.Single();
            Assert.That(added.Kind, Is.EqualTo(TranscriptChangeKind.Added));
            Assert.That(added.Origin, Is.EqualTo(TranscriptChangeOrigin.Live));
            Assert.That(added.EntryId, Is.EqualTo("voice-1"));
            Assert.That(added.Entry.Text, Is.EqualTo("alpha"));
            Assert.That(added.Entry.IsFinal, Is.False);
            Assert.That(added.Entry.Outcome, Is.EqualTo(TranscriptOutcome.Open));
            Assert.That(added.Entry.Completion, Is.EqualTo(TranscriptCompletion.None));
            Assert.That(added.Entry.Source, Is.EqualTo(TranscriptEntrySource.Asr));
            Assert.That(added.Entry.Correlation, Is.SameAs(TranscriptCorrelation.Empty));
            Assert.That(added.Entry.Correlation.Quality, Is.EqualTo(TranscriptCorrelationQuality.Inferred));
        }

        [Test]
        public void AtomicTypedSubmission_EmitsAddedThenFinalizedInOneBatch()
        {
            using IDisposable subscription = _transcripts.Subscribe(_batches.Add);

            _hub.Publish(Typed("alpha", "typed-1"));

            TranscriptChangeBatch batch = _batches.Single();
            Assert.That(Kinds(batch), Is.EqualTo(new[] { TranscriptChangeKind.Added, TranscriptChangeKind.Finalized }));
            TranscriptEntry entry = batch.Changes[0].Entry;
            Assert.That(batch.Changes[1].Entry, Is.SameAs(entry));
            Assert.That(batch.Timeline.Entries.Single(), Is.SameAs(entry));
            Assert.That(batch.Version, Is.EqualTo(batch.Timeline.Version));
            Assert.That(entry.Id, Is.EqualTo("typed-1"));
            Assert.That(entry.IsFinal, Is.True);
            Assert.That(entry.Outcome, Is.EqualTo(TranscriptOutcome.Completed));
            Assert.That(entry.Completion, Is.EqualTo(TranscriptCompletion.SourceFinal));
            Assert.That(entry.Source, Is.EqualTo(TranscriptEntrySource.TypedInput));
            Assert.That(entry.Correlation.SubmissionId, Is.EqualTo("typed-1"));
            Assert.That(entry.Correlation.Quality, Is.EqualTo(TranscriptCorrelationQuality.Explicit));
            Assert.That(entry.Speaker.Type, Is.EqualTo(TranscriptSpeakerType.Player));
        }

        [Test]
        public void VoiceEntry_UpdatesFinalizesThenIsCorrectedUnderOneId()
        {
            using IDisposable subscription = _transcripts.Subscribe(_batches.Add);

            _hub.Publish(Voice("alpha", TranscriptionPhase.Interim));
            _hub.Publish(Voice("alpha", TranscriptionPhase.AsrFinal));
            _hub.Publish(FinalUserTranscriptionReceived.Create(
                "Alpha.", new SpeakerInfo("player-1", "You", string.Empty), "voice-1"));
            _hub.Publish(FinalUserTranscriptionReceived.Create(
                "Alpha bravo.", new SpeakerInfo("player-1", "You", string.Empty), "voice-1"));

            Assert.That(_batches.SelectMany(Kinds), Is.EqualTo(new[]
            {
                TranscriptChangeKind.Added,
                TranscriptChangeKind.Updated,
                TranscriptChangeKind.Finalized,
                TranscriptChangeKind.Corrected
            }));
            TranscriptEntry[] entries = _batches.Select(batch => batch.Changes.Single().Entry).ToArray();
            Assert.That(entries.Select(entry => entry.Id).Distinct(), Is.EqualTo(new[] { "voice-1" }));
            Assert.That(entries.Select(entry => entry.Revision), Is.Ordered.Ascending);
            Assert.That(entries[2].Text, Is.EqualTo("Alpha."));
            Assert.That(entries[2].Completion, Is.EqualTo(TranscriptCompletion.SourceFinal));
            Assert.That(entries[3].Text, Is.EqualTo("Alpha bravo."));
            Assert.That(entries[3].IsFinal, Is.True);
            Assert.That(entries.Select(entry => entry.Order).Distinct().Count(), Is.EqualTo(1));
        }

        [Test]
        public void InterruptedReply_FinalizesWithTheInterruptedOutcome()
        {
            using IDisposable subscription = _transcripts.Subscribe(_batches.Add);

            _hub.Publish(CharacterTranscriptReceived.Create("npc-1", "Npc", "Cut short.", true, turnId: "reply-1"));
            _hub.Publish(CharacterTurnCompleted.Create("npc-1", string.Empty, true, turnId: "reply-1"));

            Assert.That(_batches.SelectMany(Kinds), Is.EqualTo(new[]
            {
                TranscriptChangeKind.Added,
                TranscriptChangeKind.Finalized
            }));
            TranscriptEntry entry = _batches.Last().Changes.Single().Entry;
            Assert.That(entry.IsFinal, Is.True);
            Assert.That(entry.Outcome, Is.EqualTo(TranscriptOutcome.Interrupted));
            Assert.That(entry.Completion, Is.EqualTo(TranscriptCompletion.ResponseTerminal));
            Assert.That(entry.Source, Is.EqualTo(TranscriptEntrySource.CharacterText));
            Assert.That(entry.AbortReason, Is.Null);
            Assert.That(entry.Speaker.Type, Is.EqualTo(TranscriptSpeakerType.Character));
        }

        // interrupted, aborted, abort reason, synthesized → outcome, completion, entry abort reason
        [TestCase(false, false, "", false, TranscriptOutcome.Completed, TranscriptCompletion.ResponseTerminal, null)]
        [TestCase(false, false, "", true, TranscriptOutcome.Completed, TranscriptCompletion.LocalRecovery, null)]
        [TestCase(false, true, "audio_delivery_failed", false,
            TranscriptOutcome.Aborted, TranscriptCompletion.ResponseTerminal, "audio_delivery_failed")]
        [TestCase(true, true, "audio_delivery_failed", false,
            TranscriptOutcome.Aborted, TranscriptCompletion.ResponseTerminal, "audio_delivery_failed")]
        [TestCase(false, true, "server-error", true,
            TranscriptOutcome.Aborted, TranscriptCompletion.LocalRecovery, "server-error")]
        [TestCase(false, true, "disconnected", true, TranscriptOutcome.Incomplete, TranscriptCompletion.LocalRecovery, null)]
        [TestCase(true, false, "", false, TranscriptOutcome.Interrupted, TranscriptCompletion.ResponseTerminal, null)]
        [TestCase(true, false, "", true, TranscriptOutcome.Interrupted, TranscriptCompletion.LocalRecovery, null)]
        public void CharacterCompletion_MapsToItsOutcomeAndCompletion_AndKeepsTheText(
            bool interrupted,
            bool aborted,
            string abortReason,
            bool synthesized,
            TranscriptOutcome expectedOutcome,
            TranscriptCompletion expectedCompletion,
            string expectedAbortReason)
        {
            _hub.Publish(CharacterTranscriptReceived.Create("npc-1", "Npc", "Reply text.", true, turnId: "reply-1"));
            _hub.Publish(CharacterTurnCompleted.Create("npc-1", string.Empty, interrupted, wasAborted: aborted,
                abortReason: abortReason, turnId: "reply-1", isSynthesized: synthesized));

            TranscriptEntry entry = _transcripts.CurrentTimeline.Entries.Single();
            Assert.That((entry.IsFinal, entry.Outcome, entry.Completion, entry.AbortReason),
                Is.EqualTo((true, expectedOutcome, expectedCompletion, expectedAbortReason)));
            Assert.That(entry.Text, Is.EqualTo("Reply text."));
        }

        [Test]
        public void ReplyReplacedByTheNextOne_CompletesAsLocalRecovery()
        {
            _hub.Publish(CharacterTranscriptReceived.Create("npc-1", "Npc", "First.", true, turnId: "reply-1"));
            _hub.Publish(CharacterTranscriptReceived.Create("npc-1", "Npc", "Second.", true, turnId: "reply-2"));

            Assert.That(_transcripts.TryGetEntry("reply-1", out TranscriptEntry replaced), Is.True);
            Assert.That((replaced.IsFinal, replaced.Outcome, replaced.Completion, replaced.AbortReason),
                Is.EqualTo((true, TranscriptOutcome.Completed, TranscriptCompletion.LocalRecovery, (string)null)));
            Assert.That(_transcripts.TryGetEntry("reply-2", out TranscriptEntry open) && !open.IsFinal, Is.True);
        }

        [Test]
        public void LaterInterruptedCompletion_ForALocallyClosedReply_RevisesItsOutcomeAsOneUpdate()
        {
            var finalized = new List<TranscriptChange>();
            using IDisposable finals = _transcripts.SubscribeFinalized(finalized.Add);
            _hub.Publish(CharacterTranscriptReceived.Create("npc-1", "Npc", "First.", true, turnId: "reply-1"));
            _hub.Publish(CharacterTranscriptReceived.Create("npc-1", "Npc", "Second.", true, turnId: "reply-2"));
            _transcripts.TryGetEntry("reply-1", out TranscriptEntry closed);
            using IDisposable subscription = _transcripts.Subscribe(_batches.Add,
                new TranscriptSubscriptionOptions { Replay = false });

            _hub.Publish(CharacterTurnCompleted.Create("npc-1", string.Empty, true, turnId: "reply-1"));

            TranscriptChange revised = _batches.Single().Changes.Single();
            Assert.That((revised.Kind, revised.EntryId), Is.EqualTo((TranscriptChangeKind.Updated, "reply-1")));
            Assert.That(revised.Entry.Outcome, Is.EqualTo(TranscriptOutcome.Interrupted));
            Assert.That(revised.Entry.Completion, Is.EqualTo(TranscriptCompletion.ResponseTerminal));
            Assert.That(revised.Entry.Text, Is.EqualTo(closed.Text));
            Assert.That(revised.Entry.Revision, Is.GreaterThan(closed.Revision));
            Assert.That(finalized.Select(change => change.EntryId), Is.EqualTo(new[] { "reply-1" }),
                "The replacement finalized the reply once; the revision is not a second Finalized.");
            Assert.That(_transcripts.TryGetEntry("reply-2", out TranscriptEntry open) && !open.IsFinal, Is.True);

            _hub.Publish(CharacterTurnCompleted.Create("npc-1", string.Empty, true, turnId: "reply-1"));
            _hub.Publish(CharacterTranscriptReceived.Create("npc-1", "Npc", " late tail", true, turnId: "reply-1"));

            Assert.That(_batches, Has.Count.EqualTo(1), "A server-closed reply is not revised again, and its late text is ignored.");
        }

        [Test]
        public void BlankTurnThatEnds_IsNeverAnnouncedOrRemoved()
        {
            using IDisposable subscription = _transcripts.Subscribe(_batches.Add);

            _hub.Publish(Voice("", TranscriptionPhase.Listening));
            _hub.Publish(Voice("", TranscriptionPhase.Completed));

            Assert.That(_batches, Is.Empty);
        }

        [Test]
        public void Removed_IsSentOnlyForEntriesThatWereVisible()
        {
            var engine = new ScriptedEngine();
            using var transcripts = new ConvaiTranscripts(engine);
            using IDisposable subscription = transcripts.Subscribe(_batches.Add);
            TranscriptTurnSnapshot shown = Snapshot("shown", 1, "alpha");
            TranscriptTurnSnapshot blank = Snapshot("blank", 2, string.Empty);

            engine.Publish(1, new[] { shown, blank }, null);
            engine.Publish(2, null, new[] { "shown", "blank" });

            Assert.That(Kinds(_batches[0]), Is.EqualTo(new[] { TranscriptChangeKind.Added }));
            TranscriptChange removed = _batches[1].Changes.Single();
            Assert.That(removed.Kind, Is.EqualTo(TranscriptChangeKind.Removed));
            Assert.That(removed.EntryId, Is.EqualTo("shown"));
            Assert.That(removed.Entry, Is.Null);
            Assert.That(removed.Version, Is.EqualTo(2));
        }

        [Test]
        public void ClearHistory_SendsOneResetToEverySubscriber()
        {
            _hub.Publish(Typed("alpha", "typed-1"));
            _hub.Publish(CharacterTranscriptReceived.Create("npc-1", "Npc", "bravo", false, turnId: "reply-1"));
            var filtered = new List<TranscriptChangeBatch>();
            var finalized = new List<TranscriptChange>();
            using IDisposable all = _transcripts.Subscribe(_batches.Add, new TranscriptSubscriptionOptions { Replay = false });
            using IDisposable otherPlayer = _transcripts.Subscribe(filtered.Add, new TranscriptSubscriptionOptions
            {
                Replay = false,
                SpeakerType = TranscriptSpeakerType.Player,
                SpeakerId = "someone-else"
            });
            using IDisposable finals = _transcripts.SubscribeFinalized(finalized.Add);
            long before = _transcripts.CurrentTimeline.Version;

            _transcripts.ClearHistory();

            foreach (List<TranscriptChangeBatch> received in new[] { _batches, filtered })
            {
                TranscriptChange reset = received.Single().Changes.Single();
                Assert.That(reset.Kind, Is.EqualTo(TranscriptChangeKind.Reset));
                Assert.That(reset.ResetReason, Is.EqualTo(TranscriptResetReason.Cleared));
                Assert.That(reset.Entry, Is.Null);
                Assert.That(reset.EntryId, Is.Null);
                Assert.That(reset.Version, Is.GreaterThan(before));
                Assert.That(received.Single().Timeline.Entries, Is.Empty);
            }

            Assert.That(finalized, Is.Empty, "A reset is not a finalisation.");
            Assert.That(_transcripts.CurrentTimeline.Entries, Is.Empty);

            _hub.Publish(Typed("charlie", "typed-2"));
            Assert.That(Kinds(_batches.Last()), Is.EqualTo(new[] { TranscriptChangeKind.Added, TranscriptChangeKind.Finalized }));
        }

        [Test]
        public void ClearHistory_OnAnEmptyHistory_StillSendsOneReset()
        {
            using IDisposable subscription = _transcripts.Subscribe(_batches.Add);

            _transcripts.ClearHistory();

            Assert.That(Kinds(_batches.Single()), Is.EqualTo(new[] { TranscriptChangeKind.Reset }));
        }

        [Test]
        public void Subscribe_ReplaysHistoryOnce_ThenContinuesLiveWithoutGapOrDuplicate()
        {
            _hub.Publish(Typed("alpha", "typed-1"));
            _hub.Publish(Voice("bravo", TranscriptionPhase.Interim));

            using IDisposable subscription = _transcripts.Subscribe(_batches.Add);
            _hub.Publish(Voice("bravo charlie", TranscriptionPhase.Interim));

            Assert.That(_batches, Has.Count.EqualTo(2));
            TranscriptChangeBatch replay = _batches[0];
            Assert.That(replay.Changes.Select(change => (change.Kind, change.Origin, change.EntryId)), Is.EqualTo(new[]
            {
                (TranscriptChangeKind.Added, TranscriptChangeOrigin.Replay, "typed-1"),
                (TranscriptChangeKind.Added, TranscriptChangeOrigin.Replay, "voice-1")
            }));
            Assert.That(replay.Changes[0].Entry.IsFinal, Is.True, "Replay carries finality on the entry, not as Finalized.");
            TranscriptChange live = _batches[1].Changes.Single();
            Assert.That((live.Kind, live.Origin, live.EntryId),
                Is.EqualTo((TranscriptChangeKind.Updated, TranscriptChangeOrigin.Live, "voice-1")));
            Assert.That(_batches[1].Version, Is.GreaterThan(replay.Version));
        }

        [Test]
        public void SubscribingDuringALiveBatch_ReplaysThatBatchOnceAndDoesNotReceiveItAgain()
        {
            var late = new List<TranscriptChangeBatch>();
            IDisposable lateSubscription = null;
            using IDisposable first = _transcripts.Subscribe(batch =>
            {
                lateSubscription ??= _transcripts.Subscribe(late.Add);
            });

            _hub.Publish(Typed("alpha", "typed-1"));
            _hub.Publish(Voice("bravo", TranscriptionPhase.Interim));
            lateSubscription.Dispose();

            Assert.That(late, Has.Count.EqualTo(2));
            Assert.That(late[0].Changes.Select(change => (change.Kind, change.Origin, change.EntryId)), Is.EqualTo(new[]
            {
                (TranscriptChangeKind.Added, TranscriptChangeOrigin.Replay, "typed-1")
            }));
            Assert.That(late[1].Changes.Select(change => (change.Kind, change.Origin, change.EntryId)), Is.EqualTo(new[]
            {
                (TranscriptChangeKind.Added, TranscriptChangeOrigin.Live, "voice-1")
            }));
        }

        [Test]
        public void SubscribeFinalized_IsLiveOnlyByDefault_AndIgnoresUpdatesAndCorrections()
        {
            _hub.Publish(Typed("alpha", "typed-1"));
            var finalized = new List<TranscriptChange>();
            using IDisposable subscription = _transcripts.SubscribeFinalized(finalized.Add);

            _hub.Publish(Voice("bravo", TranscriptionPhase.Interim));
            _hub.Publish(Typed("charlie", "typed-2"));
            _hub.Publish(FinalUserTranscriptionReceived.Create(
                "Charlie.", new SpeakerInfo("player-1", "You", string.Empty), "typed-2"));

            Assert.That(finalized.Select(change => (change.Kind, change.Origin, change.EntryId)), Is.EqualTo(new[]
            {
                (TranscriptChangeKind.Finalized, TranscriptChangeOrigin.Live, "typed-2")
            }));
        }

        [Test]
        public void TypedEntry_KeepsItsSourceAndSubmissionId_AfterTheServerEchoCorrectsIt()
        {
            _hub.Publish(Typed("charlie", "typed-2"));
            using IDisposable subscription = _transcripts.Subscribe(_batches.Add,
                new TranscriptSubscriptionOptions { Replay = false });
            _hub.Publish(FinalUserTranscriptionReceived.Create(
                "Charlie.", new SpeakerInfo("player-1", "You", string.Empty), "typed-2",
                TranscriptCorrelationQuality.Inferred));

            TranscriptChange corrected = _batches.Single().Changes.Single();
            Assert.That(corrected.Kind, Is.EqualTo(TranscriptChangeKind.Corrected));
            // A facade made after the echo, and a disposed one, map the engine's state afresh, without the entry
            // published before.
            using var fresh = new ConvaiTranscripts(_engine);
            TranscriptEntry fromFresh = fresh.CurrentTimeline.Entries.Single();
            _transcripts.Dispose();
            TranscriptEntry afterDispose = _transcripts.CurrentTimeline.Entries.Single();
            foreach (TranscriptEntry entry in new[] { corrected.Entry, fromFresh, afterDispose })
            {
                Assert.That((entry.Source, entry.Correlation.SubmissionId, entry.Correlation.Quality, entry.Text),
                    Is.EqualTo((TranscriptEntrySource.TypedInput, "typed-2", TranscriptCorrelationQuality.Inferred,
                        "Charlie.")));
                Assert.That(entry.Completion, Is.EqualTo(TranscriptCompletion.SourceFinal));
            }
        }

        [Test]
        public void SubscribeFinalized_WithReplay_SendsFinalEntriesMarkedReplayFirst()
        {
            _hub.Publish(Typed("alpha", "typed-1"));
            _hub.Publish(Voice("bravo", TranscriptionPhase.Interim));
            var finalized = new List<TranscriptChange>();

            using IDisposable subscription = _transcripts.SubscribeFinalized(
                finalized.Add,
                new TranscriptSubscriptionOptions { Replay = true });
            _hub.Publish(Typed("charlie", "typed-2"));

            Assert.That(finalized.Select(change => (change.Kind, change.Origin, change.EntryId)), Is.EqualTo(new[]
            {
                (TranscriptChangeKind.Finalized, TranscriptChangeOrigin.Replay, "typed-1"),
                (TranscriptChangeKind.Finalized, TranscriptChangeOrigin.Live, "typed-2")
            }));
        }

        [Test]
        public void SubscriptionFilters_ApplyToReplayAndLive()
        {
            _hub.Publish(Typed("alpha", "typed-1"));
            _hub.Publish(CharacterTranscriptReceived.Create("npc-1", "Npc", "bravo", false, turnId: "reply-1"));

            using IDisposable subscription = _transcripts.Subscribe(_batches.Add, new TranscriptSubscriptionOptions
            {
                SpeakerType = TranscriptSpeakerType.Character
            });
            _hub.Publish(Typed("charlie", "typed-2"));
            _hub.Publish(CharacterTranscriptReceived.Create("npc-1", "Npc", "delta", false, turnId: "reply-1"));

            Assert.That(_batches.SelectMany(batch => batch.Changes).Select(change => change.EntryId),
                Is.EqualTo(new[] { "reply-1", "reply-1" }));
        }

        [Test]
        public void GetEntries_PagesBackwardsByOrder()
        {
            for (int i = 0; i < 5; i++)
                _hub.Publish(Typed($"typed text {i}", $"typed-{i}"));
            _hub.Publish(Voice("open", TranscriptionPhase.Interim));

            TranscriptPage newest = _transcripts.GetEntries(new TranscriptQuery { Limit = 2 });
            Assert.That(newest.Entries.Select(entry => entry.Id), Is.EqualTo(new[] { "typed-4", "voice-1" }));
            Assert.That(newest.HasMore, Is.True);
            Assert.That(newest.NextBeforeOrder, Is.EqualTo(newest.Entries[0].Order));
            Assert.That(newest.ReachedRetentionStart, Is.False);
            Assert.That(newest.Version, Is.EqualTo(_transcripts.CurrentTimeline.Version));

            TranscriptPage middle = _transcripts.GetEntries(new TranscriptQuery
            {
                Limit = 2,
                BeforeOrder = newest.NextBeforeOrder
            });
            Assert.That(middle.Entries.Select(entry => entry.Id), Is.EqualTo(new[] { "typed-2", "typed-3" }));

            TranscriptPage oldest = _transcripts.GetEntries(new TranscriptQuery
            {
                Limit = 2,
                BeforeOrder = middle.NextBeforeOrder
            });
            Assert.That(oldest.Entries.Select(entry => entry.Id), Is.EqualTo(new[] { "typed-0", "typed-1" }));
            Assert.That(oldest.HasMore, Is.False);
            Assert.That(oldest.NextBeforeOrder, Is.Null);
            Assert.That(oldest.ReachedRetentionStart, Is.True);
        }

        [Test]
        public void GetEntries_ClampsTheLimitAndFiltersByFinality()
        {
            for (int i = 0; i < 3; i++)
                _hub.Publish(Typed($"typed text {i}", $"typed-{i}"));
            _hub.Publish(Voice("open", TranscriptionPhase.Interim));

            Assert.That(_transcripts.GetEntries(new TranscriptQuery { Limit = 0 }).Entries, Has.Count.EqualTo(1));
            Assert.That(_transcripts.GetEntries(new TranscriptQuery { Limit = 1000 }).Entries, Has.Count.EqualTo(4));
            Assert.That(_transcripts.GetEntries(new TranscriptQuery { IncludeOpen = false }).Entries.Select(e => e.Id),
                Is.EqualTo(new[] { "typed-0", "typed-1", "typed-2" }));
            Assert.That(_transcripts.GetEntries(new TranscriptQuery { IncludeFinal = false }).Entries.Select(e => e.Id),
                Is.EqualTo(new[] { "voice-1" }));
            Assert.That(_transcripts.GetEntries().Entries, Has.Count.EqualTo(4));
        }

        [Test]
        public void TryGetEntry_ReturnsTheTimelineInstance()
        {
            _hub.Publish(Typed("alpha", "typed-1"));

            Assert.That(_transcripts.TryGetEntry("typed-1", out TranscriptEntry entry), Is.True);
            Assert.That(entry, Is.SameAs(_transcripts.CurrentTimeline.Entries.Single()));
            Assert.That(_transcripts.TryGetEntry("missing", out _), Is.False);
            Assert.That(_transcripts.TryGetEntry(null, out _), Is.False);
        }

        [Test]
        public void Export_PlainTextAndMarkdown_ExcludeOpenEntriesAndEscapeMarkup()
        {
            _hub.Publish(Typed("alpha *bold* _it_ [link] #tag", "typed-1"));
            _hub.Publish(Voice("open", TranscriptionPhase.Interim));

            string plain = _transcripts.Export();
            string markdown = _transcripts.Export(new TranscriptExportOptions { Format = TranscriptExportFormat.Markdown });
            string withOpen = _transcripts.Export(new TranscriptExportOptions { IncludeOpen = true });

            Assert.That(plain, Is.EqualTo("You: alpha *bold* _it_ [link] #tag" + Environment.NewLine));
            Assert.That(markdown, Does.Contain(@"**You:** alpha \*bold\* \_it\_ \[link\] \#tag"));
            Assert.That(markdown, Does.Not.Contain("open"));
            Assert.That(withOpen, Does.Contain("You: open"));
        }

        [Test]
        public void Export_Json_HasASchemaVersionAndOneObjectPerEntry()
        {
            _hub.Publish(Typed("alpha", "typed-1"));
            _hub.Publish(CharacterTranscriptReceived.Create("npc-1", "Npc", "bravo", false, turnId: "reply-1"));

            JObject json = JObject.Parse(_transcripts.Export(new TranscriptExportOptions
            {
                Format = TranscriptExportFormat.Json,
                IncludeOpen = true
            }));

            Assert.That(json.Value<int>("schemaVersion"), Is.EqualTo(1));
            var entries = (JArray)json["entries"];
            Assert.That(entries, Has.Count.EqualTo(2));
            JObject first = (JObject)entries[0];
            Assert.That(first.Value<string>("id"), Is.EqualTo("typed-1"));
            Assert.That(first.Value<long>("order"), Is.LessThan(entries[1].Value<long>("order")));
            Assert.That(first["speaker"]?.Value<string>("type"), Is.EqualTo("Player"));
            Assert.That(first["speaker"]?.Value<string>("id"), Is.EqualTo("player-1"));
            Assert.That(first["speaker"]?.Value<string>("name"), Is.EqualTo("You"));
            Assert.That(first.Value<string>("source"), Is.EqualTo("TypedInput"));
            Assert.That(first.Value<string>("text"), Is.EqualTo("alpha"));
            Assert.That(first.Value<bool>("isFinal"), Is.True);
            Assert.That(first.Value<string>("outcome"), Is.EqualTo("Completed"));
            Assert.That(first.Property("createdAtUtc"), Is.Not.Null);
            Assert.That(first.Property("updatedAtUtc"), Is.Not.Null);
            Assert.That(entries[1].Value<string>("outcome"), Is.EqualTo("Open"));

            JObject speakerFiltered = JObject.Parse(_transcripts.Export(new TranscriptExportOptions
            {
                Format = TranscriptExportFormat.Json,
                IncludeOpen = true,
                SpeakerType = TranscriptSpeakerType.Character
            }));
            Assert.That(speakerFiltered["entries"]?.Select(entry => entry.Value<string>("id")),
                Is.EqualTo(new[] { "reply-1" }));
        }

        [Test]
        public void UnchangedTurns_KeepTheirEntryInstances_AcrossAnActiveUpdate()
        {
            for (int i = 0; i < 3; i++)
                _hub.Publish(Typed($"typed text {i}", $"typed-{i}"));
            _hub.Publish(Voice("alpha", TranscriptionPhase.Interim));
            TranscriptTimeline before = _transcripts.CurrentTimeline;
            using IDisposable subscription = _transcripts.Subscribe(_batches.Add, new TranscriptSubscriptionOptions
            {
                Replay = false
            });

            _hub.Publish(Voice("alpha bravo", TranscriptionPhase.Interim));

            TranscriptTimeline after = _transcripts.CurrentTimeline;
            Assert.That(after, Is.Not.SameAs(before));
            for (int i = 0; i < 3; i++)
                Assert.That(after.Entries[i], Is.SameAs(before.Entries[i]));
            Assert.That(after.Entries[3], Is.Not.SameAs(before.Entries[3]));
            Assert.That(after.Entries[3].Segments, Is.Not.SameAs(before.Entries[3].Segments));
            Assert.That(_batches.Single().Changes.Single().Entry, Is.SameAs(after.Entries[3]));
            Assert.That(_batches.Single().Timeline, Is.SameAs(after));
        }

        [Test]
        public void Rename_ReusesUnchangedSegments_AndReportsAnUpdateForAFinalEntry()
        {
            _hub.Publish(Typed("alpha", "typed-1"));
            TranscriptEntry before = _transcripts.CurrentTimeline.Entries.Single();
            using IDisposable subscription = _transcripts.Subscribe(_batches.Add, new TranscriptSubscriptionOptions
            {
                Replay = false
            });

            _engine.UpdatePlayerDisplayName("Renamed");

            TranscriptChange change = _batches.Single().Changes.Single();
            Assert.That(change.Kind, Is.EqualTo(TranscriptChangeKind.Updated), "Metadata only, after finality.");
            Assert.That(change.Entry.Speaker.DisplayName, Is.EqualTo("Renamed"));
            Assert.That(change.Entry.Segments, Is.SameAs(before.Segments));
        }

        private static IEnumerable<TranscriptChangeKind> Kinds(TranscriptChangeBatch batch) =>
            batch.Changes.Select(change => change.Kind);

        private static PlayerTranscriptReceived Typed(string text, string id) =>
            PlayerTranscriptReceived.CreateTypedText("player-1", "You", text, id);

        private static PlayerTranscriptReceived Voice(string text, TranscriptionPhase phase) =>
            PlayerTranscriptReceived.Create(
                "player-1", "You", text,
                phase, turnId: "voice-1", messageId: "voice-1");

        private static TranscriptTurnSnapshot Snapshot(string id, long order, string text) =>
            new(
                id,
                order,
                new TranscriptParticipantRef(TranscriptParticipantKind.Player, "player-1", "You", null),
                Epoch,
                Epoch,
                null,
                TranscriptLifecycle.Stable,
                text,
                string.Empty,
                false,
                Array.Empty<TranscriptSegmentSnapshot>(),
                revision: 1);

        /// <summary>Publishes hand-built engine batches, for a removal the real engine does not produce today.</summary>
        private sealed class ScriptedEngine : IRoomTranscriptEngine
        {
            public TranscriptTimelineSnapshot CurrentTimeline { get; private set; } = TranscriptTimelineSnapshot.Empty;
            public TranscriptCaptionSnapshot CurrentCaptions => TranscriptCaptionSnapshot.Empty;
            public long EvictedEntryCount => 0;
            public event Action<TranscriptUpdateBatch> Changed;
            public event Action<TranscriptCaptionSnapshot> CaptionsChanged { add { } remove { } }

            public void Publish(long cursor, TranscriptTurnSnapshot[] active, string[] removed)
            {
                active ??= Array.Empty<TranscriptTurnSnapshot>();
                CurrentTimeline = new TranscriptTimelineSnapshot(
                    cursor,
                    active,
                    Array.Empty<TranscriptTurnSnapshot>(),
                    active.ToDictionary(turn => turn.TurnId));
                Changed?.Invoke(new TranscriptUpdateBatch(CurrentTimeline, active, removed));
            }

            public void UpdatePlayerDisplayName(string displayName) { }
            public void Clear() { }
            public void Dispose() { }
        }
    }
}
