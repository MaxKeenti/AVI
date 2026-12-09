using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Transcripts;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using TestCharacterAgent = Convai.Tests.EditMode.Infrastructure.RTVIHandlerTests.TestCharacterAgent;
using static Convai.Tests.EditMode.Infrastructure.RTVIHandlerTests;
using static Convai.Tests.EditMode.Transcripts.TranscriptWireFixtures;

namespace Convai.Tests.EditMode.Transcripts
{
    /// <summary>
    ///     Pins what the SDK publishes today for each transcript message shape the Convai backend sends, by
    ///     driving raw packets through the real <c>RTVIHandler</c>.
    /// </summary>
    public sealed class TranscriptWireContractTests
    {
        [TestCase(UserInterimV1, UserFinalV1, VoiceFinalV1)]
        [TestCase(UserInterimV2, UserFinalV2, VoiceFinalV2)]
        public void VoiceTranscription_PublishesItsPhasesInOrder(string interim, string final, string processed)
        {
            RtviTestContext context = CreateWireContext();
            var speaking = new List<PlayerSpeakingStateChanged>();
            var processedFinals = new List<FinalUserTranscriptionReceived>();
            context.EventHub.Subscribe<PlayerSpeakingStateChanged>(speaking.Add);
            context.EventHub.Subscribe<FinalUserTranscriptionReceived>(processedFinals.Add);

            Inject(context, interim, final, processed);

            Assert.That(context.PlayerSession.Transcriptions.Select(e => (e.Phase, e.Text)), Is.EqualTo(new[]
            {
                (TranscriptionPhase.Listening, ""),
                (TranscriptionPhase.Interim, "alpha"),
                (TranscriptionPhase.AsrFinal, "alpha bravo"),
                (TranscriptionPhase.Completed, "")
            }), "The processed text is published as FinalUserTranscriptionReceived, not as a player phase.");
            string session = context.PlayerSession.StartedSessionIds.Single();
            Assert.That(context.PlayerSession.Transcriptions.Select(e => e.TurnId), Is.All.EqualTo(session));
            Assert.That(context.PlayerSession.Transcriptions.Last().SpeakerInfo.ParticipantId, Is.EqualTo("PA_player"),
                "The completed turn carries the speaker of its processed final.");
            Assert.That(speaking.Select(e => (e.IsSpeaking, e.SessionId)),
                Is.EqualTo(new[] { (true, session), (false, session) }),
                "The interim starts the speech and the final ends it; no speaking event was sent.");
            FinalUserTranscriptionReceived voiceFinal = processedFinals.Single();
            Assert.That((voiceFinal.Text, voiceFinal.MessageId, voiceFinal.SpeakerId, voiceFinal.ParticipantId),
                Is.EqualTo(("Alpha bravo.", "", "speaker-1", "PA_player")),
                "A voice final carries no id to match it to its transcript.");
        }

        [Test]
        public void RealtimeVoiceFinal_OutsideAServerMessage_IsTheProcessedFinal()
        {
            RtviTestContext context = CreateWireContext();
            var processedFinals = new List<FinalUserTranscriptionReceived>();
            context.EventHub.Subscribe<FinalUserTranscriptionReceived>(processedFinals.Add);

            Inject(context, UserInterimV2, UserFinalV2, RealtimeVoiceFinalTopLevel);

            Assert.That(processedFinals.Select(e => e.Text), Is.EqualTo(new[] { "Alpha bravo." }));
        }

        [Test]
        public void StandardTypedEcho_WithoutAnId_ResolvesToTheTypedSubmission_AndAddsNoPlayerRow()
        {
            RtviTestContext context = CreateWireContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            var speaking = new List<PlayerSpeakingStateChanged>();
            var processedFinals = new List<FinalUserTranscriptionReceived>();
            context.EventHub.Subscribe<PlayerSpeakingStateChanged>(speaking.Add);
            context.EventHub.Subscribe<FinalUserTranscriptionReceived>(processedFinals.Add);

            // The room sends the text, then shows it as the player's row under the submission's id.
            context.Handler.SendData(new RTVIUserTextMessage(TypedText, TypedSubmissionId));
            PublishTypedRow(context, TypedText, TypedSubmissionId, SpeakerInfo.Empty);
            Inject(context, StandardTypedEchoTranscription, StandardTypedEchoFinal);

            Assert.That(processedFinals.Select(e => (e.MessageId, e.Text)),
                Is.EqualTo(new[] { (TypedSubmissionId, TypedText) }),
                "The echo is matched to the submission by its text.");
            Assert.That(context.PlayerSession.Transcriptions, Is.Empty, "The echo never reaches the voice path.");
            Assert.That(context.PlayerSession.StartedSessionIds, Is.Empty);
            Assert.That(speaking, Is.Empty);
            TranscriptTurnSnapshot row = engine.CurrentTimeline.ActiveTurns
                .Concat(engine.CurrentTimeline.CommittedTurns)
                .Single(turn => turn.Participant.Kind == TranscriptParticipantKind.Player);
            Assert.That((row.TurnId, row.DisplayText), Is.EqualTo((TypedSubmissionId, TypedText)));
        }

        [TestCase(RealtimeTypedEchoV1)]
        [TestCase(RealtimeTypedEchoV2)]
        public void RealtimeTypedEcho_CarriesTheSubmissionId(string echo)
        {
            RtviTestContext context = CreateWireContext();
            var processedFinals = new List<FinalUserTranscriptionReceived>();
            context.EventHub.Subscribe<FinalUserTranscriptionReceived>(processedFinals.Add);

            context.Handler.SendData(new RTVIUserTextMessage(TypedText, TypedSubmissionId));
            Inject(context, echo);

            Assert.That(processedFinals.Select(e => (e.MessageId, e.Text)),
                Is.EqualTo(new[] { (TypedSubmissionId, TypedText) }));
            Assert.That(context.PlayerSession.Transcriptions, Is.Empty);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BotLlmTextDeltas_ArePublishedVerbatimAndInOrder(bool protocolV2)
        {
            RtviTestContext context = CreateWireContext();
            var transcripts = new List<CharacterTranscriptReceived>();
            context.EventHub.Subscribe<CharacterTranscriptReceived>(transcripts.Add);

            Inject(context, BotLlmStarted);
            Inject(context, protocolV2 ? ReplyLlmTextV2 : ReplyLlmTextV1);

            Assert.That(transcripts.Select(e => e.Text), Is.EqualTo(ReplyDeltaTexts),
                "Repeated and whitespace-only deltas are part of the reply.");
            Assert.That(transcripts.Select(e => (e.SourceKind, e.Lifecycle, e.IsFinal, e.IsSpoken, e.CharacterId)),
                Is.All.EqualTo((TranscriptSegmentSourceKind.BotLlmPreview, TranscriptLifecycle.Streaming, false, false,
                    "char-1")));
            Assert.That(transcripts.Select(e => e.TurnId).Distinct().Count(), Is.EqualTo(1));
        }

        [Test]
        public void BotTranscription_AfterLlmText_IsOnlyASentenceEnd()
        {
            RtviTestContext context = CreateWireContext();
            using var engine = new RoomTranscriptEngine(context.EventHub);
            var transcripts = new List<CharacterTranscriptReceived>();
            var lines = new List<string>();
            context.EventHub.Subscribe<CharacterTranscriptReceived>(transcripts.Add);
            context.EventHub.Subscribe<CharacterSpokenLine>(e => lines.Add(e.Text));

            Inject(context, BotLlmStarted, KeeperLlmTextStart, KeeperLlmTextEnd, KeeperBotTranscription, BotLlmStopped,
                BotStartedSpeaking);

            Assert.That(transcripts.Select(e => e.SourceKind), Is.EqualTo(new[]
            {
                TranscriptSegmentSourceKind.BotLlmPreview, TranscriptSegmentSourceKind.BotLlmPreview
            }));
            Assert.That(engine.CurrentTimeline.ActiveTurns
                    .Concat(engine.CurrentTimeline.CommittedTurns)
                    .Where(turn => turn.Participant.Kind == TranscriptParticipantKind.Character)
                    .Select(turn => turn.DisplayText),
                Is.EqualTo(new[] { "The keeper waves." }));
            Assert.That(lines, Is.EqualTo(new[] { "The keeper waves." }),
                "The sentence end becomes one spoken line once the character speaks.");
        }

        [Test]
        public void GroupLineReply_IsAssembledVerbatim_KeepingARepeatedWordAndAPossessiveToken()
        {
            RtviTestContext context = CreateWireContext();
            using RoomTranscriptEngine engine = CreateLineEngine(context);

            Inject(context, PossessiveReplyPackets());
            Assert.That(CharacterText(engine), Is.EqualTo(PossessiveReply));

            Inject(context, PossessiveLineEnded);
            Assert.That(CharacterText(engine), Is.EqualTo(PossessiveReply), "The line text matches; nothing changes.");
        }

        [Test]
        public void GroupLineReply_ThatLostDeltasInTheMiddle_IsRepairedByItsCompletedLineText()
        {
            RtviTestContext context = CreateWireContext();
            using RoomTranscriptEngine engine = CreateLineEngine(context);

            // The data channel dropped the bot-llm-text messages " the" and " keeper".
            Inject(context, PossessiveReplyPackets(4, 5));
            Assert.That(CharacterText(engine),
                Is.EqualTo("The best part was’s lamp, lit every night by hand. Ryan, did you see it?"));

            Inject(context, PossessiveLineEnded);
            Assert.That(CharacterText(engine), Is.EqualTo(PossessiveReply));
        }

        [Test]
        public void BotOutput_WordProgressAndUnspokenSegment_CarryWhatTheServerSent()
        {
            RtviTestContext context = CreateWireContext();
            var transcripts = new List<CharacterTranscriptReceived>();
            context.EventHub.Subscribe<CharacterTranscriptReceived>(transcripts.Add);

            Inject(context, BotLlmStarted, LampLlmText, BotStartedSpeaking, BotOutputNew, BotOutputInProgress,
                BotOutputCompleted, BotOutputNotSpoken);

            CharacterTranscriptReceived[] outputs = transcripts
                .Where(e => e.SourceKind == TranscriptSegmentSourceKind.BotOutput)
                .ToArray();
            Assert.That(outputs.Select(e => (e.Text, e.OutputSegmentId, e.SpokenProgress?.Status,
                    e.SpokenProgress?.SpokenText, e.SpokenProgress?.RemainingText, e.IsSpoken, e.WillBeSpoken)),
                Is.EqualTo(new (string, long?, TranscriptSpokenStatus?, string, string, bool, bool?)[]
                {
                    ("The lamp turns.", 2340, TranscriptSpokenStatus.New, "", "The lamp turns.", false, true),
                    ("The lamp turns.", 2340, TranscriptSpokenStatus.InProgress, "The lamp", " turns.", true, true),
                    ("The lamp turns.", 2340, TranscriptSpokenStatus.Completed, "The lamp turns.", "", true, true),
                    ("Shown only.", 2341, null, null, null, false, false)
                }));
            Assert.That(outputs.Select(e => e.Lifecycle), Is.All.EqualTo(TranscriptLifecycle.Stable));
            Assert.That(transcripts.Select(e => e.TurnId).Distinct().Count(), Is.EqualTo(1),
                "Generated text and word progress share the reply's turn.");
        }

        [TestCase(TurnCompleted, false, false, "", true)]
        [TestCase(TurnCompletedWithoutId, false, false, "", false)]
        [TestCase(TurnInterrupted, true, false, "", true)]
        [TestCase(TurnInterruptedWithoutId, true, false, "", false)]
        [TestCase(TurnAborted, false, true, "audio_delivery_failed", true)]
        [TestCase(TurnAbortedWithoutId, false, true, "audio_delivery_failed", false)]
        [TestCase(TurnInterruptedAndAborted, true, true, "audio_delivery_failed", true)]
        [TestCase(TurnInterruptedAndAbortedWithoutId, true, true, "audio_delivery_failed", false)]
        public void BotTurnCompleted_InsideServerMessage_PublishesTheServerOutcome(string completion,
            bool interrupted, bool aborted, string abortReason, bool carriesResponseId)
        {
            RtviTestContext context = CreateWireContext();
            var transcripts = new List<CharacterTranscriptReceived>();
            var completions = new List<CharacterTurnCompleted>();
            context.EventHub.Subscribe<CharacterTranscriptReceived>(transcripts.Add);
            context.EventHub.Subscribe<CharacterTurnCompleted>(completions.Add);

            Inject(context, BotLlmStarted, LampLlmText, BotStartedSpeaking, BotStoppedSpeaking, completion);

            string turnId = transcripts.Single().TurnId;
            CharacterTurnCompleted done = completions.Single();
            Assert.That((done.CharacterId, done.ParticipantId, done.TurnId, done.IsSynthesized),
                Is.EqualTo(("char-1", AgentParticipant, turnId, false)));
            Assert.That((done.WasInterrupted, done.WasAborted, done.AbortReason),
                Is.EqualTo((interrupted, aborted, abortReason)));
            Assert.That(done.ResponseId, Is.EqualTo(carriesResponseId ? ServerResponseId : turnId),
                "Without a server id the completion names the reply's local turn id.");
        }

        [Test]
        public void SessionEnding_PublishesItsReasonAndWhetherToReconnect()
        {
            RtviTestContext context = CreateWireContext();
            var endings = new List<SessionEndingReceived>();
            context.EventHub.Subscribe<SessionEndingReceived>(endings.Add);

            Inject(context, SessionEndingIdle);

            SessionEndingReceived ending = endings.Single();
            Assert.That((ending.Reason, ending.Reconnectable, ending.Message, ending.CharacterId, ending.ParticipantId),
                Is.EqualTo(("idle_timeout", true, string.Empty, "char-1", AgentParticipant)));
        }

        [TestCase(ModelOutputWrapped)]
        [TestCase(ModelOutputTopLevel)]
        [TestCase(BotLlmTextRaw)]
        [TestCase(BotTtsText)]
        public void MessagesTheSdkDoesNotReadYet_PublishNoTranscriptAndLogNoContent(string packet)
        {
            RtviTestContext context = CreateWireContext();
            int transcriptEvents = 0;
            context.EventHub.Subscribe<CharacterTranscriptReceived>(_ => transcriptEvents++);
            context.EventHub.Subscribe<CharacterSpokenLine>(_ => transcriptEvents++);
            context.EventHub.Subscribe<FinalUserTranscriptionReceived>(_ => transcriptEvents++);
            context.EventHub.Subscribe<CharacterTurnCompleted>(_ => transcriptEvents++);

            Inject(context, packet);

            Assert.That(transcriptEvents, Is.Zero);
            Assert.That(context.PlayerSession.Transcriptions, Is.Empty);
            Assert.That(context.Logger.Entries.Where(e => e.Level == LogLevel.Error || e.Exception != null), Is.Empty,
                "A handler that threw is logged as an error.");
            Assert.That(context.Logger.Entries.Where(e => e.Message.Contains(UnreadContent)), Is.Empty);
        }

        private static RtviTestContext CreateWireContext()
        {
            RtviTestContext context = CreateContext();
            context.Registry.RegisterCharacter(new TestCharacterAgent("char-1", "Keeper"));
            context.Registry.SetParticipantId("char-1", AgentParticipant);
            return context;
        }

        private static void Inject(RtviTestContext context, params string[] packets)
        {
            foreach (string packet in packets)
                context.Gateway.ProcessIncoming(CreateRawPacket(packet, AgentParticipant));
        }

        // A group conversation line spoken by char-1, whose membership the engine resolves to it.
        private const string LineMembership = "membership-1";

        private const string PossessiveReply =
            "The best part was the keeper’s lamp, lit every night by hand. Ryan, did you see it?";

        // The reply as Pipecat's RTVI observer streams an OpenAI reply: one bot-llm-text per model token, the
        // possessive a token of its own and escaped as the server encodes JSON, and a bot-transcription at each
        // sentence end.
        private static readonly string[] PossessiveReplyTokens =
        {
            "The", " best", " part", " was", " the", " keeper", "\\u2019s", " lamp", ",", " lit", " every", " night",
            " by", " hand", ".", " Ryan", ",", " did", " you", " see", " it", "?"
        };

        private static readonly string PossessiveLineEnded = RoomEvent("conversation-line-ended", 2,
            "\"status\":\"completed\",\"text\":\"" + string.Concat(PossessiveReplyTokens) + "\"");

        // The line's start, then its reply through bot-turn-completed, without the tokens at lostTokens.
        private static string[] PossessiveReplyPackets(params int[] lostTokens)
        {
            var packets = new List<string>
                { RoomEvent("conversation-line-started", 1, "\"reason\":\"volunteered\""), BotLlmStarted };
            string sentence = string.Empty;
            for (int i = 0; i < PossessiveReplyTokens.Length; i++)
            {
                string token = PossessiveReplyTokens[i];
                if (!lostTokens.Contains(i))
                    packets.Add("{\"label\":\"rtvi-ai\",\"type\":\"bot-llm-text\",\"data\":{\"text\":\"" + token +
                                "\"}}");
                sentence += token;
                if (token != "." && token != "?") continue;

                packets.Add("{\"label\":\"rtvi-ai\",\"type\":\"bot-transcription\",\"data\":{\"text\":\"" + sentence +
                            "\"}}");
                sentence = string.Empty;
            }

            packets.AddRange(new[] { BotLlmStopped, BotStartedSpeaking, BotStoppedSpeaking, TurnCompletedWithoutId });
            return packets.ToArray();
        }

        private static string RoomEvent(string type, long seq, string fields) =>
            "{\"label\":\"rtvi-ai\",\"type\":\"" + type + "\",\"data\":{\"room_session_id\":\"room-1\",\"seq\":" +
            seq + ",\"generation\":1,\"line_id\":\"line-1\",\"membership_id\":\"" + LineMembership + "\"," + fields +
            "}}";

        // The group session reads the room events and hands the engine its lines.
        private static RoomTranscriptEngine CreateLineEngine(RtviTestContext context)
        {
            _ = new GroupConversationSession("room-1", new[] { new GroupMember(LineMembership, "char-1", null) },
                new RecordingGroupSender(), new RecordingGroupAudio(), context.EventHub);
            return new RoomTranscriptEngine(context.EventHub, resolveMembership: membershipId =>
                membershipId == LineMembership ? ("char-1", AgentParticipant) : default);
        }

        private static string CharacterText(RoomTranscriptEngine engine) =>
            engine.CurrentTimeline.ActiveTurns
                .Concat(engine.CurrentTimeline.CommittedTurns)
                .Single(turn => turn.Participant.Kind == TranscriptParticipantKind.Character)
                .DisplayText;

        // What the room's player session publishes for a typed line.
        private static void PublishTypedRow(RtviTestContext context, string text, string messageId,
            SpeakerInfo speakerInfo) =>
            context.EventHub.Publish(PlayerTranscriptReceived.CreateTypedText(
                "player-1", "Player", text, messageId, speakerInfo));
    }
}
