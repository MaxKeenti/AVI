using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.Facades;
using Convai.Runtime.Logging;
using Convai.Runtime.Transcripts;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Transcripts
{
    /// <summary>
    ///     How <see cref="ConvaiTranscripts" /> delivers to its subscribers: exception isolation, changes caused from
    ///     inside a callback, disposal inside a callback, the main-thread requirement, use after disposal, and the
    ///     caption a clear takes away.
    /// </summary>
    public sealed class TranscriptDeliveryTests
    {
        private EventHub _hub;
        private RoomTranscriptEngine _engine;
        private ConvaiTranscripts _transcripts;
        private List<string> _log;

        [SetUp]
        public void SetUp()
        {
            _hub = new EventHub(new ImmediateUnityScheduler());
            _engine = new RoomTranscriptEngine(_hub);
            _transcripts = new ConvaiTranscripts(_engine);
            _log = new List<string>();
        }

        [TearDown]
        public void TearDown()
        {
            _transcripts.Dispose();
            _engine.Dispose();
        }

        [Test]
        public void ThrowingSubscriber_DoesNotBlockTheOthers_AndIsReportedWithoutContent()
        {
            var sink = new TestLogSink();
            ConvaiLogger.RegisterSink(sink);
            try
            {
                var received = new List<TranscriptChangeBatch>();
                var finalized = new List<TranscriptChange>();
                using IDisposable throwing = _transcripts.Subscribe(
                    _ => throw new InvalidOperationException("sentinel-secret"));
                using IDisposable healthy = _transcripts.Subscribe(received.Add);
                using IDisposable throwingFinal = _transcripts.SubscribeFinalized(
                    _ => throw new FormatException("sentinel-secret"));
                using IDisposable healthyFinal = _transcripts.SubscribeFinalized(finalized.Add);

                // Both throws are reported as console errors on purpose; the sink checks them below.
                using (QuietConsole.HideAll()) _hub.Publish(Typed("alpha", "typed-1"));

                Assert.That(Kinds(received.Single()),
                    Is.EqualTo(new[] { TranscriptChangeKind.Added, TranscriptChangeKind.Finalized }));
                Assert.That(finalized.Single().EntryId, Is.EqualTo("typed-1"));
                string[] errors = sink.Entries.Where(entry => entry.Level == LogLevel.Error)
                    .Select(entry => entry.Message).ToArray();
                Assert.That(errors, Has.Length.EqualTo(2), "One report per throw.");
                StringAssert.Contains(nameof(TranscriptDeliveryTests), errors[0]);
                StringAssert.Contains(nameof(InvalidOperationException), errors[0]);
                StringAssert.Contains(nameof(TranscriptDeliveryTests), errors[1]);
                StringAssert.Contains(nameof(FormatException), errors[1]);
                Assert.That(errors.Any(error => error.Contains("sentinel-secret") || error.Contains("alpha")), Is.False,
                    "Reports carry no exception message and no transcript text.");
            }
            finally
            {
                ConvaiLogger.UnregisterSink(sink);
            }
        }

        [Test]
        public void ThrowingCaptionSubscriber_DoesNotBlockTheOthers()
        {
            var captions = new List<TranscriptCaption>();
            using IDisposable throwing = _transcripts.SubscribeCaptions(
                _ => throw new InvalidOperationException("sentinel-secret"));
            using IDisposable healthy = _transcripts.SubscribeCaptions(captions.Add);

            // The throw is reported as a console error on purpose.
            using (QuietConsole.HideAll()) _hub.Publish(Voice("alpha", TranscriptionPhase.Interim));

            Assert.That(captions.Select(caption => caption.Text), Is.EqualTo(new[] { "alpha" }));
        }

        [Test]
        public void ThrowDuringReplay_KeepsTheSubscription_WithoutGapOrDuplicate()
        {
            _hub.Publish(Typed("alpha", "typed-1"));
            var live = new List<TranscriptChangeBatch>();
            IDisposable subscription;
            // The replay runs inside Subscribe and its throw is reported as a console error on purpose.
            using (QuietConsole.HideAll())
            {
                subscription = _transcripts.Subscribe(batch =>
                {
                    if (batch.Changes[0].Origin == TranscriptChangeOrigin.Replay)
                        throw new InvalidOperationException("sentinel-secret");
                    live.Add(batch);
                });
            }

            using (subscription)
            {
                _hub.Publish(Typed("bravo", "typed-2"));

                Assert.That(live.SelectMany(batch => batch.Changes).Select(change => change.EntryId),
                    Is.EqualTo(new[] { "typed-2", "typed-2" }));
            }
        }

        [Test]
        public void ClearHistoryInsideACallback_LaterSubscribersGetTheBatchFirst_ThenEveryoneGetsTheReset()
        {
            using IDisposable first = _transcripts.Subscribe(batch =>
            {
                Record("first", batch);
                if (batch.Changes.Any(change => change.Kind == TranscriptChangeKind.Added)) _transcripts.ClearHistory();
            });
            using IDisposable second = _transcripts.Subscribe(batch => Record("second", batch));

            _hub.Publish(Typed("alpha", "typed-1"));

            Assert.That(_log, Is.EqualTo(new[]
            {
                "first:Added,Finalized", "second:Added,Finalized", "first:Reset", "second:Reset"
            }));
            Assert.That(_transcripts.CurrentTimeline.Entries, Is.Empty);
        }

        [Test]
        public void TypedSendInsideACallback_ArrivesAfterTheCurrentBatchHasReachedEverySubscriber()
        {
            using IDisposable first = _transcripts.Subscribe(batch =>
            {
                Record("first", batch);
                if (batch.Changes.Any(change => change.EntryId == "typed-1"))
                    _hub.Publish(Typed("bravo", "typed-2"));
            });
            var versions = new List<long>();
            using IDisposable second = _transcripts.Subscribe(batch =>
            {
                Record("second", batch);
                versions.Add(batch.Version);
            });

            _hub.Publish(Typed("alpha", "typed-1"));

            Assert.That(_log, Is.EqualTo(new[]
            {
                "first:Added,Finalized", "second:Added,Finalized", "first:Added,Finalized", "second:Added,Finalized"
            }));
            Assert.That(versions, Is.Ordered.Ascending);
            Assert.That(_transcripts.CurrentTimeline.Entries.Select(entry => entry.Id),
                Is.EqualTo(new[] { "typed-1", "typed-2" }));
        }

        [Test]
        public void DisposeInsideACallback_StopsTheRestOfTheBatchAndQueuedBatches()
        {
            IDisposable second = null;
            var finalized = new List<TranscriptChange>();
            IDisposable finals = null;
            using IDisposable first = _transcripts.Subscribe(batch =>
            {
                Record("first", batch);
                if (!batch.Changes.Any(change => change.EntryId == "typed-1")) return;
                _hub.Publish(Typed("bravo", "typed-2"));
                second.Dispose();
                finals.Dispose();
            });
            second = _transcripts.Subscribe(batch => Record("second", batch));
            finals = _transcripts.SubscribeFinalized(finalized.Add);

            _hub.Publish(Typed("alpha", "typed-1"));
            _hub.Publish(Typed("charlie", "typed-3"));

            Assert.That(_log, Is.EqualTo(new[]
            {
                "first:Added,Finalized", "first:Added,Finalized", "first:Added,Finalized"
            }));
            Assert.That(finalized, Is.Empty);
        }

        [Test]
        public void SubscribeInsideACallback_ReplaysThatBatchsHistory_ThenReceivesTheQueuedBatches()
        {
            var late = new List<TranscriptChangeBatch>();
            IDisposable lateSubscription = null;
            using IDisposable first = _transcripts.Subscribe(batch =>
            {
                if (lateSubscription != null) return;
                _hub.Publish(Typed("bravo", "typed-2"));
                lateSubscription = _transcripts.Subscribe(late.Add);
            });

            _hub.Publish(Typed("alpha", "typed-1"));
            _hub.Publish(Typed("charlie", "typed-3"));
            lateSubscription.Dispose();

            Assert.That(late.Select(batch => batch.Changes.Select(change => (change.Kind, change.Origin, change.EntryId))),
                Is.EqualTo(new[]
                {
                    new[] { (TranscriptChangeKind.Added, TranscriptChangeOrigin.Replay, "typed-1") },
                    new[]
                    {
                        (TranscriptChangeKind.Added, TranscriptChangeOrigin.Live, "typed-2"),
                        (TranscriptChangeKind.Finalized, TranscriptChangeOrigin.Live, "typed-2")
                    },
                    new[]
                    {
                        (TranscriptChangeKind.Added, TranscriptChangeOrigin.Live, "typed-3"),
                        (TranscriptChangeKind.Finalized, TranscriptChangeOrigin.Live, "typed-3")
                    }
                }));
        }

        [Test]
        public void OffTheMainThread_SubscriptionsAndClearHistoryThrow_AndReadsWork()
        {
            var scheduler = new ThreadScheduler();
            using var transcripts = new ConvaiTranscripts(_engine, scheduler);
            IDisposable subscription = transcripts.Subscribe(_ => { });
            _hub.Publish(Typed("alpha", "typed-1"));
            scheduler.OnMainThread = false;

            Assert.Throws<InvalidOperationException>(() => transcripts.Subscribe(_ => { }));
            Assert.Throws<InvalidOperationException>(() => transcripts.SubscribeFinalized(_ => { }));
            Assert.Throws<InvalidOperationException>(() => transcripts.SubscribeCaptions(_ => { }));
            Assert.Throws<InvalidOperationException>(() => transcripts.ClearHistory());
            Assert.Throws<InvalidOperationException>(() => subscription.Dispose());
            Assert.That(transcripts.CurrentTimeline.Entries.Single().Id, Is.EqualTo("typed-1"));
            Assert.That(transcripts.GetEntries().Entries, Has.Count.EqualTo(1));
            Assert.That(transcripts.TryGetEntry("typed-1", out _), Is.True);
            Assert.That(transcripts.Export(), Does.Contain("alpha"));

            scheduler.OnMainThread = true;
            subscription.Dispose();
        }

        [Test]
        public void AfterDispose_SubscribeRegistersNothing_AndClearHistoryDoesNothing()
        {
            var received = new List<TranscriptChangeBatch>();
            _hub.Publish(Typed("alpha", "typed-1"));
            _transcripts.Dispose();

            IDisposable subscription = _transcripts.Subscribe(received.Add);
            IDisposable finals = _transcripts.SubscribeFinalized(_ => received.Add(null));
            IDisposable captions = _transcripts.SubscribeCaptions(_ => received.Add(null));
            _transcripts.ClearHistory();
            _hub.Publish(Typed("bravo", "typed-2"));

            Assert.That(received, Is.Empty, "Not even a replay.");
            Assert.That(_engine.CurrentTimeline.CommittedTurns.Count, Is.EqualTo(2), "The history was not cleared.");
            Assert.DoesNotThrow(() =>
            {
                subscription.Dispose();
                finals.Dispose();
                captions.Dispose();
            });
        }

        // The engine's clear publishes its captions while the facade is clearing; a change a caption callback causes
        // then is delivered after the Reset, finalized, instead of being dropped with the clear's own batch.
        [Test]
        public void ClearHistory_AChangeCausedByACaptionCallbackDuringTheClear_IsDeliveredAfterTheReset()
        {
            var received = new List<TranscriptChangeBatch>();
            var finalized = new List<TranscriptChange>();
            _hub.Publish(Voice("alpha", TranscriptionPhase.Interim));
            using IDisposable subscription = _transcripts.Subscribe(received.Add,
                new TranscriptSubscriptionOptions { Replay = false });
            using IDisposable finals = _transcripts.SubscribeFinalized(finalized.Add);
            using IDisposable captions = _transcripts.SubscribeCaptions(caption =>
            {
                if (caption.State == TranscriptCaptionState.Cleared) _hub.Publish(Typed("bravo", "typed-2"));
            });

            _transcripts.ClearHistory();

            Assert.That(received.Select(batch => string.Join(",", Kinds(batch))),
                Is.EqualTo(new[] { "Reset", "Added,Finalized" }));
            Assert.That(finalized.Select(change => change.EntryId), Is.EqualTo(new[] { "typed-2" }));
            Assert.That(_transcripts.CurrentTimeline.Entries.Single().Id, Is.EqualTo("typed-2"));
        }

        // A reply cleared mid-sentence would otherwise leave its subtitle up: views only take down final captions.
        [Test]
        public void ClearHistory_ACaptionStillBeingSpoken_ArrivesOnceMoreAsCleared()
        {
            _hub.Publish(ReplyDelta("First line. Second line."));
            _hub.Publish(Line("First line."));
            var captions = new List<TranscriptCaption>();
            var finalOnly = new List<TranscriptCaption>();
            var openOnly = new List<TranscriptCaption>();
            var otherSpeaker = new List<TranscriptCaption>();
            using IDisposable opens = _transcripts.SubscribeCaptions(openOnly.Add,
                new TranscriptCaptionSubscriptionOptions { IncludeFinal = false });
            openOnly.Clear();
            using IDisposable others = _transcripts.SubscribeCaptions(otherSpeaker.Add,
                new TranscriptCaptionSubscriptionOptions { SpeakerId = "npc-2" });
            using IDisposable all = _transcripts.SubscribeCaptions(captions.Add);
            using IDisposable finals = _transcripts.SubscribeCaptions(finalOnly.Add,
                new TranscriptCaptionSubscriptionOptions { IncludeOpen = false });
            captions.Clear();

            _transcripts.ClearHistory();

            TranscriptCaption cleared = captions.Single();
            Assert.That(cleared.State, Is.EqualTo(TranscriptCaptionState.Cleared));
            Assert.That(cleared.IsFinal, Is.True);
            Assert.That(cleared.WasInterrupted, Is.False, "A local clear is not a barge-in.");
            Assert.That((cleared.TurnId, cleared.Speaker.Id, cleared.Text), Is.EqualTo(("reply-1", "npc-1", "First line.")));
            Assert.That(finalOnly, Is.Empty, "A subscriber that never showed the active caption gets nothing.");
            Assert.That(otherSpeaker, Is.Empty, "A subscriber filtered to another speaker never showed it either.");
            Assert.That(openOnly.Select(caption => (caption.TurnId, caption.State)),
                Is.EqualTo(new[] { ("reply-1", TranscriptCaptionState.Cleared) }),
                "A live-only subscriber showed the active caption, so it is told to take it down.");
            Assert.That(_transcripts.CurrentCaptions.Captions, Is.Empty);
        }

        [Test]
        public void ClearHistory_AFinishedCaption_IsNotSentAgain()
        {
            _hub.Publish(ReplyDelta("Done."));
            _hub.Publish(Line("Done."));
            _hub.Publish(CharacterTurnCompleted.Create("npc-1", "participant-1", false, turnId: "reply-1"));
            var captions = new List<TranscriptCaption>();
            using IDisposable subscription = _transcripts.SubscribeCaptions(captions.Add,
                new TranscriptCaptionSubscriptionOptions { Replay = false });

            _transcripts.ClearHistory();

            Assert.That(captions, Is.Empty, "A final caption is already on its way off screen.");
        }

        [Test]
        public void ClearHistory_ASubscriptionMadeAfterTheClear_GetsNoClearedCaption()
        {
            _hub.Publish(ReplyDelta("First line."));
            _hub.Publish(Line("First line."));
            _transcripts.ClearHistory();
            var captions = new List<TranscriptCaption>();

            using IDisposable subscription = _transcripts.SubscribeCaptions(captions.Add);
            _hub.Publish(Voice("alpha", TranscriptionPhase.Interim));

            Assert.That(captions.Select(caption => (caption.Text, caption.State)),
                Is.EqualTo(new[] { ("alpha", TranscriptCaptionState.Active) }));
        }

        // As for Subscribe: inside a callback the replay is what was delivered so far, and the queued captions follow.
        [Test]
        public void SubscribeCaptionsInsideACallback_ReplaysTheDeliveredCaptions_ThenReceivesTheQueuedOnes()
        {
            var captions = new List<string>();
            IDisposable captionSubscription = null;
            _hub.Publish(Voice("alpha", TranscriptionPhase.Interim));
            using IDisposable subscription = _transcripts.Subscribe(
                _ => captionSubscription ??= _transcripts.SubscribeCaptions(caption => captions.Add(caption.Text)),
                new TranscriptSubscriptionOptions { Replay = false });

            _hub.Publish(Voice("alpha bravo", TranscriptionPhase.Interim));
            _hub.Publish(Voice("alpha bravo charlie", TranscriptionPhase.Interim));

            Assert.That(captionSubscription, Is.Not.Null);
            Assert.That(captions, Is.EqualTo(new[] { "alpha", "alpha bravo", "alpha bravo charlie" }));
        }

        [Test]
        public void DisposingASubscriptionAgain_IsANoOpOnAnyThread()
        {
            var scheduler = new ThreadScheduler();
            using var transcripts = new ConvaiTranscripts(_engine, scheduler);
            IDisposable subscription = transcripts.Subscribe(_ => { });
            IDisposable captions = transcripts.SubscribeCaptions(_ => { });
            subscription.Dispose();
            captions.Dispose();
            scheduler.OnMainThread = false;

            Assert.DoesNotThrow(() =>
            {
                subscription.Dispose();
                captions.Dispose();
            });
            scheduler.OnMainThread = true;
        }

        private void Record(string name, TranscriptChangeBatch batch) =>
            _log.Add($"{name}:{string.Join(",", Kinds(batch))}");

        private static IEnumerable<TranscriptChangeKind> Kinds(TranscriptChangeBatch batch) =>
            batch.Changes.Select(change => change.Kind);

        private static PlayerTranscriptReceived Typed(string text, string id) =>
            PlayerTranscriptReceived.CreateTypedText("player-1", "You", text, id);

        private static PlayerTranscriptReceived Voice(string text, TranscriptionPhase phase) =>
            PlayerTranscriptReceived.Create(
                "player-1", "You", text, phase, turnId: "voice-1", messageId: "voice-1");

        private static CharacterTranscriptReceived ReplyDelta(string text) =>
            new(
                "npc-1",
                "Npc",
                text,
                TranscriptLifecycle.Streaming,
                participantId: "participant-1",
                turnId: "reply-1",
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview);

        private static CharacterSpokenLine Line(string text) =>
            CharacterSpokenLine.Create("participant-1", text, characterId: "npc-1", turnId: "reply-1");

        /// <summary>Reports the caller as on or off Unity's main thread, as the test sets it.</summary>
        private sealed class ThreadScheduler : IUnityScheduler
        {
            public bool OnMainThread { get; set; } = true;
            public void ScheduleOnMainThread(Action action) => action?.Invoke();
            public bool IsMainThread() => OnMainThread;
        }
    }
}
