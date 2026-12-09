using System.Collections.Generic;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Embodiment.Semantics;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     In a single-character room the character's audio track arrives 0.3–4.6 s before the service's
    ///     bot-ready, so the track alone must not announce the character.
    /// </summary>
    public class RoomCharacterLifecycleCoordinatorTests
    {
        private readonly List<string> _scheduled = new();
        private readonly List<CharacterReady> _published = new();
        private SessionState _state;
        private double _now;
        private MockAgentRegistry _registry;
        private RoomCharacterLifecycleCoordinator _coordinator;

        [SetUp]
        public void SetUp()
        {
            _state = SessionState.Connecting;
            _now = 0d;
            _scheduled.Clear();
            _published.Clear();
            _registry = new MockAgentRegistry();
            _registry.RegisterCharacter(new TestCharacterAgent("char-a"));
            _coordinator = new RoomCharacterLifecycleCoordinator(
                () => _state,
                () => _registry.Characters,
                () => _registry,
                () => null,
                state => _state = state,
                () => _now,
                _scheduled.Add,
                _published.Add);
        }

        [Test]
        public void BotReady_Repeated_IsAnnouncedOnce()
        {
            var connection = new object();
            CharacterReady ready = CharacterReady.Create("char-a", "participant-1");

            _coordinator.HandleReadySignal(new CharacterReadySignalled(ready, "bot-ready", connection));
            _coordinator.HandleReadySignal(new CharacterReadySignalled(ready, "bot-ready", connection));

            Assert.That(_published.Count, Is.EqualTo(1));
        }

        [Test]
        public void BotReady_AfterRecoveredReady_IsNotAnnouncedAgain()
        {
            var connection = new object();
            CharacterReady ready = CharacterReady.Create("char-a", "participant-1");

            Assert.That(_coordinator.TryAnnounce(ready, connection), Is.True);
            _coordinator.HandleReadySignal(new CharacterReadySignalled(ready, "bot-ready", connection));

            Assert.That(_published.Count, Is.EqualTo(1));
        }

        [Test]
        public void CharacterStatus_ReadyAgainAfterWithdrawn_IsAnnouncedAgain()
        {
            var connection = new object();
            CharacterReady ready = CharacterReady.Create("char-a", "participant-1", "membership-1", "session-1",
                "character:membership-1");

            _coordinator.HandleReadySignal(new CharacterReadySignalled(ready, "character-status", connection));
            _coordinator.HandleReadySignal(new CharacterReadySignalled(ready, "character-status", connection));
            _coordinator.HandleReadyWithdrawn(new CharacterReadyWithdrawn("membership-1", connection));
            _coordinator.HandleReadySignal(new CharacterReadySignalled(ready, "character-status", connection));

            Assert.That(_published.Count, Is.EqualTo(2));
        }

        [Test]
        public void BotReady_OnANewConnection_IsAnnouncedAgain()
        {
            CharacterReady ready = CharacterReady.Create("char-a", "participant-1");

            _coordinator.HandleReadySignal(new CharacterReadySignalled(ready, "bot-ready", new object()));
            _coordinator.HandleReadySignal(new CharacterReadySignalled(ready, "bot-ready", new object()));

            Assert.That(_published.Count, Is.EqualTo(2));
        }

        [Test]
        public void SingleCharacter_AudioTrack_ArmsGraceInsteadOfAnnouncing()
        {
            CharacterReady? ready = _coordinator.TryRecoverCharacterReadyFromAudioTrack("char-a", "participant-1");

            Assert.That(ready, Is.Null);
            Assert.That(_scheduled, Is.EqualTo(new[] { "char-a" }));
            Assert.That(_state, Is.EqualTo(SessionState.Connecting));
        }

        [Test]
        public void SingleCharacter_GraceElapsedWithoutBotReady_RecoversOnce()
        {
            _coordinator.TryRecoverCharacterReadyFromAudioTrack("char-a", "participant-1");
            _now = CharacterReadyRecoveryPolicy.DefaultGraceSeconds;

            CharacterReady? ready = _coordinator.TryCompleteArmedRecovery("char-a");

            Assert.That(ready.HasValue, Is.True);
            Assert.That(ready.Value.CharacterId, Is.EqualTo("char-a"));
            Assert.That(ready.Value.ParticipantId, Is.EqualTo("participant-1"));
            Assert.That(_coordinator.TryCompleteArmedRecovery("char-a"), Is.Null);
        }

        [Test]
        public void SingleCharacter_BotReadyInsideGrace_CancelsRecovery()
        {
            _coordinator.TryRecoverCharacterReadyFromAudioTrack("char-a", "participant-1");
            _coordinator.HandleCharacterReady(CharacterReady.Create("char-a", "participant-1"));
            _now = CharacterReadyRecoveryPolicy.DefaultGraceSeconds;

            Assert.That(_state, Is.EqualTo(SessionState.Connected));
            Assert.That(_coordinator.TryCompleteArmedRecovery("char-a"), Is.Null);
        }

        [Test]
        public void SingleCharacter_Speech_StillRecoversImmediately()
        {
            CharacterReady? ready = _coordinator.TryRecoverCharacterReadyFromSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("char-a", "response-1"));

            Assert.That(ready.HasValue, Is.True);
            Assert.That(_scheduled, Is.Empty);
        }

        [Test]
        public void SingleCharacter_FreshSpawn_WaitsForBotReady()
        {
            _coordinator.JoinsRunningAgent = false;

            Assert.That(_coordinator.TryRecoverCharacterReadyFromAudioTrack("char-a", "participant-1"), Is.Null);
            _coordinator.HandleCharacterReady(CharacterReady.Create("char-a", "participant-1"));

            Assert.That(_state, Is.EqualTo(SessionState.Connected));
        }

        [Test]
        public void SingleCharacter_JoinToRunningAgent_IsReadyOnItsAudioTrack()
        {
            _coordinator.JoinsRunningAgent = true;

            CharacterReady? ready = _coordinator.TryRecoverCharacterReadyFromAudioTrack("char-a", "participant-1");

            Assert.That(ready.HasValue, Is.True);
            Assert.That(ready.Value.CharacterId, Is.EqualTo("char-a"));
            Assert.That(ready.Value.ParticipantId, Is.EqualTo("participant-1"));
            // Nothing is armed, so no grace expires and the missing-readiness Warning cannot fire.
            Assert.That(_scheduled, Is.Empty);
            Assert.That(_coordinator.TryCompleteArmedRecovery("char-a"), Is.Null);
        }

        [Test]
        public void SingleCharacter_EarlyRecheck_KeepsTheArming()
        {
            _coordinator.TryRecoverCharacterReadyFromAudioTrack("char-a", "participant-1");
            _now = 1d;

            Assert.That(_coordinator.TryCompleteArmedRecovery("char-a"), Is.Null);

            _now = CharacterReadyRecoveryPolicy.DefaultGraceSeconds;
            CharacterReady? ready = _coordinator.TryCompleteArmedRecovery("char-a");
            Assert.That(ready.HasValue, Is.True);
            Assert.That(ready.Value.CharacterId, Is.EqualTo("char-a"));
        }

        [Test]
        public void SingleCharacter_BotReadyBeforeAudioTrack_ArmsNothing()
        {
            _coordinator.HandleCharacterReady(CharacterReady.Create("char-a", "participant-1"));

            CharacterReady? ready = _coordinator.TryRecoverCharacterReadyFromAudioTrack("char-a", "participant-1");

            Assert.That(ready, Is.Null);
            Assert.That(_scheduled, Is.Empty);
            Assert.That(_state, Is.EqualTo(SessionState.Connected));
        }

        [TestCase(null, true, null, false, TestName = "Create_SpawnsAnAgent")]
        [TestCase("room-a", true, null, false, TestName = "RejoinWithSpawn_SpawnsAnAgent")]
        [TestCase("room-a", false, null, true, TestName = "RejoinWithoutSpawn_JoinsTheRunningAgent")]
        [TestCase(null, true, "shared-key", true, TestName = "SharedSession_MayJoinARunningAgent")]
        public void JoinOptions_MayJoinRunningAgent(
            string roomName, bool spawnAgent, string sharedSessionKey, bool expected)
        {
            var options = new RoomConnectRequest("audio", null, null,
                joinOptions: new RoomJoinOptions(roomName, spawnAgent: spawnAgent), sharedSessionKey: sharedSessionKey);

            Assert.That(options.MayJoinRunningAgent, Is.EqualTo(expected));
        }
    }
}
