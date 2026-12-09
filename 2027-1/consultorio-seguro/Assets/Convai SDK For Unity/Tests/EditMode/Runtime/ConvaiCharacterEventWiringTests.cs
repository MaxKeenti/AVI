using System;
using System.Collections.Generic;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Models;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using ILogger = Convai.Domain.Logging.ILogger;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode
{
    /// <summary>
    ///     Tests for ConvaiCharacter event wiring and CharacterReady functionality.
    /// </summary>
    public class ConvaiCharacterEventWiringTests
    {
        private readonly List<GameObject> _createdObjects = new();
        private MockRoomAudioService _audioService;
        private MockRoomConnectionService _connectionService;
        private EventHub _eventHub;
        private MockAgentRegistry _agentRegistry;
        private TestLogger _logger;

        [SetUp]
        public void SetUp()
        {
            _eventHub = new EventHub(new ImmediateUnityScheduler());
            _connectionService = new MockRoomConnectionService();
            _audioService = new MockRoomAudioService();
            _agentRegistry = new MockAgentRegistry();
            _logger = new TestLogger();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _createdObjects)
                if (go != null)
                    Object.DestroyImmediate(go);
            _createdObjects.Clear();
            _eventHub = null;
        }

        private ConvaiCharacter CreateAndInjectCharacter(string characterId = "test-char-id",
            string characterName = "TestCharacter")
        {
            var go = new GameObject(characterName);
            _createdObjects.Add(go);

            var character = go.AddComponent<ConvaiCharacter>();
            character.Configure(characterId, characterName);
            character.InjectDependencies(new ConvaiCharacterDependencies(
                _eventHub,
                _connectionService,
                _audioService,
                _agentRegistry,
                _logger));

            return character;
        }

        [Test]
        public void MatchesCharacterIdentity_BeforeInjection_MatchesTheCharacterIdOnly()
        {
            var go = new GameObject("TestCharacter");
            _createdObjects.Add(go);
            var character = go.AddComponent<ConvaiCharacter>();
            character.Configure("test-char-id", "TestCharacter");

            Assert.IsTrue(character.MatchesCharacterIdentity("TEST-CHAR-ID"));
            Assert.IsFalse(character.MatchesCharacterIdentity("participant-123"));
            Assert.IsFalse(character.MatchesCharacterIdentity(string.Empty));
        }

        [Test]
        public void OnCharacterReady_IsRaisedWhenCharacterReadyEventPublished()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            bool eventRaised = false;
            character.OnCharacterReady += () => eventRaised = true;

            _eventHub.Publish(CharacterReady.Create("test-char-id", "participant-123"));

            Assert.IsTrue(eventRaised, "OnCharacterReady event should be raised");
            Assert.IsTrue(character.IsCharacterReady, "IsCharacterReady should be true after event");
        }

        [Test]
        public void OnCharacterReady_IsRaisedWhenParticipantBindingMatches()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            _agentRegistry.SetParticipantId("test-char-id", "participant-123");
            bool eventRaised = false;
            character.OnCharacterReady += () => eventRaised = true;

            _eventHub.Publish(CharacterReady.Create(string.Empty, "participant-123"));

            Assert.IsTrue(eventRaised, "OnCharacterReady should be raised when participant binding matches");
            Assert.IsTrue(character.IsCharacterReady, "IsCharacterReady should be true after participant-bound event");
        }

        [Test]
        public void OnCharacterReady_NotRaisedForDifferentCharacterId()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            bool eventRaised = false;
            character.OnCharacterReady += () => eventRaised = true;

            _eventHub.Publish(CharacterReady.Create("different-char-id", "participant-456"));

            Assert.IsFalse(eventRaised, "OnCharacterReady should not be raised for different character");
            Assert.IsFalse(character.IsCharacterReady, "IsCharacterReady should remain false");
        }

        [Test]
        public void IsCharacterReady_ResetOnDisconnect()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();

            _eventHub.Publish(CharacterReady.Create("test-char-id", "participant-123"));
            Assert.IsTrue(character.IsCharacterReady, "IsCharacterReady should be true after event");

            _connectionService.RaiseConnectionFailed();

            Assert.IsFalse(character.IsCharacterReady, "IsCharacterReady should be reset on disconnect");
        }

        [Test]
        public void OnTurnCompleted_IsRaisedWhenParticipantBindingMatches()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            _agentRegistry.SetParticipantId("test-char-id", "participant-123");
            bool eventRaised = false;
            character.OnTurnCompleted += _ => eventRaised = true;

            _eventHub.Publish(CharacterTurnCompleted.Create(string.Empty, "participant-123", false));

            Assert.IsTrue(eventRaised, "OnTurnCompleted should be raised when participant binding matches");
        }

        [Test]
        public void OnTurnCompleted_ReportsAbortedDeliveryAsCutShort()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            _agentRegistry.SetParticipantId("test-char-id", "participant-123");
            bool? cutShort = null;
            character.OnTurnCompleted += value => cutShort = value;

            _eventHub.Publish(CharacterTurnCompleted.Create(string.Empty, "participant-123", false,
                wasAborted: true, abortReason: "audio_delivery_failed"));

            Assert.AreEqual(true, cutShort);
        }

        [Test]
        public void OnSpeechStarted_IsRaisedWhenSpeechStateUsesParticipantBinding()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            _agentRegistry.SetParticipantId("test-char-id", "participant-123");
            bool speechStarted = false;
            character.OnSpeechStarted += () => speechStarted = true;

            _eventHub.Publish(CharacterSpeechStateChanged.StartedSpeaking("participant-123"));

            Assert.IsTrue(speechStarted, "OnSpeechStarted should be raised when speech state uses participant binding");
        }

        [Test]
        public void OnSpokenLine_IsRaisedOnceForEachSpokenLine()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            _agentRegistry.SetParticipantId("test-char-id", "participant-123");
            var lines = new List<string>();
            character.OnSpokenLine += lines.Add;

            _eventHub.Publish(CharacterSpokenLine.Create("participant-123", "Good evening.", 0));
            _eventHub.Publish(CharacterSpokenLine.Create("participant-123", "How can I help?", 1));

            Assert.That(lines, Is.EqualTo(new[] { "Good evening.", "How can I help?" }));
        }

        [Test]
        public void OnSpokenLine_IsNotRaisedForReplyTextThatIsNotASpokenLine()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            _agentRegistry.SetParticipantId("test-char-id", "participant-123");
            bool raised = false;
            character.OnSpokenLine += _ => raised = true;

            _eventHub.Publish(new CharacterTranscriptReceived(
                "test-char-id",
                "Test",
                "Good eve",
                TranscriptLifecycle.Streaming,
                participantId: "participant-123",
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview,
                isSpoken: false));
            _eventHub.Publish(new CharacterTranscriptReceived(
                "test-char-id",
                "Test",
                "Good evening.",
                TranscriptLifecycle.Stable,
                participantId: "participant-123",
                sourceKind: TranscriptSegmentSourceKind.BotOutput));

            Assert.That(raised, Is.False,
                "Streamed reply text runs ahead of the voice; the character raises only spoken lines.");
        }

        [Test]
        public void OnSpokenLine_MatchesTheCharacterIdWhenTheParticipantIsNotBound()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            bool raised = false;
            character.OnSpokenLine += _ => raised = true;

            _eventHub.Publish(CharacterSpokenLine.Create("unbound-participant", "Good evening.",
                characterId: "test-char-id"));

            Assert.That(raised, Is.True);
        }

        [Test]
        public void OnSpokenLine_NotRaisedForAnotherCharacter()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            _agentRegistry.SetParticipantId("test-char-id", "participant-123");
            bool raised = false;
            character.OnSpokenLine += _ => raised = true;

            _eventHub.Publish(CharacterSpokenLine.Create("other-participant", "Not mine.",
                characterId: "different-char-id"));

            Assert.That(raised, Is.False,
                "A room with two characters must not deliver one character's line to the other.");
        }
    }
}
