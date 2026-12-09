using System;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Models;
using Convai.Runtime.Facades;
using Convai.Runtime.Transcripts;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>Real transcript change batches, for test assemblies that cannot build the engine themselves.</summary>
    public static class TranscriptBatchFixture
    {
        /// <summary>A real offline engine/facade session for consumer assemblies without SDK internals access.</summary>
        public sealed class Session : IDisposable
        {
            private readonly RoomTranscriptEngine _engine;
            public FakeEventHub Hub { get; } = new();
            public ConvaiTranscripts Transcripts { get; }

            public Session(int maxClosedTurns = 100)
            {
                _engine = new RoomTranscriptEngine(Hub, null, () => DateTime.UtcNow, maxClosedTurns: maxClosedTurns);
                Transcripts = new ConvaiTranscripts(_engine);
            }

            public void SetPresentationEnabled(bool enabled) => Transcripts.SetPresentationEnabled(enabled);

            public void Dispose()
            {
                Transcripts.Dispose();
                _engine.Dispose();
            }
        }

        /// <summary>The batch that adds one typed player message with <paramref name="text" />.</summary>
        public static TranscriptChangeBatch TypedMessageBatch(string text)
        {
            var hub = new FakeEventHub();
            using var engine = new RoomTranscriptEngine(hub);
            using var transcripts = new ConvaiTranscripts(engine);
            TranscriptChangeBatch added = null;
            using IDisposable subscription = transcripts.Subscribe(batch => added = batch,
                new TranscriptSubscriptionOptions { Replay = false });

            hub.Publish(PlayerTranscriptReceived.CreateTypedText("player-1", "You", text, "typed-1"));
            return added;
        }
    }
}
