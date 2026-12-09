using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    public partial class RTVIHandlerTests
    {
        // OpenAI-backed characters send two bot-llm-started and two bot-llm-stopped per reply. The empty first start
        // used to close as a reply of its own and publish a completion nothing was shown for.
        [TestCase(true)]
        [TestCase(false)]
        public void RepeatedBotLlmStarted_IsOneReplyThatCompletesOnce(bool speechOn)
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);
            if (!speechOn) context.Handler.SendData(new RTVITtsToggle(false));

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            Assert.That(completions, Is.Empty, "the repeated start closes nothing");
            context.Gateway.ProcessIncoming(ReplyText("Morning, everyone."));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            if (speechOn)
            {
                context.Gateway.ProcessIncoming(Speaking(true, "cs-1:r1"));
                context.Gateway.ProcessIncoming(Speaking(false, "cs-1:r1"));
                context.Gateway.ProcessIncoming(TurnCompleted(false, "cs-1:r1"));
            }

            CharacterTurnCompleted completion = completions.Single();
            Assert.AreEqual(transcripts.Single().TurnId, completion.TurnId);
            Assert.IsFalse(completion.WasInterrupted);
            Assert.AreEqual(!speechOn, completion.IsSynthesized);
        }

        // With speech on only the server's completion ends a reply, which it may drop for an empty one. The model's
        // stop still ends the repeat window, so the next start is a new, later turn a release mark can wait for.
        [Test]
        public void BotLlmStartedAfterAnEmptyReplyStopped_StartsANewLaterTurn()
        {
            RtviTestContext context = CreateSlotContext();
            List<CharacterTranscriptReceived> transcripts = Collect<CharacterTranscriptReceived>(context);
            List<CharacterTurnCompleted> completions = Collect<CharacterTurnCompleted>(context);

            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-stopped", "participant-1"));
            context.Gateway.ProcessIncoming(CreateInboundPacket("bot-llm-started", "participant-1"));
            context.Gateway.ProcessIncoming(ReplyText("Over here."));

            CharacterTurnCompleted completion = completions.Single();
            Assert.IsFalse(completion.WasInterrupted);
            Assert.IsTrue(completion.IsSynthesized);
            Assert.IsTrue(CharacterResponseState.TryGetTurnNumber(completion.TurnId, out long emptyTurn));
            Assert.IsTrue(CharacterResponseState.IsTurnAfter(transcripts.Single().TurnId, emptyTurn));
        }
    }
}
