using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.Diagnostics;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Media;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    [TestFixture]
    public class ClientLatencyMetricsCollectorTests
    {
        private EventHub _eventHub;
        private TestLogger _logger;

        [SetUp]
        public void SetUp()
        {
            _eventHub = new EventHub(new ImmediateUnityScheduler());
            _logger = new TestLogger();
        }

        [Test]
        public void TurnSummary_DetectionRunningWithoutCandidates_ReportsZeroAndAecAtTurnEnd()
        {
            using ClientLatencyMetricsCollector collector = CreateCollector(() => true);

            PlayCharacterTurn(collector);

            Assert.That(Summaries, Is.EqualTo(new[]
            {
                "ClientBargeIn: candidates=0 aecWarm=True aecAtTurnEnd=True"
            }));
        }

        [Test]
        public void TurnSummary_DetectionNotRunning_OmitsClientBargeIn()
        {
            using ClientLatencyMetricsCollector collector = CreateCollector(() => null);

            PlayCharacterTurn(collector);

            Assert.That(Summaries, Is.Empty);
        }

        [Test]
        public void TurnSummary_WithCandidates_KeepsExistingFields()
        {
            using ClientLatencyMetricsCollector collector = CreateCollector(() => true);

            PlayCharacterTurn(collector,
                BargeInMarker.Create(BargeInMarkerStage.ClientSpeechCandidate, BargeInTrigger.ClientVoiceActivity,
                    aecActive: false),
                BargeInMarker.Create(BargeInMarkerStage.ClientSpeechConfirmed, BargeInTrigger.ClientVoiceActivity,
                    aecActive: false));

            Assert.That(Summaries, Has.Count.EqualTo(1));
            string summary = Summaries[0];
            StringAssert.StartsWith("ClientBargeIn: candidates=1 aecWarm=False aecAtTurnEnd=True ", summary);
            StringAssert.Contains("audioPlaying→firstCandidate=", summary);
            StringAssert.Contains("audioPlaying→firstConfirmed=", summary);
        }

        [Test]
        public void TurnSummary_PausesBetweenSentences_WriteOneSummaryWhenTheReplyEnds()
        {
            using ClientLatencyMetricsCollector collector = CreateCollector(() => null);
            _eventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking());

            _eventHub.Publish(CharacterSpeechStateChanged.Create("character", true));
            _eventHub.Publish(CharacterSpeechStateChanged.Create("character", false));
            _eventHub.Publish(CharacterSpeechStateChanged.Create("character", true));
            _eventHub.Publish(CharacterSpeechStateChanged.Create("character", false));
            Assert.That(Summaries, Is.Empty, "a pause between sentences is not the end of the reply");

            _eventHub.Publish(CharacterTurnCompleted.Create("character", "participant-1", false));

            StringAssert.Contains("stop→ttsStarted=", Summaries.Single());
        }

        [Test]
        public void TurnSummary_TimesThePlayersFinalTranscriptFromTheServersFinalTranscription()
        {
            using ClientLatencyMetricsCollector collector = CreateCollector(() => null);
            _eventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking());
            _eventHub.Publish(FinalUserTranscriptionReceived.Create("hello", SpeakerInfo.Empty));

            PlayCharacterTurn(collector);

            StringAssert.Contains("stop→finalTranscript=", Summaries.Single());
        }

        [Test]
        public void TurnSummary_IsWrittenForTheCharacterWhoseReplyEnded()
        {
            using ClientLatencyMetricsCollector collector = CreateCollector(() => null);
            _eventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking());
            _eventHub.Publish(CharacterSpeechStateChanged.Create("character-a", true));

            _eventHub.Publish(CharacterTurnCompleted.Create("character-b", "participant-b", false));
            Assert.That(Summaries, Is.Empty, "character B gave no reply to measure");

            _eventHub.Publish(CharacterTurnCompleted.Create("character-a", "participant-a", false));
            StringAssert.Contains("stop→ttsStarted=", Summaries.Single());
        }

        [Test]
        public void TurnSummary_InterruptedReply_LeavesThePlayersStopForTheAnswer()
        {
            using ClientLatencyMetricsCollector collector = CreateCollector(() => null);
            _eventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking());
            _eventHub.Publish(CharacterSpeechStateChanged.Create("character", true));
            _eventHub.Publish(CharacterTurnCompleted.Create("character", "participant-1", true));
            Assert.That(Summaries, Is.Empty);

            _eventHub.Publish(CharacterSpeechStateChanged.Create("character", true));
            _eventHub.Publish(CharacterTurnCompleted.Create("character", "participant-1", false));

            StringAssert.Contains("stop→ttsStarted=", Summaries.Single());
        }

        [Test]
        public void TurnSummary_InARosterRoom_MeasuresTheTargetsReplyNotAnEarlierReplyOfAnotherCharacter()
        {
            var collector = new ClientLatencyMetricsCollector(_eventHub, () => true, logger: _logger,
                answersPlayer: characterId => characterId == "character-a");
            collector.Bind();
            using (collector)
            {
                _eventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking());
                _eventHub.Publish(CharacterSpeechStateChanged.Create("character-b", true));
                _eventHub.Publish(CharacterTurnCompleted.Create("character-b", "participant-b", false));
                Assert.That(Summaries, Is.Empty, "another character's reply does not answer the player");

                _eventHub.Publish(CharacterSpeechStateChanged.Create("character-a", true));
                _eventHub.Publish(CharacterTurnCompleted.Create("character-a", "participant-a", false));
            }

            StringAssert.Contains("stop→ttsStarted=", Summaries.Single());
        }

        [Test]
        public void TurnSummary_InAGroupConversation_MeasuresTheFirstCharacterHeardAfterThePlayer()
        {
            // The target is character-a, but in a group conversation the server picked character-b to answer.
            var collector = new ClientLatencyMetricsCollector(_eventHub, () => true, logger: _logger,
                answersPlayer: characterId => characterId == "character-a", groupConversationActive: () => true);
            collector.Bind();
            using (collector)
            {
                _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("character-a"));
                _eventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking());
                _eventHub.Publish(CharacterSpeechStateChanged.Create("character-b", true));
                _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("character-b"));
                _eventHub.Publish(CharacterTurnCompleted.Create("character-a", "participant-a", false));
                Assert.That(Summaries, Is.Empty, "character-a was already heard before the player stopped");

                _eventHub.Publish(CharacterTurnCompleted.Create("character-b", "participant-b", false));
                Assert.That(Summaries, Has.Count.EqualTo(1));
                StringAssert.Contains("stop→audioPlaying=", Summaries[0]);

                _eventHub.Publish(CharacterSpeechStateChanged.Create("character-a", true));
                _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("character-a"));
                _eventHub.Publish(CharacterTurnCompleted.Create("character-a", "participant-a", false));
            }

            Assert.That(Summaries, Has.Count.EqualTo(1), "the next line is a handoff, not an answer");
        }

        [Test]
        public void TurnSummary_InAGroupConversation_ACutShortAnswerLeavesTheStopForTheNextCharacterHeard()
        {
            var collector = new ClientLatencyMetricsCollector(_eventHub, () => true, logger: _logger,
                groupConversationActive: () => true);
            collector.Bind();
            using (collector)
            {
                _eventHub.Publish(PlayerSpeakingStateChanged.StoppedSpeaking());
                _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("character-a"));
                _eventHub.Publish(CharacterTurnCompleted.Create("character-a", "participant-a", true));
                Assert.That(Summaries, Is.Empty, "the player did not hear the whole answer");

                _eventHub.Publish(CharacterSpeechStateChanged.Create("character-b", true));
                _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("character-b"));
                _eventHub.Publish(CharacterTurnCompleted.Create("character-b", "participant-b", false));
            }

            Assert.That(Summaries, Has.Count.EqualTo(1));
            StringAssert.Contains("stop→ttsStarted=", Summaries[0]);
            StringAssert.Contains("stop→audioPlaying=", Summaries[0]);
        }

        [Test]
        public void TurnSummary_IsLoggedOnce()
        {
            var sink = new TestLogSink();
            ConvaiLogger.RegisterSink(sink);
            try
            {
                Assume.That(ConvaiLogger.Instance.IsEnabled(LogLevel.Info, LogCategory.Transport) &&
                            ConvaiLogger.Instance.IsEnabled(LogLevel.Info, LogCategory.SDK), "Info logging is filtered in this project");
                var collector = new ClientLatencyMetricsCollector(
                    _eventHub, () => true, ConvaiLogger.Instance, () => true);
                collector.Bind();
                using (collector) PlayCharacterTurn(collector);

                Assert.That(sink.Entries.Count(entry => entry.Message.Contains("[ClientLatency]")), Is.EqualTo(1));
            }
            finally
            {
                ConvaiLogger.UnregisterSink(sink);
            }
        }

        [Test]
        public void BargeInMarkers_ReportEchoCancellationOnlyForOnDeviceDetection()
        {
            using ClientLatencyMetricsCollector collector = CreateCollector(() => null);

            collector.RecordBargeInMarker(BargeInMarker.Create(BargeInMarkerStage.ServerSpeechStarted,
                BargeInTrigger.ServerVoiceActivity));
            collector.RecordBargeInMarker(BargeInMarker.Create(BargeInMarkerStage.ClientSpeechCandidate,
                BargeInTrigger.ClientVoiceActivity, aecActive: true));

            Assert.That(BargeInMarkers[0], Does.Not.Contain("aec="));
            Assert.That(BargeInMarkers[1], Does.Contain("aec=True"));
        }

        private ClientLatencyMetricsCollector CreateCollector(Func<bool?> clientBargeInAecActive)
        {
            var collector = new ClientLatencyMetricsCollector(
                _eventHub, () => true, logger: _logger, clientBargeInAecActive: clientBargeInAecActive);
            collector.Bind();
            return collector;
        }

        private void PlayCharacterTurn(ClientLatencyMetricsCollector collector, params BargeInMarker[] markers)
        {
            _eventHub.Publish(CharacterSpeechStateChanged.Create("character", true));
            _eventHub.Publish(CharacterAudioPlaybackStateChanged.Started("character"));
            foreach (BargeInMarker marker in markers)
                collector.RecordBargeInMarker(marker);
            _eventHub.Publish(CharacterSpeechStateChanged.Create("character", false));
            _eventHub.Publish(CharacterTurnCompleted.Create("character", "participant-1", false));
        }

        private List<string> Summaries => MessagesWithPrefix("[ClientLatency] ");

        private List<string> BargeInMarkers => MessagesWithPrefix("[ClientBargeIn] ");

        private List<string> MessagesWithPrefix(string prefix) => _logger.Entries
            .Where(entry => entry.Message.StartsWith(prefix, StringComparison.Ordinal))
            .Select(entry => entry.Message.Substring(prefix.Length))
            .ToList();
    }
}
