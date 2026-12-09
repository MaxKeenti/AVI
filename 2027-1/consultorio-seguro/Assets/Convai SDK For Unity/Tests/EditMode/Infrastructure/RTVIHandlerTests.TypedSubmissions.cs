using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Models;
using Convai.Runtime.Facades;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Transcripts;
using Convai.Tests.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     A typed line from send to echo: the room manager publishes its entry, the handler registers it before the
    ///     send, and the server's echo (with or without the line's id) or its absence settles the entry.
    /// </summary>
    public partial class RTVIHandlerTests
    {
        [Test]
        public void IdenticalTextSentTwice_EachEchoBindsToItsOwnEntry_OldestFirst()
        {
            RtviTestContext context = CreateContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            List<FinalUserTranscriptionReceived> echoes = Collect<FinalUserTranscriptionReceived>(context);

            SendTyped(context, "Same words", "typed-1");
            SendTyped(context, "Same words", "typed-2");
            context.Gateway.ProcessIncoming(Echo("same words."));
            context.Gateway.ProcessIncoming(Echo("Same words"));

            Assert.That(echoes.Select(e => e.MessageId), Is.EqualTo(new[] { "typed-1", "typed-2" }));
            Assert.That(transcripts.CurrentTimeline.Entries.Select(e => (e.Id, e.Source, e.Correlation.SubmissionId)),
                Is.EqualTo(new[]
                {
                    ("typed-1", TranscriptEntrySource.TypedInput, "typed-1"),
                    ("typed-2", TranscriptEntrySource.TypedInput, "typed-2")
                }));
        }

        [Test]
        public void EchoArrivingBeforeTheSendCompletes_BindsToItsEntry()
        {
            RtviTestContext context = CreateContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            List<FinalUserTranscriptionReceived> echoes = Collect<FinalUserTranscriptionReceived>(context);
            var send = new TaskCompletionSource<bool>();
            context.Transport.SendCompletion = () => send.Task;

            SendTyped(context, "Typed line", "typed-1");
            context.Gateway.ProcessIncoming(Echo("Typed line."));
            WithoutSynchronizationContext(() => send.SetResult(true));

            Assert.That(echoes.Single().MessageId, Is.EqualTo("typed-1"));
            TranscriptEntry entry = transcripts.CurrentTimeline.Entries.Single();
            Assert.That((entry.Id, entry.Text, entry.Source, entry.Outcome, entry.Flags), Is.EqualTo(
                ("typed-1", "Typed line.", TranscriptEntrySource.TypedInput, TranscriptOutcome.Completed,
                    TranscriptEntryFlags.None)));
        }

        // The standard pipeline echoes the text alone; OpenAI Realtime and Gemini Live echo the line's id.
        [TestCase(false, TranscriptCorrelationQuality.Inferred)]
        [TestCase(true, TranscriptCorrelationQuality.Explicit)]
        public void Echo_RecordsWhetherItNamedTheSubmission(bool echoesId, TranscriptCorrelationQuality expected)
        {
            RtviTestContext context = CreateContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            List<FinalUserTranscriptionReceived> echoes = Collect<FinalUserTranscriptionReceived>(context);

            SendTyped(context, "Typed line", "typed-1");
            context.Gateway.ProcessIncoming(Echo("Typed line", echoesId ? "typed-1" : null));

            Assert.That((echoes.Single().MessageId, echoes.Single().MessageIdQuality),
                Is.EqualTo(("typed-1", expected)));
            TranscriptEntry entry = transcripts.CurrentTimeline.Entries.Single();
            Assert.That((entry.Correlation.SubmissionId, entry.Correlation.Quality), Is.EqualTo(("typed-1", expected)));
        }

        [Test]
        public void AsyncSendFailure_AbortsTheEntryAsSendFailed_AndItsEchoIsNoLongerExpected()
        {
            // The failed send is reported as an error, which must not fail this test.
            using QuietConsole quiet = QuietConsole.HideAll();
            RtviTestContext context = CreateContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            List<FinalUserTranscriptionReceived> echoes = Collect<FinalUserTranscriptionReceived>(context);
            var batches = new List<TranscriptChangeBatch>();
            var send = new TaskCompletionSource<bool>();
            context.Transport.SendCompletion = () => send.Task;
            SendTyped(context, "Typed line", "typed-1");
            using IDisposable subscription = transcripts.Subscribe(batches.Add,
                new TranscriptSubscriptionOptions { Replay = false });

            WithoutSynchronizationContext(() =>
                send.SetException(new InvalidOperationException("data channel unavailable")));

            TranscriptChange change = batches.Single().Changes.Single();
            Assert.That((change.Kind, change.EntryId), Is.EqualTo((TranscriptChangeKind.Updated, "typed-1")));
            Assert.That((change.Entry.IsFinal, change.Entry.Outcome, change.Entry.AbortReason, change.Entry.Completion),
                Is.EqualTo((true, TranscriptOutcome.Aborted, "send_failed", TranscriptCompletion.LocalRecovery)));
            Assert.That(change.Entry.Source, Is.EqualTo(TranscriptEntrySource.TypedInput));

            context.Gateway.ProcessIncoming(Echo("Typed line"));
            Assert.That(echoes.Single().MessageId, Is.Empty, "a line that was never sent has no echo to match");
        }

        [Test]
        public void NoEchoWithin30Seconds_MarksDeliveryUnknown_ThenALateEchoClearsIt()
        {
            RtviTestContext context = CreateContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var delay = new ManualDelay();
            context.Handler.TypedTextEchoDelay = delay.Delay;
            var batches = new List<TranscriptChangeBatch>();
            SendTyped(context, "Typed line", "typed-1");
            using IDisposable subscription = transcripts.Subscribe(batches.Add,
                new TranscriptSubscriptionOptions { Replay = false });
            Assert.That(delay.Requested, Is.EqualTo(new[] { 30000 }));

            delay.Elapse();

            TranscriptChange unknown = batches.Single().Changes.Single();
            Assert.That(unknown.Kind, Is.EqualTo(TranscriptChangeKind.Updated));
            Assert.That((unknown.Entry.Flags, unknown.Entry.Outcome),
                Is.EqualTo((TranscriptEntryFlags.DeliveryUnknown, TranscriptOutcome.Completed)));

            context.Gateway.ProcessIncoming(Echo("Typed line!", "typed-1"));

            TranscriptChange cleared = batches.Last().Changes.Single();
            Assert.That(cleared.Kind, Is.EqualTo(TranscriptChangeKind.Corrected));
            Assert.That((cleared.Entry.Flags, cleared.Entry.Text, cleared.Entry.Source, cleared.Entry.Correlation.Quality),
                Is.EqualTo((TranscriptEntryFlags.None, "Typed line!", TranscriptEntrySource.TypedInput,
                    TranscriptCorrelationQuality.Explicit)));
        }

        [Test]
        public void EchoedLine_IsNotReportedAsOfUnknownDelivery()
        {
            RtviTestContext context = CreateContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            using var transcripts = new ConvaiTranscripts(engine);
            var delay = new ManualDelay();
            context.Handler.TypedTextEchoDelay = delay.Delay;
            SendTyped(context, "Typed line", "typed-1");
            context.Gateway.ProcessIncoming(Echo("Typed line"));

            delay.Elapse();

            Assert.That(transcripts.CurrentTimeline.Entries.Single().Flags, Is.EqualTo(TranscriptEntryFlags.None));
        }

        // The echo window stays 10 s: after it a lost echo no longer holds back the player's speech.
        [Test]
        public void LostEcho_DoesNotSuppressSpeechAfterTheEchoWindow()
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            RtviTestContext context = CreateContext(utcNow: () => now);

            context.Handler.SendData(new RTVIUserTextMessage("hello", "typed-1"));
            now = now.AddSeconds(11);
            context.Gateway.ProcessIncoming(CreateSimpleInboundPacket("user-started-speaking"));
            context.Gateway.ProcessIncoming(CreateUserTranscriptionPacket("hello", isFinal: false));

            Assert.That(context.PlayerSession.StartedSessionIds, Has.Count.EqualTo(1));
            Assert.That(context.PlayerSession.Transcriptions.Select(entry => entry.Phase), Is.EqualTo(new[]
            {
                TranscriptionPhase.Listening,
                TranscriptionPhase.Interim
            }));
        }

        // As the room manager sends a line: its entry first, then the send.
        private static void SendTyped(RtviTestContext context, string text, string id)
        {
            context.EventHub.Publish(PlayerTranscriptReceived.CreateTypedText("player-1", "You", text, id));
            WithoutSynchronizationContext(() => context.Handler.SendData(new RTVIUserTextMessage(text, id)));
        }

        private static ProtocolPacket Echo(string text, string messageId = null)
        {
            var data = new JObject { ["text"] = text };
            if (messageId != null) data["message_id"] = messageId;
            return CreateServerMessagePacket("final-user-transcription", data);
        }

        // The handler's awaits then resume inline, so a completion the test triggers is handled when this returns.
        private static void WithoutSynchronizationContext(Action action)
        {
            SynchronizationContext context = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                action();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(context);
            }
        }
    }
}
