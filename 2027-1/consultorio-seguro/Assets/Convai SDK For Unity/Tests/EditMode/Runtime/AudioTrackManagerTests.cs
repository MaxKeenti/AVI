using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Behaviors;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Networking.Audio;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using ILogger = Convai.Domain.Logging.ILogger;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Unit tests for AudioTrackManager covering publishing, subscription,
    ///     mute functionality, character audio routing, and cleanup scenarios.
    /// </summary>
    [TestFixture]
    public partial class AudioTrackManagerTests
    {
        [SetUp]
        public void SetUp()
        {
            _logger = new TestLogger();
            _agentRegistry = new MockAgentRegistry();
            _audioStreamFactory = new TestAudioStreamFactory();
            _audioSources = new Dictionary<string, AudioSource>();
            _createdObjects = new List<GameObject>();
            _nullRoom = null;
            // Stands in for ConvaiAudioOutput: a character registers with the source made for its id.
            _agentRegistry.CharacterRegistered += character =>
            {
                if (_audioSources.TryGetValue(character.CharacterId ?? string.Empty, out AudioSource source))
                    _agentRegistry.SetAudioSource(character, source);
            };
        }

        [TearDown]
        public void TearDown()
        {
            _pttRooms.Clear();
            foreach (GameObject go in _createdObjects)
                if (go != null)
                    Object.DestroyImmediate(go);
            _createdObjects.Clear();
            _audioSources.Clear();
            _audioStreamFactory.Dispose();
        }

        private sealed class TestAudioStreamFactory : IAudioStreamFactory, IDisposable
        {
            public int CreateCallCount { get; private set; }
            public int DisposeCallCount { get; private set; }
            public AudioSource LastSource { get; private set; }
            public bool ReturnNull { get; set; }
            public Func<IDisposable> StreamFactoryOverride { get; set; }

            public IDisposable Create(IRemoteAudioTrack track, AudioSource source)
            {
                CreateCallCount++;
                LastSource = source;
                if (ReturnNull) return null;
                if (StreamFactoryOverride != null) return StreamFactoryOverride();
                return new TestAudioStream(() => DisposeCallCount++);
            }

            public void Dispose() { }
        }

        private sealed class TestAudioStream : IDisposable
        {
            private readonly Action _onDispose;

            public TestAudioStream(Action onDispose)
            {
                _onDispose = onDispose;
            }

            public void Dispose() => _onDispose?.Invoke();
        }

        private sealed class TestPlaybackAudioStream : IDisposable, IAudioPlaybackStateSource,
            IAudioMediaTimelineSnapshotSource, IBargeInPlaybackControl, IPlaybackMuteControl,
            IAudibleSignalPlaybackSource
        {
            public List<bool> MuteCommands { get; } = new();

            public void SetPlaybackMuted(bool muted) => MuteCommands.Add(muted);

            private readonly Action _onDispose;
            private Action _playbackStarted;

            public TestPlaybackAudioStream(Action onDispose)
            {
                _onDispose = onDispose;
            }

            public event Action PlaybackStarted
            {
                add
                {
                    _playbackStarted += value;
                    if (StartImmediatelyOnSubscribe)
                        value?.Invoke();
                }
                remove => _playbackStarted -= value;
            }

            public event Action PlaybackStopped;
            public int DuckCount { get; private set; }
            public int CommitCount { get; private set; }
            public int RestoreCount { get; private set; }
            public float LastTargetGain { get; private set; }
            public float LastDurationSeconds { get; private set; }
            public bool PlaybackAlreadyActiveAfterRestore { get; set; }
            public bool StartImmediatelyOnSubscribe { get; set; }
            public bool IsDisposed { get; private set; }
            public AudioMediaTimelineSnapshot MediaTimeline { get; set; } =
                new(
                    1d,
                    AudioTimelinePlaybackState.Playing,
                    signalStartPositionSeconds: 1d,
                    signalGeneration: 1,
                    analyserAvailable: true);

            public void RaisePlaybackStarted() => _playbackStarted?.Invoke();
            public void RaisePlaybackStopped() => PlaybackStopped?.Invoke();

            public bool TryGetAudioMediaTimelineSnapshot(out AudioMediaTimelineSnapshot snapshot)
            {
                snapshot = MediaTimeline;
                return snapshot.IsValid;
            }

            public void Duck(float targetGain, float durationSeconds)
            {
                DuckCount++;
                LastTargetGain = targetGain;
                LastDurationSeconds = durationSeconds;
            }

            public void CommitInterruption(float durationSeconds)
            {
                CommitCount++;
                LastDurationSeconds = durationSeconds;
            }

            public bool Restore(float durationSeconds)
            {
                RestoreCount++;
                LastDurationSeconds = durationSeconds;
                return PlaybackAlreadyActiveAfterRestore;
            }

            public void Dispose()
            {
                IsDisposed = true;
                _onDispose?.Invoke();
            }
        }

        /// <summary>
        ///     Minimal mock implementation of IConvaiCharacterAgent for testing.
        /// </summary>

        private TestLogger _logger;
        private MockAgentRegistry _agentRegistry;
        private TestAudioStreamFactory _audioStreamFactory;
        private Dictionary<string, AudioSource> _audioSources;
        private List<GameObject> _createdObjects;
        private IRoomFacade _nullRoom;

        private AudioSource CreateAudioSource(string characterId)
        {
            var go = new GameObject($"AudioSource_{characterId}");
            _createdObjects.Add(go);
            var source = go.AddComponent<AudioSource>();
            _audioSources[characterId] = source;
            foreach (IConvaiCharacterAgent character in _agentRegistry.Characters)
                if (character.CharacterId == characterId)
                    _agentRegistry.SetAudioSource(character, source);
            return source;
        }

        private AudioTrackManager CreateManager(Func<IRoomFacade> roomFacadeProvider = null)
        {
            return new AudioTrackManager(
                roomFacadeProvider ?? (() => _nullRoom),
                _agentRegistry,
                _logger,
                _audioStreamFactory
            );
        }

        private AudioTrackManager CreateManager(IEventHub eventHub, Func<IRoomFacade> roomFacadeProvider = null)
        {
            return new AudioTrackManager(
                roomFacadeProvider ?? (() => _nullRoom),
                _agentRegistry,
                _logger,
                _audioStreamFactory,
                eventHub
            );
        }

        private AudioTrackManager CreateManagerWithContinuouslyPlayingStream(
            out TestPlaybackAudioStream playbackStream)
        {
            AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStreams(
                new[] { "test-char-1" },
                out Dictionary<string, TestPlaybackAudioStream> playbackStreams);
            playbackStream = playbackStreams["test-char-1"];
            return manager;
        }

        private AudioTrackManager CreateManagerWithContinuouslyPlayingStreams(
            IReadOnlyList<string> characterIds,
            out Dictionary<string, TestPlaybackAudioStream> playbackStreams)
        {
            var createdStreams = new Dictionary<string, TestPlaybackAudioStream>(StringComparer.Ordinal);
            int nextStreamIndex = 0;
            _audioStreamFactory.StreamFactoryOverride = () =>
            {
                string characterId = characterIds[nextStreamIndex++];
                var stream = new TestPlaybackAudioStream(() => { })
                {
                    PlaybackAlreadyActiveAfterRestore = true
                };
                createdStreams.Add(characterId, stream);
                return stream;
            };

            AudioTrackManager manager = CreateManager();
            for (int i = 0; i < characterIds.Count; i++)
            {
                string characterId = characterIds[i];
                CreateAudioSource(characterId);
                _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId, $"Test {i + 1}"));
                manager.HandleRemoteAudioTrackSubscribed(
                    null,
                    $"participant-{i + 1}",
                    characterId);
                createdStreams[characterId].RaisePlaybackStarted();
            }

            playbackStreams = createdStreams;
            return manager;
        }

        [Test]
        public void SetMicMuted_RaisesEventOnChange()
        {
            using AudioTrackManager manager = CreateManager();
            bool? eventValue = null;
            manager.OnMicMuteChanged += muted => eventValue = muted;

            manager.SetMicMuted(true);
            Assert.AreEqual(true, eventValue);
            Assert.IsTrue(manager.IsMicMuted);

            manager.SetMicMuted(false);
            Assert.AreEqual(false, eventValue);
            Assert.IsFalse(manager.IsMicMuted);
        }

        [Test]
        public void SetMicMuted_DoesNotRaiseEventWhenUnchanged()
        {
            using AudioTrackManager manager = CreateManager();
            int eventCount = 0;
            manager.OnMicMuteChanged += _ => eventCount++;

            manager.SetMicMuted(false);
            Assert.AreEqual(0, eventCount, "Should not raise event when state unchanged");
        }

        [Test]
        public void SetCharacterAudioMuted_ReturnsFalseForNullCharacterId()
        {
            using AudioTrackManager manager = CreateManager();
            Assert.IsFalse(manager.SetCharacterAudioMuted(null, true));
            Assert.IsFalse(manager.SetCharacterAudioMuted("", true));
        }

        [Test]
        public void SetCharacterAudioMuted_ReturnsFalseForUnregisteredCharacter()
        {
            using AudioTrackManager manager = CreateManager();
            Assert.IsFalse(manager.SetCharacterAudioMuted("unknown-character", true));
        }

        [Test]
        public void SetCharacterAudioMuted_ReachesAStreamThatPlaysOutsideTheAudioSource()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStream(
                out TestPlaybackAudioStream stream);
            Assert.That(stream.MuteCommands, Is.EqualTo(new[] { false }),
                "A new stream starts with the character's current mute state.");

            Assert.IsTrue(manager.SetCharacterAudioMuted("test-char-1", true));
            Assert.That(stream.MuteCommands, Is.EqualTo(new[] { false, true }));

            Assert.IsTrue(manager.SetCharacterAudioMuted("test-char-1", false));
            Assert.That(stream.MuteCommands, Is.EqualTo(new[] { false, true, false }));
        }

        [Test]
        public void SetCharacterAudioMuted_BeforeTheCharactersAudioArrives_StartsItsStreamMuted()
        {
            TestPlaybackAudioStream stream = null;
            _audioStreamFactory.StreamFactoryOverride = () => stream = new TestPlaybackAudioStream(() => { });
            using AudioTrackManager manager = CreateManager();
            string characterId = "test-char-1";
            CreateAudioSource(characterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId, "Test"));

            Assert.IsTrue(manager.SetCharacterAudioMuted(characterId, true));
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);

            Assert.That(stream, Is.Not.Null);
            Assert.That(stream.MuteCommands, Is.EqualTo(new[] { true }));
        }

        [Test]
        public void RoomAudioSetCharacterMuted_ReportsWhetherTheCharacterWasMuted()
        {
            using AudioTrackManager manager = CreateManager();
            var adapter = new RoomAudioRuntimeAdapter(() => manager, () => null, () => null, _ => { },
                () => null, () => ResolvedTurnTakingOptions.DefaultHandsFree, () => null, () => null,
                () => null, () => null, () => false);

            Assert.IsFalse(adapter.SetCharacterMuted("unknown-character", true),
                "A character the room does not know was not muted, so the call must not report success.");

            string characterId = "test-char-1";
            AudioSource audioSource = CreateAudioSource(characterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId, "Test"));

            Assert.IsTrue(adapter.SetCharacterMuted(characterId, true));
            Assert.IsTrue(audioSource.mute);
        }

        [Test]
        public void RoomAudioSetCharacterMuted_BeforeTheRoomExists_IsAppliedWhenTheCharactersAudioArrives()
        {
            AudioTrackManager manager = null;
            var adapter = new RoomAudioRuntimeAdapter(() => manager, () => null, () => null, _ => { },
                () => null, () => ResolvedTurnTakingOptions.DefaultHandsFree, () => null, () => null,
                () => null, () => null, () => false, agentRegistry: _agentRegistry);
            string characterId = "test-char-1";
            CreateAudioSource(characterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId, "Test"));

            Assert.IsTrue(adapter.SetCharacterMuted(characterId, true));
            Assert.IsTrue(adapter.IsCharacterMuted(characterId));

            TestPlaybackAudioStream stream = null;
            _audioStreamFactory.StreamFactoryOverride = () => stream = new TestPlaybackAudioStream(() => { });
            using (manager = CreateManager())
            {
                manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);

                Assert.That(stream, Is.Not.Null);
                Assert.That(stream.MuteCommands, Is.EqualTo(new[] { true }));
            }
        }

        [Test]
        public void IsCharacterAudioMuted_ReturnsFalseForNullCharacterId()
        {
            using AudioTrackManager manager = CreateManager();
            Assert.IsFalse(manager.IsCharacterAudioMuted(null));
            Assert.IsFalse(manager.IsCharacterAudioMuted(""));
        }

        [Test]
        public void IsCharacterAudioMuted_ReturnsCorrectState()
        {
            using AudioTrackManager manager = CreateManager();
            string characterId = "test-char-1";
            CreateAudioSource(characterId);
            var agent = new TestCharacterAgent(characterId, "Test");
            _agentRegistry.RegisterCharacter(agent);
            _agentRegistry.SetCharacterMuted(characterId, true);

            Assert.IsTrue(manager.IsCharacterAudioMuted(characterId));
        }

        [Test]
        public void ClearState_ClearsRemoteAudio()
        {
            using AudioTrackManager manager = CreateManager();
            string characterId = "test-char-1";
            AudioSource audioSource = CreateAudioSource(characterId);
            var agent = new TestCharacterAgent(characterId, "Test");
            _agentRegistry.RegisterCharacter(agent);

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);

            Assert.AreEqual(1, _audioStreamFactory.CreateCallCount, "Stream should be created");

            manager.ClearState();

            Assert.AreEqual(1, _audioStreamFactory.DisposeCallCount, "ClearState should dispose audio streams");
        }

        [Test]
        public void ClearRemoteAudio_DisposesAllStreams()
        {
            using AudioTrackManager manager = CreateManager();

            for (int i = 1; i <= 3; i++)
            {
                string characterId = $"test-char-{i}";
                CreateAudioSource(characterId);
                var agent = new TestCharacterAgent(characterId, $"Test{i}");
                _agentRegistry.RegisterCharacter(agent);
                manager.HandleRemoteAudioTrackSubscribed(null, $"participant-{i}", characterId);
            }

            Assert.AreEqual(3, _audioStreamFactory.CreateCallCount);

            manager.ClearRemoteAudio();

            Assert.AreEqual(3, _audioStreamFactory.DisposeCallCount, "All streams should be disposed");
        }

        [Test]
        public void Dispose_ClearsAllResources()
        {
            AudioTrackManager manager = CreateManager();
            string characterId = "test-char-1";
            CreateAudioSource(characterId);
            var agent = new TestCharacterAgent(characterId, "Test");
            _agentRegistry.RegisterCharacter(agent);
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);

            manager.Dispose();

            Assert.AreEqual(1, _audioStreamFactory.DisposeCallCount);

            Assert.Throws<ObjectDisposedException>(() => manager.SetMicMuted(true));
        }

        [Test]
        public void Dispose_IsIdempotent()
        {
            AudioTrackManager manager = CreateManager();
            manager.Dispose();
            manager.Dispose();
        }

        [Test]
        public void BindParticipantAudioOutput_RoutesTrackSubscribedBeforeBinding()
        {
            using AudioTrackManager manager = CreateManager();
            AudioSource source = CreateAudioSource("human-participant");

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", "human-1");
            Assert.AreEqual(0, _audioStreamFactory.CreateCallCount);

            Assert.IsTrue(manager.BindParticipantAudioOutput("human-1", source));

            Assert.AreEqual(1, _audioStreamFactory.CreateCallCount);
            Assert.AreSame(source, _audioStreamFactory.LastSource);
        }

        [Test]
        public void BindParticipantAudioOutput_RebindsSubscribedTrackToNewSource()
        {
            using AudioTrackManager manager = CreateManager();
            AudioSource firstSource = CreateAudioSource("human-participant-first");
            AudioSource secondSource = CreateAudioSource("human-participant-second");
            manager.BindParticipantAudioOutput("human-1", firstSource);
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", "human-1");

            Assert.IsTrue(manager.BindParticipantAudioOutput("human-1", secondSource));

            Assert.AreEqual(2, _audioStreamFactory.CreateCallCount);
            Assert.AreEqual(1, _audioStreamFactory.DisposeCallCount);
            Assert.AreSame(secondSource, _audioStreamFactory.LastSource);
        }

        [Test]
        public void BindParticipantAudioOutput_CharacterPlayback_PublishesPlaybackState()
        {
            EventHub eventHub = new(new ImmediateUnityScheduler());
            TestPlaybackAudioStream playbackStream = null;
            _audioStreamFactory.StreamFactoryOverride = () =>
            {
                playbackStream = new TestPlaybackAudioStream(() => { });
                return playbackStream;
            };
            using AudioTrackManager manager = CreateManager(eventHub);
            const string characterId = "test-char-1";
            AudioSource source = CreateAudioSource(characterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId, "Test"));
            _agentRegistry.SetParticipantId(characterId, "participant-1");
            var playbackStates = new List<bool>();
            eventHub.Subscribe<CharacterAudioPlaybackStateChanged>(evt =>
            {
                if (evt.CharacterId == characterId) playbackStates.Add(evt.IsPlaying);
            });

            Assert.IsTrue(manager.BindParticipantAudioOutput(characterId, source));
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);
            playbackStream.RaisePlaybackStarted();
            playbackStream.RaisePlaybackStopped();

            CollectionAssert.AreEqual(new[] { true, false }, playbackStates);
        }

        [Test]
        public void HandleRemoteAudioTrackSubscribed_PreservesAudioSourcePlaybackSettings()
        {
            using AudioTrackManager manager = CreateManager();
            string characterId = "test-char-1";
            AudioSource audioSource = CreateAudioSource(characterId);
            audioSource.playOnAwake = true;
            audioSource.loop = true;
            audioSource.volume = 0.5f;
            audioSource.priority = 42;
            audioSource.spatialBlend = 1f;
            audioSource.minDistance = 2f;
            audioSource.maxDistance = 20f;
            audioSource.rolloffMode = AudioRolloffMode.Linear;
            var agent = new TestCharacterAgent(characterId, "Test");
            _agentRegistry.RegisterCharacter(agent);

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);

            Assert.IsTrue(audioSource.playOnAwake);
            Assert.IsTrue(audioSource.loop);
            Assert.AreEqual(0.5f, audioSource.volume);
            Assert.AreEqual(42, audioSource.priority);
            Assert.AreEqual(1f, audioSource.spatialBlend);
            Assert.AreEqual(2f, audioSource.minDistance);
            Assert.AreEqual(20f, audioSource.maxDistance);
            Assert.AreEqual(AudioRolloffMode.Linear, audioSource.rolloffMode);
        }

        [Test]
        public void HandleRemoteAudioTrackSubscribed_AppliesRegistryMuteWithoutResettingVolume()
        {
            using AudioTrackManager manager = CreateManager();
            string characterId = "test-char-1";
            AudioSource audioSource = CreateAudioSource(characterId);
            audioSource.volume = 0.35f;
            audioSource.spatialBlend = 1f;
            var agent = new TestCharacterAgent(characterId, "Test");
            _agentRegistry.RegisterCharacter(agent);
            _agentRegistry.SetCharacterMuted(characterId, true);

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);

            Assert.IsTrue(audioSource.mute);
            Assert.AreEqual(0.35f, audioSource.volume);
            Assert.AreEqual(1f, audioSource.spatialBlend);
        }

        [Test]
        public void HandleRemoteAudioTrackSubscribed_LogsErrorWhenCharacterNotFound()
        {
            using AudioTrackManager manager = CreateManager();

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", "unknown-character");

            Assert.IsTrue(_logger.ErrorMessages.Count > 0);
            Assert.IsTrue(_logger.ErrorMessages[0].Contains("FAILED to resolve Character"));
        }

        [Test]
        public void HandleRemoteAudioTrackSubscribed_LogsErrorWhenNoAudioSource()
        {
            using AudioTrackManager manager = CreateManager();
            string characterId = "test-char-1";
            var agent = new TestCharacterAgent(characterId, "Test");
            _agentRegistry.RegisterCharacter(agent);

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);

            Assert.IsTrue(_logger.ErrorMessages.Count > 0);
            Assert.IsTrue(_logger.ErrorMessages[0].Contains("does not have an AudioSource"));
        }

        [Test]
        public void HandleRemoteAudioTrackSubscribed_DisposesExistingStream()
        {
            using AudioTrackManager manager = CreateManager();
            string characterId = "test-char-1";
            CreateAudioSource(characterId);
            var agent = new TestCharacterAgent(characterId, "Test");
            _agentRegistry.RegisterCharacter(agent);

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);
            Assert.AreEqual(1, _audioStreamFactory.CreateCallCount);
            Assert.AreEqual(0, _audioStreamFactory.DisposeCallCount);

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-2", characterId);
            Assert.AreEqual(2, _audioStreamFactory.CreateCallCount);
            Assert.AreEqual(1, _audioStreamFactory.DisposeCallCount);
        }

        [Test]
        public void HandleRemoteAudioTrackSubscribed_WhenPlaybackStarts_PublishesCharacterAudioPlaybackStateChanged()
        {
            EventHub eventHub = new(new ImmediateUnityScheduler());
            TestPlaybackAudioStream playbackStream = null;
            _audioStreamFactory.StreamFactoryOverride = () =>
            {
                playbackStream = new TestPlaybackAudioStream(() => { });
                return playbackStream;
            };

            using AudioTrackManager manager = CreateManager(eventHub);
            string characterId = "test-char-1";
            CreateAudioSource(characterId);
            var agent = new TestCharacterAgent(characterId, "Test");
            _agentRegistry.RegisterCharacter(agent);

            CharacterAudioPlaybackStateChanged? publishedEvent = null;
            eventHub.Subscribe<CharacterAudioPlaybackStateChanged>(evt => publishedEvent = evt);

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);
            playbackStream.RaisePlaybackStarted();

            Assert.IsTrue(publishedEvent.HasValue);
            Assert.AreEqual(characterId, publishedEvent.Value.CharacterId);
            Assert.IsTrue(publishedEvent.Value.IsPlaying);
        }

        [Test]
        public void Playback_NamesItsReply_AndTheReplyIsOverOnceItHasCompletedAndStopped()
        {
            const string turnId = "participant-1:character-response-000201";
            using AudioTrackManager manager = CreatePlaybackManager(
                out EventHub eventHub, out TestPlaybackAudioStream playbackStream, out string characterId);
            var playback = new List<CharacterAudioPlaybackStateChanged>();
            var over = new List<CharacterTurnPlaybackCompleted>();
            eventHub.Subscribe<CharacterAudioPlaybackStateChanged>(playback.Add);
            eventHub.Subscribe<CharacterTurnPlaybackCompleted>(over.Add);

            // One reply that pauses for longer than the playback silence window, then resumes and ends.
            eventHub.Publish(new CharacterSpeechStateChanged(characterId, true, DateTime.UtcNow, turnId: turnId));
            playbackStream.RaisePlaybackStarted();
            eventHub.Publish(new CharacterSpeechStateChanged(characterId, false, DateTime.UtcNow, turnId: turnId));
            playbackStream.RaisePlaybackStopped();
            Assert.That(over, Is.Empty, "A speech stop and a playback stop are not the reply's end.");

            eventHub.Publish(new CharacterSpeechStateChanged(characterId, true, DateTime.UtcNow, turnId: turnId));
            playbackStream.RaisePlaybackStarted();
            eventHub.Publish(CharacterTurnCompleted.Create(characterId, "participant-1", false, turnId: turnId));
            Assert.That(over, Is.Empty, "The reply's audio is still playing.");
            playbackStream.RaisePlaybackStopped();

            Assert.That(playback.Select(e => (e.IsPlaying, e.TurnId)),
                Is.EqualTo(new[] { (true, turnId), (false, turnId), (true, turnId), (false, turnId) }));
            Assert.That(over.Select(e => (e.CharacterId, e.TurnId)), Is.EqualTo(new[] { (characterId, turnId) }));
        }

        [Test]
        public void Playback_OfAReplyThatCompletesAfterItsAudioStopped_IsOverAtTheCompletion()
        {
            const string turnId = "participant-1:character-response-000203";
            using AudioTrackManager manager = CreatePlaybackManager(
                out EventHub eventHub, out TestPlaybackAudioStream playbackStream, out string characterId);
            var over = new List<CharacterTurnPlaybackCompleted>();
            eventHub.Subscribe<CharacterTurnPlaybackCompleted>(over.Add);

            eventHub.Publish(new CharacterSpeechStateChanged(characterId, true, DateTime.UtcNow, turnId: turnId));
            playbackStream.RaisePlaybackStarted();
            playbackStream.RaisePlaybackStopped();
            Assert.That(over, Is.Empty);

            eventHub.Publish(CharacterTurnCompleted.Create(characterId, "participant-1", false, turnId: turnId));

            Assert.That(over.Select(e => e.TurnId), Is.EqualTo(new[] { turnId }),
                "No later stop will come, so the completion is where the reply's playback ends.");
        }

        [Test]
        public void Playback_OfAStreamThatDoesNotFollowTheAudibleSignal_NamesNoReply()
        {
            const string turnId = "participant-1:character-response-000204";
            EventHub eventHub = new(new ImmediateUnityScheduler());
            var stream = new StreamLevelPlaybackStream();
            _audioStreamFactory.StreamFactoryOverride = () => stream;
            using AudioTrackManager manager = CreateManager(eventHub);
            const string characterId = "test-char-1";
            CreateAudioSource(characterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId, "Test"));
            var playback = new List<CharacterAudioPlaybackStateChanged>();
            var over = new List<CharacterTurnPlaybackCompleted>();
            eventHub.Subscribe<CharacterAudioPlaybackStateChanged>(playback.Add);
            eventHub.Subscribe<CharacterTurnPlaybackCompleted>(over.Add);
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);

            // The browser's element plays for the whole connection: its start and stop are the stream's.
            stream.RaisePlaybackStarted();
            eventHub.Publish(new CharacterSpeechStateChanged(characterId, true, DateTime.UtcNow, turnId: turnId));
            eventHub.Publish(CharacterTurnCompleted.Create(characterId, "participant-1", false, turnId: turnId));
            stream.RaisePlaybackStopped();

            Assert.That(playback.Select(e => (e.IsPlaying, e.TurnId)),
                Is.EqualTo(new[] { (true, string.Empty), (false, string.Empty) }));
            Assert.That(over, Is.Empty);
        }

        [Test]
        public void Playback_AfterTheConnectionIsCleared_DoesNotReportThePreviousConnectionsReply()
        {
            const string turnId = "participant-1:character-response-000202";
            using AudioTrackManager manager = CreatePlaybackManager(
                out EventHub eventHub, out TestPlaybackAudioStream firstStream, out string characterId);
            var playback = new List<CharacterAudioPlaybackStateChanged>();
            var over = new List<CharacterTurnPlaybackCompleted>();
            eventHub.Subscribe<CharacterAudioPlaybackStateChanged>(playback.Add);
            eventHub.Subscribe<CharacterTurnPlaybackCompleted>(over.Add);

            eventHub.Publish(new CharacterSpeechStateChanged(characterId, true, DateTime.UtcNow, turnId: turnId));
            firstStream.RaisePlaybackStarted();
            firstStream.RaisePlaybackStopped();
            manager.ClearState();
            // The SDK closes the reply that was open when the connection ended, after that clear.
            eventHub.Publish(CharacterTurnCompleted.Create(characterId, "participant-1", false, wasAborted: true,
                abortReason: "disconnected", turnId: turnId, isSynthesized: true));
            playback.Clear();

            TestPlaybackAudioStream nextStream = null;
            _audioStreamFactory.StreamFactoryOverride = () => nextStream = new TestPlaybackAudioStream(() => { });
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);
            nextStream.RaisePlaybackStarted();
            nextStream.RaisePlaybackStopped();

            Assert.That(playback.Select(e => e.TurnId), Is.All.Empty);
            Assert.That(over, Is.Empty);
        }

        private AudioTrackManager CreatePlaybackManager(
            out EventHub eventHub,
            out TestPlaybackAudioStream playbackStream,
            out string characterId)
        {
            eventHub = new EventHub(new ImmediateUnityScheduler());
            TestPlaybackAudioStream created = null;
            _audioStreamFactory.StreamFactoryOverride = () => created = new TestPlaybackAudioStream(() => { });
            AudioTrackManager manager = CreateManager(eventHub);
            characterId = "test-char-1";
            CreateAudioSource(characterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId, "Test"));
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);
            playbackStream = created;
            return manager;
        }

        /// <summary>A stream that reports only its own start and stop, as the WebGL stream does.</summary>
        private sealed class StreamLevelPlaybackStream : IDisposable, IAudioPlaybackStateSource
        {
            public event Action PlaybackStarted;
            public event Action PlaybackStopped;

            public void RaisePlaybackStarted() => PlaybackStarted?.Invoke();
            public void RaisePlaybackStopped() => PlaybackStopped?.Invoke();
            public void Dispose() { }
        }

        [Test]
        public void HandleRemoteAudioTrackSubscribed_WhenFirstWebGLElementIsAlreadyPlaying_ExposesTimingBeforeStartEvent()
        {
            EventHub eventHub = new(new ImmediateUnityScheduler());
            _audioStreamFactory.StreamFactoryOverride = () =>
                new TestPlaybackAudioStream(() => { }) { StartImmediatelyOnSubscribe = true };

            using AudioTrackManager manager = CreateManager(eventHub);
            const string characterId = "test-char-1";
            CreateAudioSource(characterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId, "Test"));

            bool timingWasAvailableDuringStart = false;
            eventHub.Subscribe<CharacterAudioPlaybackStateChanged>(evt =>
            {
                if (!evt.IsPlaying) return;

                timingWasAvailableDuringStart =
                    manager.TryGetAudioMediaTimeline(evt.CharacterId, out AudioMediaTimelineSnapshot snapshot) &&
                    snapshot.State == AudioTimelinePlaybackState.Playing;
            });

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);

            Assert.IsTrue(
                timingWasAvailableDuringStart,
                "The first playback callback must not run before its WebGL media clock is registered.");
        }

        [Test]
        public void BargeInPlayback_OnlyAffectsActiveStream_AndRestoresNextResponse()
        {
            EventHub eventHub = new(new ImmediateUnityScheduler());
            var playbackStates = new List<bool>();
            eventHub.Subscribe<CharacterAudioPlaybackStateChanged>(evt => playbackStates.Add(evt.IsPlaying));
            TestPlaybackAudioStream playbackStream = null;
            _audioStreamFactory.StreamFactoryOverride = () =>
            {
                playbackStream = new TestPlaybackAudioStream(() => { });
                return playbackStream;
            };

            using AudioTrackManager manager = CreateManager(eventHub);
            const string characterId = "test-char-1";
            CreateAudioSource(characterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId, "Test"));

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);

            Assert.That(manager.CommitCharacterAudioInterruption(characterId, 0.12f, false), Is.False);

            playbackStream.RaisePlaybackStarted();
            CollectionAssert.AreEqual(new[] { true }, playbackStates);
            Assert.That(manager.DuckCharacterAudio(characterId, 0.25f, 0.05f, false), Is.True);
            Assert.That(playbackStream.DuckCount, Is.EqualTo(1));
            Assert.That(playbackStream.LastTargetGain, Is.EqualTo(0.25f));

            Assert.That(manager.CommitCharacterAudioInterruption(characterId, 0.12f, false), Is.True);
            Assert.That(playbackStream.CommitCount, Is.EqualTo(1));
            CollectionAssert.AreEqual(new[] { true, false }, playbackStates);

            Assert.That(manager.RestoreInterruptedCharacterAudio(characterId, 0.1f), Is.True);
            Assert.That(playbackStream.RestoreCount, Is.EqualTo(1));
            CollectionAssert.AreEqual(
                new[] { true, false },
                playbackStates,
                "restore must wait for fresh PCM before publishing the next playback start");

            playbackStream.RaisePlaybackStarted();
            CollectionAssert.AreEqual(new[] { true, false, true }, playbackStates);
        }

        [Test]
        public void BargeInPlayback_WhenRestoreReportsContinuousPlayback_RepublishesStarted()
        {
            EventHub eventHub = new(new ImmediateUnityScheduler());
            var playbackStates = new List<bool>();
            eventHub.Subscribe<CharacterAudioPlaybackStateChanged>(evt => playbackStates.Add(evt.IsPlaying));
            TestPlaybackAudioStream playbackStream = null;
            _audioStreamFactory.StreamFactoryOverride = () =>
            {
                playbackStream = new TestPlaybackAudioStream(() => { })
                {
                    PlaybackAlreadyActiveAfterRestore = true
                };
                return playbackStream;
            };

            using AudioTrackManager manager = CreateManager(eventHub);
            const string characterId = "test-char-1";
            CreateAudioSource(characterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId, "Test"));

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);
            playbackStream.RaisePlaybackStarted();
            Assert.That(
                manager.TryGetAudioMediaTimeline(characterId, out AudioMediaTimelineSnapshot initialTimeline),
                Is.True);
            Assert.That(initialTimeline.State, Is.EqualTo(AudioTimelinePlaybackState.Playing));

            Assert.That(manager.CommitCharacterAudioInterruption(characterId, 0.12f, false), Is.True);
            Assert.That(
                playbackStream.MediaTimeline.State,
                Is.EqualTo(AudioTimelinePlaybackState.Playing),
                "the browser element intentionally remains playing while its gain is zero");
            Assert.That(
                manager.TryGetAudioMediaTimeline(characterId, out _),
                Is.False,
                "logical interruption must hide the raw playing browser snapshot");

            playbackStream.RaisePlaybackStarted();
            CollectionAssert.AreEqual(
                new[] { true, false },
                playbackStates,
                "a browser playing callback must not resurrect muted playback");

            Assert.That(manager.RestoreInterruptedCharacterAudio(characterId, 0.1f), Is.True);

            CollectionAssert.AreEqual(new[] { true, false, true }, playbackStates);
            Assert.That(manager.TryGetAudioMediaTimeline(characterId, out _), Is.True);
        }

        [Test]
        public void BargeInCoordinator_VoiceBeforeFirstCharacterSpeech_DoesNotInterruptContinuousWebGLTrack()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            Assert.IsTrue(manager.HasActiveCharacterAudioPlayback,
                "WebGL reports the continuously attached media element as playing between turns");
            Assert.IsFalse(coordinator.HasActivePlayback,
                "transport activity alone is not evidence that the character is speaking");

            bool ducked = coordinator.Duck(BargeInTrigger.ClientVoiceActivity);
            bool committed = coordinator.Commit(BargeInTrigger.ServerVoiceActivity);

            Assert.IsFalse(ducked);
            Assert.IsFalse(committed);
            Assert.IsFalse(coordinator.IsInterrupted);
            Assert.AreEqual(0, playbackStream.DuckCount);
            Assert.AreEqual(0, playbackStream.CommitCount);
        }

        [Test]
        public void BargeInCoordinator_VoiceDuringCharacterSpeech_InterruptsAndRestoresNextResponse()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("test-char-1", "response-1"));
            Assert.IsTrue(coordinator.HasActivePlayback);
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));
            Assert.IsTrue(coordinator.IsInterrupted);
            Assert.AreEqual(1, playbackStream.CommitCount);

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StoppedSpeaking("test-char-1", "response-1"));
            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("test-char-1", "response-2"));

            Assert.IsFalse(coordinator.IsInterrupted);
            Assert.AreEqual(1, playbackStream.RestoreCount);
        }

        [Test]
        public void BargeInCoordinator_ManualInterruptionBeforeSpeech_DoesNotMuteFirstResponse()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            Assert.IsFalse(coordinator.Commit(BargeInTrigger.Manual));
            Assert.IsFalse(coordinator.IsInterrupted);
            Assert.AreEqual(0, playbackStream.CommitCount);

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("test-char-1", "response-1"));

            Assert.IsTrue(coordinator.HasActivePlayback);
            Assert.AreEqual(0, playbackStream.RestoreCount);
            Assert.AreEqual(0, playbackStream.CommitCount);
        }

        [Test]
        public void BargeInCoordinator_OnlyAffectsCharactersWithCurrentSpeechEvidence()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStreams(
                new[] { "character-a", "character-b" },
                out Dictionary<string, TestPlaybackAudioStream> playbackStreams);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("character-a", "response-a-1"));
            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StoppedSpeaking("character-b", "response-b-0"));

            Assert.IsTrue(
                coordinator.HasActivePlayback,
                "a stop from character B must not erase character A's speaking state");
            Assert.IsTrue(coordinator.Duck(BargeInTrigger.ClientVoiceActivity));
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));

            Assert.AreEqual(1, playbackStreams["character-a"].DuckCount);
            Assert.AreEqual(1, playbackStreams["character-a"].CommitCount);
            Assert.AreEqual(0, playbackStreams["character-b"].DuckCount);
            Assert.AreEqual(0, playbackStreams["character-b"].CommitCount);
        }

        [Test]
        public void BargeInCoordinator_CharacterStopsAfterDuck_IsRestoredInsteadOfInterrupted()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("test-char-1"));
            Assert.IsTrue(coordinator.Duck(BargeInTrigger.ClientVoiceActivity));
            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StoppedSpeaking("test-char-1"));
            coordinator.ObserveTurnCompleted(CharacterTurnCompleted.Create("test-char-1", "participant-1", false));

            Assert.IsFalse(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));
            Assert.IsFalse(coordinator.IsInterrupted);
            Assert.AreEqual(0, playbackStream.CommitCount);
            Assert.AreEqual(1, playbackStream.RestoreCount);

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("test-char-1"));

            Assert.IsTrue(coordinator.HasActivePlayback);
            Assert.AreEqual(1, playbackStream.RestoreCount);
        }

        [Test]
        public void BargeInCoordinator_CommitIncludesCharacterThatStartedRespondingAfterDuck()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStreams(
                new[] { "character-a", "character-b" },
                out Dictionary<string, TestPlaybackAudioStream> playbackStreams);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            playbackStreams["character-b"].RaisePlaybackStopped();
            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("character-a", "response-a-1"));

            Assert.IsTrue(coordinator.Duck(BargeInTrigger.ClientVoiceActivity));
            Assert.AreEqual(1, playbackStreams["character-a"].DuckCount);
            Assert.AreEqual(0, playbackStreams["character-b"].DuckCount);

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("character-b", "response-b-1"));
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));

            Assert.AreEqual(1, playbackStreams["character-a"].CommitCount);
            Assert.AreEqual(1, playbackStreams["character-b"].CommitCount);
        }

        [Test]
        public void BargeInCoordinator_RestoresEachInterruptedCharacterOnItsOwnNextResponse()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStreams(
                new[] { "character-a", "character-b" },
                out Dictionary<string, TestPlaybackAudioStream> playbackStreams);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("character-a", "response-a-1"));
            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("character-b", "response-b-1"));
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.Manual));
            Assert.IsTrue(coordinator.IsInterrupted);

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StoppedSpeaking("character-b", "response-b-1"));
            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("character-b", "response-b-2"));

            Assert.AreEqual(0, playbackStreams["character-a"].RestoreCount);
            Assert.AreEqual(1, playbackStreams["character-b"].RestoreCount);
            Assert.IsTrue(
                coordinator.IsInterrupted,
                "character A must remain interrupted until its own next response");

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StoppedSpeaking("character-a", "response-a-1"));
            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("character-a", "response-a-2"));

            Assert.AreEqual(1, playbackStreams["character-a"].RestoreCount);
            Assert.IsFalse(coordinator.IsInterrupted);
        }

        [TestCase("no_target")]
        [TestCase("worker_finished")]
        public void BargeInCoordinator_RefusedInterrupt_RestoresOnlyTheAnsweringCharacter(string outcome)
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStreams(
                new[] { "character-a", "character-b" },
                out Dictionary<string, TestPlaybackAudioStream> playbackStreams);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);
            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("character-a", "response-a-1"));
            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("character-b", "response-b-1"));
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.Manual));

            // core-service _handle_interrupt_bot error answer.
            bool restored = coordinator.ObserveInterruptResult(ServerCommandResultReceived.Create(
                "interrupt-bot", "error", "No interruption target on the effective output path",
                new JObject { ["outcome"] = outcome }, "character-b", "participant-2"));

            Assert.IsTrue(restored);
            Assert.AreEqual(0, playbackStreams["character-a"].RestoreCount);
            Assert.AreEqual(1, playbackStreams["character-b"].RestoreCount);
            Assert.IsTrue(coordinator.IsInterrupted, "character A's interruption stands");
        }

        [Test]
        public void BargeInCoordinator_SuccessfulOrDebouncedInterrupt_KeepsTheFade()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);
            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("test-char-1", "response-1"));
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.Manual));

            Assert.IsFalse(coordinator.ObserveInterruptResult(ServerCommandResultReceived.Create(
                "interrupt-bot", "success", "Bot interrupted successfully",
                new JObject { ["outcome"] = "completed" }, "test-char-1", "participant-1")));
            Assert.IsFalse(coordinator.ObserveInterruptResult(ServerCommandResultReceived.Create(
                "interrupt-bot", "success", "Bot interrupt debounced (duplicate within window)",
                new JObject { ["debounced"] = true }, "test-char-1", "participant-1")));
            Assert.IsFalse(coordinator.ObserveInterruptResult(ServerCommandResultReceived.Create(
                "stt-toggle", "error", "STT reconnect failed; start a new session",
                new JObject { ["reason"] = "stt_reconnect_failed" }, "test-char-1", "participant-1")));

            Assert.AreEqual(0, playbackStream.RestoreCount);
            Assert.IsTrue(coordinator.IsInterrupted);
        }

        [Test]
        public void BargeInCoordinator_DuplicateStartWithoutUtteranceId_DoesNotUndoInterruption()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("test-char-1"));
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("test-char-1"));

            Assert.IsTrue(coordinator.IsInterrupted);
            Assert.AreEqual(0, playbackStream.RestoreCount);

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StoppedSpeaking("test-char-1"));
            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("test-char-1"));

            Assert.IsFalse(coordinator.IsInterrupted);
            Assert.AreEqual(1, playbackStream.RestoreCount);
        }

        [Test]
        public void BargeInCoordinator_ConnectionBoundaryReset_DoesNotRestorePlayback()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("test-char-1", "response-1"));
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));

            coordinator.ResetForConnectionBoundary();
            coordinator.ResetForConnectionBoundary();

            Assert.IsFalse(coordinator.IsInterrupted);
            Assert.IsFalse(coordinator.HasActivePlayback);
            Assert.AreEqual(0, playbackStream.RestoreCount);
        }

        [Test]
        public void BargeInCoordinator_InterruptionInAPauseBetweenSentences_FadesTheReply()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1"));

            Assert.IsTrue(coordinator.HasActivePlayback, "the reply is paused between sentences, not over");
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));
            Assert.AreEqual(1, playbackStream.CommitCount);
        }

        [Test]
        public void BargeInCoordinator_ReplyCompleted_StopsResponding()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1"));
            coordinator.ObserveTurnCompleted(ReplyCompleted("test-char-1", "turn-1"));

            Assert.IsFalse(coordinator.HasActivePlayback);
            Assert.IsFalse(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));
            Assert.AreEqual(0, playbackStream.CommitCount);
        }

        [Test]
        public void BargeInCoordinator_CompletionOfAnEarlierReply_KeepsTheNewReplyResponding()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-2"));
            coordinator.ObserveTurnCompleted(ReplyCompleted("test-char-1", "turn-1"));

            Assert.IsTrue(coordinator.HasActivePlayback);
        }

        [Test]
        public void BargeInCoordinator_NextReplyReusingTheServerId_IsRestoredWhenItStarts()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1", "cs-1:r3"));
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-2", "cs-1:r3"));

            Assert.IsFalse(coordinator.IsInterrupted);
            Assert.AreEqual(1, playbackStream.RestoreCount);
        }

        [Test]
        public void BargeInCoordinator_CommitInANativePause_KeepsTheResumedReplyFaded()
        {
            var markers = new List<BargeInMarkerStage>();
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree,
                marker => markers.Add(marker.Stage));

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1"));
            PauseLikeNativePlayback(playbackStream);

            Assert.IsTrue(coordinator.HasActivePlayback, "a silent pause in the reply is still the reply");
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));
            Assert.AreEqual(1, playbackStream.CommitCount);

            playbackStream.RaisePlaybackStarted();
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));

            Assert.IsTrue(coordinator.IsInterrupted, "the same reply resuming after the pause stays faded");
            Assert.IsFalse(manager.HasActiveCharacterAudioPlayback, "the resumed audio is suppressed");
            Assert.AreEqual(0, playbackStream.RestoreCount);
            CollectionAssert.AreEqual(new[] { BargeInMarkerStage.FadeStarted }, markers);
        }

        [Test]
        public void BargeInCoordinator_CommitInANativePause_RestoresWhenTheSameReplyStopsAndStartsAgain()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1"));
            PauseLikeNativePlayback(playbackStream);
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));

            Assert.IsFalse(coordinator.IsInterrupted, "a server that went on with the reply gets its audio back");
            Assert.AreEqual(1, playbackStream.RestoreCount);
        }

        [Test]
        public void BargeInCoordinator_CommitInANativePause_NextReplyRestoresOnce()
        {
            var markers = new List<BargeInMarkerStage>();
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree,
                marker => markers.Add(marker.Stage));

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1"));
            PauseLikeNativePlayback(playbackStream);
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));
            coordinator.ObserveTurnCompleted(ReplyCompleted("test-char-1", "turn-1"));

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-2"));
            playbackStream.RaisePlaybackStarted();
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-2"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-2"));

            Assert.IsFalse(coordinator.IsInterrupted);
            Assert.IsTrue(manager.HasActiveCharacterAudioPlayback);
            Assert.AreEqual(1, playbackStream.RestoreCount);
            CollectionAssert.AreEqual(
                new[] { BargeInMarkerStage.FadeStarted, BargeInMarkerStage.PlaybackRestored },
                markers);
        }

        [Test]
        public void BargeInCoordinator_DuckInANativePause_CancelRestoresTheVolume()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1"));
            PauseLikeNativePlayback(playbackStream);

            Assert.IsTrue(coordinator.Duck(BargeInTrigger.ClientVoiceActivity));
            Assert.AreEqual(1, playbackStream.DuckCount);
            Assert.AreEqual(BargeInCoordinator.DefaultDuckGain, playbackStream.LastTargetGain);
            Assert.IsTrue(coordinator.CancelDuck());

            Assert.IsFalse(coordinator.IsDucked);
            Assert.AreEqual(1, playbackStream.RestoreCount);
            Assert.IsFalse(manager.HasActiveCharacterAudioPlayback, "restoring the volume does not start playback");
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity), "the reply can still be interrupted");
        }

        [Test]
        public void BargeInCoordinator_NativePause_LeavesACharacterThatIsNotRespondingUntouched()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStreams(
                new[] { "character-a", "character-b" },
                out Dictionary<string, TestPlaybackAudioStream> playbackStreams);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(ReplySpeech("character-a", true, "turn-a"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("character-a", false, "turn-a"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("character-b", true, "turn-b"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("character-b", false, "turn-b"));
            coordinator.ObserveTurnCompleted(ReplyCompleted("character-b", "turn-b"));
            PauseLikeNativePlayback(playbackStreams["character-a"]);
            PauseLikeNativePlayback(playbackStreams["character-b"]);

            Assert.IsTrue(coordinator.Duck(BargeInTrigger.ClientVoiceActivity));
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));

            Assert.AreEqual(1, playbackStreams["character-a"].DuckCount);
            Assert.AreEqual(1, playbackStreams["character-a"].CommitCount);
            Assert.AreEqual(0, playbackStreams["character-b"].DuckCount);
            Assert.AreEqual(0, playbackStreams["character-b"].CommitCount);
            Assert.AreEqual(0, playbackStreams["character-b"].RestoreCount);
        }

        [Test]
        public void BargeInCoordinator_CompletionWithoutTurnId_EndsTheReply()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1"));
            coordinator.ObserveTurnCompleted(ReplyCompleted("test-char-1", null));

            Assert.IsFalse(coordinator.HasActivePlayback);
        }

        [Test]
        public void BargeInCoordinator_CompletionResolvedToTheCharacter_EndsTheReplyOfItsUnboundParticipant()
        {
            // Speech from a participant not yet bound to a character is keyed by its participant id, while
            // its completion names the room's character. A track registered under that id shows the entry.
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStreams(
                new[] { "participant-7" },
                out _);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(ReplySpeech("participant-7", true, "turn-1"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("participant-7", false, "turn-1"));
            coordinator.ObserveTurnCompleted(
                CharacterTurnCompleted.Create("test-char-1", "participant-7", false, turnId: "turn-1"));

            Assert.IsFalse(coordinator.HasActivePlayback);
        }

        [Test]
        public void BargeInCoordinator_IsReplyPaused_OnlyInASilentPauseOfAReplyThatCanStillBeInterrupted()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            Assert.IsFalse(coordinator.IsReplyPaused, "no reply");
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1"));
            Assert.IsFalse(coordinator.IsReplyPaused, "the reply is audible");

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1"));
            PauseLikeNativePlayback(playbackStream);
            Assert.IsTrue(coordinator.IsReplyPaused);

            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));
            Assert.IsFalse(coordinator.IsReplyPaused, "an interrupted reply has nothing left to interrupt");
        }

        [Test]
        public void BargeInCoordinator_IsReplyPaused_FalseAfterTheReplyEndsOrWhileAnotherReplyIsAudible()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStreams(
                new[] { "character-a", "character-b" },
                out Dictionary<string, TestPlaybackAudioStream> playbackStreams);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);

            coordinator.ObserveCharacterSpeech(ReplySpeech("character-a", true, "turn-a"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("character-a", false, "turn-a"));
            PauseLikeNativePlayback(playbackStreams["character-a"]);
            coordinator.ObserveCharacterSpeech(ReplySpeech("character-b", true, "turn-b"));
            Assert.IsFalse(coordinator.IsReplyPaused, "character B's reply is audible");

            coordinator.ObserveTurnCompleted(ReplyCompleted("character-b", "turn-b"));
            coordinator.ObserveTurnCompleted(ReplyCompleted("character-a", "turn-a"));
            PauseLikeNativePlayback(playbackStreams["character-b"]);
            Assert.IsFalse(coordinator.IsReplyPaused, "both replies are over");
        }

        [Test]
        public void BargeInCoordinator_IsReplyPaused_FalseWhileACharacterThatIsNotRespondingIsAudible()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStreams(
                new[] { "character-a", "character-b" },
                out Dictionary<string, TestPlaybackAudioStream> playbackStreams);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);
            var holdoff = new CharacterAudibleHoldoff();

            coordinator.ObserveCharacterSpeech(ReplySpeech("character-a", true, "turn-a"));
            coordinator.ObserveCharacterSpeech(ReplySpeech("character-a", false, "turn-a"));
            PauseLikeNativePlayback(playbackStreams["character-a"]);

            Assert.IsFalse(coordinator.IsReplyPaused, "character B's audio is coming out of the speakers");
            Assert.IsFalse(
                holdoff.ShouldProcess(manager.HasActiveCharacterAudioPlayback, coordinator.IsReplyPaused, 0d),
                "detection waits out the holdoff over character B's audio");
            Assert.IsTrue(holdoff.ShouldProcess(
                manager.HasActiveCharacterAudioPlayback,
                coordinator.IsReplyPaused,
                CharacterAudibleHoldoff.HoldoffSeconds));
        }

        [Test]
        public void BargeInCoordinator_SilentReply_IsATargetWithinTheWindowAfterItsLastStop()
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree,
                utcNow: () => now);

            // The stop event's own Timestamp is wrong (a publisher-supplied clock would not agree with
            // utcNow); the window must still be measured against the injected clock, not it.
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1", at: now));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1", at: DateTime.MinValue));
            PauseLikeNativePlayback(playbackStream);
            now += TimeSpan.FromSeconds(BargeInCoordinator.SilentReplyWindowSeconds - 0.1);

            Assert.IsTrue(coordinator.HasActivePlayback);
            Assert.IsTrue(coordinator.IsReplyPaused);
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));
            Assert.AreEqual(1, playbackStream.CommitCount);
        }

        [Test]
        public void BargeInCoordinator_SilentReply_IsNoLongerATargetAfterTheWindow()
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree,
                utcNow: () => now);

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1", at: now));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1", at: DateTime.MinValue));
            PauseLikeNativePlayback(playbackStream);
            now += TimeSpan.FromSeconds(BargeInCoordinator.SilentReplyWindowSeconds + 0.1);

            Assert.IsFalse(coordinator.HasActivePlayback, "a completion that never came does not keep the idle track");
            Assert.IsFalse(coordinator.IsReplyPaused);
            Assert.IsFalse(coordinator.Duck(BargeInTrigger.ClientVoiceActivity));
            Assert.IsFalse(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));
            Assert.AreEqual(0, playbackStream.DuckCount);
            Assert.AreEqual(0, playbackStream.CommitCount);
        }

        [Test]
        public void BargeInCoordinator_AudibleReply_IsATargetAfterTheWindow()
        {
            DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree,
                utcNow: () => now);

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1", at: now));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1", at: DateTime.MinValue));
            now += TimeSpan.FromSeconds(BargeInCoordinator.SilentReplyWindowSeconds + 1);

            Assert.IsTrue(coordinator.HasActivePlayback, "the reply's audio is still playing");
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));
            Assert.AreEqual(1, playbackStream.CommitCount);
        }

        [Test]
        public void BargeInCoordinator_SpeechStart_RestartsTheWindow()
        {
            DateTime start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime now = start;
            double window = BargeInCoordinator.SilentReplyWindowSeconds;
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree,
                utcNow: () => now);

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1", at: start));
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1", at: DateTime.MinValue));
            PauseLikeNativePlayback(playbackStream);
            now = start.AddSeconds(window + 1);
            Assert.IsFalse(coordinator.HasActivePlayback);

            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", true, "turn-1", at: now));
            Assert.IsTrue(coordinator.HasActivePlayback, "the next sentence started and its audio is on its way");

            // The clock advances to the moment of the second stop before it is observed, so the injected
            // utcNow (not the event's own, wrong Timestamp) is what the window is measured against.
            now = now.AddSeconds(1);
            coordinator.ObserveCharacterSpeech(ReplySpeech("test-char-1", false, "turn-1", at: DateTime.MinValue));
            DateTime secondStop = now;
            now = secondStop.AddSeconds(window - 0.1);
            Assert.IsTrue(coordinator.HasActivePlayback, "the window counts from the latest stop");

            now = secondStop.AddSeconds(window + 0.1);
            Assert.IsFalse(coordinator.HasActivePlayback);
        }

        // Native playback follows the audio signal: it reports a stop about half a second into a pause
        // between sentences, and after a restore waits for fresh audio before reporting a start.
        private static void PauseLikeNativePlayback(TestPlaybackAudioStream playbackStream)
        {
            playbackStream.PlaybackAlreadyActiveAfterRestore = false;
            playbackStream.RaisePlaybackStopped();
        }

        private static CharacterSpeechStateChanged ReplySpeech(string characterId, bool speaking, string turnId,
            string responseId = null, DateTime? at = null) =>
            new(characterId, speaking, at ?? DateTime.UtcNow, responseId, turnId);

        private static CharacterTurnCompleted ReplyCompleted(string characterId, string turnId) =>
            CharacterTurnCompleted.Create(characterId, "participant-1", false, turnId: turnId);

        [Test]
        public async Task RoomDisconnectRuntimeAdapter_ResetsBargeInBeforeRemovingAudioRegistrations()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);
            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("test-char-1", "response-1"));
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));

            int resetCallCount = 0;
            bool firstResetRanBeforeStreamDisposal = false;
            var disconnectAdapter = new RoomDisconnectRuntimeAdapter(
                () => manager,
                () => null,
                (_, _) => { },
                (_, _, _) => { },
                () =>
                {
                    resetCallCount++;
                    if (resetCallCount == 1)
                        firstResetRanBeforeStreamDisposal = !playbackStream.IsDisposed;
                    coordinator.ResetForConnectionBoundary();
                });

            await disconnectAdapter.DisconnectAsync(CancellationToken.None);

            Assert.IsTrue(firstResetRanBeforeStreamDisposal);
            Assert.AreEqual(2, resetCallCount);
            Assert.IsTrue(playbackStream.IsDisposed);
            Assert.IsFalse(coordinator.IsInterrupted);
            Assert.AreEqual(
                0,
                playbackStream.RestoreCount,
                "teardown must not briefly restore or republish interrupted WebGL playback");
        }

        [Test]
        public void RoomDisconnectRuntimeAdapter_FailureClearsLateSpeechEvidence()
        {
            using AudioTrackManager manager =
                CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream playbackStream);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree);
            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("test-char-1", "response-1"));
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));

            int resetCallCount = 0;
            var disconnectAdapter = new RoomDisconnectRuntimeAdapter(
                () => manager,
                () => throw new InvalidOperationException("disconnect failed"),
                (_, _) => { },
                (_, _, _) => { },
                () =>
                {
                    coordinator.ResetForConnectionBoundary();
                    resetCallCount++;
                    if (resetCallCount == 1)
                    {
                        coordinator.ObserveCharacterSpeech(
                            CharacterSpeechStateChanged.StartedSpeaking(
                                "test-char-1",
                                "late-response"));
                    }
                });

            Assert.ThrowsAsync<InvalidOperationException>(
                async () => await disconnectAdapter.DisconnectAsync(CancellationToken.None));
            Assert.AreEqual(2, resetCallCount);
            Assert.IsTrue(playbackStream.IsDisposed);

            TestPlaybackAudioStream reconnectedPlaybackStream = null;
            _audioStreamFactory.StreamFactoryOverride = () =>
            {
                reconnectedPlaybackStream = new TestPlaybackAudioStream(() => { });
                return reconnectedPlaybackStream;
            };
            manager.HandleRemoteAudioTrackSubscribed(
                null,
                "participant-2",
                "test-char-1");
            reconnectedPlaybackStream.RaisePlaybackStarted();

            Assert.IsFalse(
                coordinator.HasActivePlayback,
                "late speech evidence from the failed disconnect must not affect the next connection");
        }

        [Test]
        public void HandleRemoteAudioTrackUnsubscribed_DisposesStream()
        {
            using AudioTrackManager manager = CreateManager();
            string characterId = "test-char-1";
            AudioSource audioSource = CreateAudioSource(characterId);
            var agent = new TestCharacterAgent(characterId, "Test");
            _agentRegistry.RegisterCharacter(agent);
            _agentRegistry.SetParticipantId(characterId, "participant-1");

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);
            manager.HandleRemoteAudioTrackUnsubscribed("participant-1");

            Assert.AreEqual(1, _audioStreamFactory.DisposeCallCount);
            Assert.IsFalse(audioSource.isPlaying);
        }

        [Test]
        public void HandleRemoteAudioTrackSubscribed_UnknownParticipantWithMultipleCharacters_IsRejectedOnce()
        {
            using AudioTrackManager manager = CreateManager();
            for (int i = 1; i <= 2; i++)
            {
                string characterId = $"test-char-{i}";
                CreateAudioSource(characterId);
                _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId));
            }

            manager.HandleRemoteAudioTrackSubscribed(null, "unknown-sid-1", "unknown-identity-1");
            manager.HandleRemoteAudioTrackSubscribed(null, "unknown-sid-2", "unknown-identity-2");

            Assert.AreEqual(0, _audioStreamFactory.CreateCallCount);
            Assert.AreEqual(
                1,
                _logger.WarningMessages.FindAll(message =>
                    message.Contains("Rejected ambiguous remote audio route")).Count);
        }

        [Test]
        public void HandleRemoteAudioTrackUnsubscribed_DisposesParticipantRegistrationAfterRegistryBindingClears()
        {
            using AudioTrackManager manager = CreateManager();
            const string characterId = "test-char-1";
            CreateAudioSource(characterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId));

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);
            _agentRegistry.ClearTransportBindings();
            manager.HandleRemoteAudioTrackUnsubscribed("participant-1");

            Assert.AreEqual(1, _audioStreamFactory.DisposeCallCount);
            Assert.IsFalse(manager.TryGetAudioTimeline(characterId, out _));
        }

        [Test]
        public void HandleRemoteAudioTrackSubscribed_SkipsDebugLoggingWhenDisabled()
        {
            _logger.Level = LogLevel.Info;
            using AudioTrackManager manager = CreateManager();
            string characterId = "test-char-1";
            CreateAudioSource(characterId);
            var agent = new TestCharacterAgent(characterId, "Test");
            _agentRegistry.RegisterCharacter(agent);

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);

            Assert.AreEqual(0, _logger.DebugMessages.Count,
                "Debug logs should be skipped when debug level is disabled");
        }

        [Test]
        public void HandleRemoteAudioTrackSubscribed_LogsDebugWhenEnabled()
        {
            _logger.Level = LogLevel.Debug;
            using AudioTrackManager manager = CreateManager();
            string characterId = "test-char-1";
            CreateAudioSource(characterId);
            var agent = new TestCharacterAgent(characterId, "Test");
            _agentRegistry.RegisterCharacter(agent);

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);

            Assert.IsTrue(_logger.DebugMessages.Count > 0,
                "Debug logs should be present when debug level is enabled");
        }
    }
}
