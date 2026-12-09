using System;
using System.Collections.Generic;
using Convai.CoreApi;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Networking.Audio;
using Convai.Runtime.Networking.Media;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     A participant's audio that is routed again while it already plays keeps playing. In a WebGL
    ///     player every stream of one track plays through that track's browser audio elements, and a
    ///     stream that is disposed detaches all of them, so the stream being replaced has to go before its
    ///     replacement is created.
    /// </summary>
    public partial class AudioTrackManagerTests
    {
        private const string ReplacedStreamTookTheAudio =
            "Disposing the replaced stream took the audio of the stream that replaced it.";

        /// <summary>One remote track's playback as a WebGL player has it: shared by every stream of the track.</summary>
        private sealed class SharedTrackPlayback
        {
            private readonly List<SharedTrackStream> _attached = new();

            public List<SharedTrackStream> Streams { get; } = new();

            public SharedTrackStream Newest => Streams[Streams.Count - 1];

            public SharedTrackStream CreateStream()
            {
                var stream = new SharedTrackStream(this);
                Streams.Add(stream);
                _attached.Add(stream);
                return stream;
            }

            public void DetachAll()
            {
                foreach (SharedTrackStream stream in _attached) stream.IsActive = false;
                _attached.Clear();
            }
        }

        private sealed class SharedTrackStream : IDisposable, IAudioPlaybackStateSource
        {
            private readonly SharedTrackPlayback _track;

            public SharedTrackStream(SharedTrackPlayback track)
            {
                _track = track;
                IsActive = true;
            }

            public bool IsActive { get; set; }
            public bool IsDisposed { get; private set; }

#pragma warning disable CS0067 // The manager subscribes; these tests raise neither.
            public event Action PlaybackStarted;
            public event Action PlaybackStopped;
#pragma warning restore CS0067

            public void Dispose()
            {
                IsDisposed = true;
                _track.DetachAll();
            }
        }

        /// <summary>Makes the factory create each stream on the next of <paramref name="tracks" />, in order.</summary>
        private void UseSharedTrackPlayback(params SharedTrackPlayback[] tracks)
        {
            int next = 0;
            _audioStreamFactory.StreamFactoryOverride = () => tracks[Math.Min(next++, tracks.Length - 1)].CreateStream();
        }

        private static void AssertReplacedAndStillPlaying(SharedTrackPlayback track)
        {
            Assert.AreEqual(2, track.Streams.Count);
            Assert.IsTrue(track.Streams[0].IsDisposed, "The replaced stream was left alive.");
            Assert.IsTrue(track.Newest.IsActive, ReplacedStreamTookTheAudio);
        }

        [Test]
        public void BindParticipantAudioOutput_ForACharacterThatAlreadyPlays_KeepsItsAudioPlaying()
        {
            var track = new SharedTrackPlayback();
            UseSharedTrackPlayback(track);
            using AudioTrackManager manager = CreateManager();
            const string characterId = "test-char-1";
            AudioSource source = CreateAudioSource(characterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId, "Test"));
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);

            manager.BindParticipantAudioOutput(characterId, source);

            AssertReplacedAndStillPlaying(track);
        }

        [Test]
        public void BindParticipantAudioOutput_ASecondTimeForACharacter_KeepsItsAudioPlaying()
        {
            var track = new SharedTrackPlayback();
            UseSharedTrackPlayback(track);
            using AudioTrackManager manager = CreateManager();
            const string characterId = "test-char-1";
            AudioSource source = CreateAudioSource(characterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId, "Test"));
            manager.BindParticipantAudioOutput(characterId, source);
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);

            manager.BindParticipantAudioOutput(characterId, source);

            AssertReplacedAndStillPlaying(track);
        }

        [Test]
        public void BindParticipantAudioOutput_ASecondTimeForAParticipantThatIsNoCharacter_KeepsItsAudioPlaying()
        {
            var track = new SharedTrackPlayback();
            UseSharedTrackPlayback(track);
            using AudioTrackManager manager = CreateManager();
            AudioSource firstSource = CreateAudioSource("human-participant-first");
            AudioSource secondSource = CreateAudioSource("human-participant-second");
            manager.BindParticipantAudioOutput("human-1", firstSource);
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", "human-1");

            manager.BindParticipantAudioOutput("human-1", secondSource);

            AssertReplacedAndStillPlaying(track);
        }

        [Test]
        public void BindParticipantAudioOutput_ForACharacterThatNoLongerResolves_ReplacesItsStream()
        {
            var track = new SharedTrackPlayback();
            UseSharedTrackPlayback(track);
            using AudioTrackManager manager = CreateManager();
            const string characterId = "test-char-1";
            AudioSource source = CreateAudioSource(characterId);
            var character = new TestCharacterAgent(characterId, "Test");
            _agentRegistry.RegisterCharacter(character);
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", characterId);
            _agentRegistry.Unregister(character);
            _agentRegistry.ClearTransportBindings();

            manager.BindParticipantAudioOutput(characterId, source);

            AssertReplacedAndStillPlaying(track);
        }

        [Test]
        public void BindParticipantAudioOutput_WhenNoStreamCanBeCreated_SaysThatTheParticipantWillNotPlay()
        {
            using AudioTrackManager manager = CreateManager();
            AudioSource source = CreateAudioSource("human-participant");
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", "human-1");
            _audioStreamFactory.ReturnNull = true;
            _logger.Entries.Clear();

            manager.BindParticipantAudioOutput("human-1", source);

            Assert.AreEqual(1, _logger.ErrorMessages.FindAll(message =>
                message.Contains("factory returned null for bound participant")).Count);
        }

        [Test]
        public void HandleRemoteAudioTrackSubscribed_AgainForACharacterInAMultiCharacterRoom_KeepsItsAudioPlaying()
        {
            var track = new SharedTrackPlayback();
            UseSharedTrackPlayback(track);
            using AudioTrackManager manager = CreateMultiCharacterRoomManager(1);
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", "character:membership-1");

            // What enabling remote audio for a character that already has it does.
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", "character:membership-1");

            AssertReplacedAndStillPlaying(track);
        }

        [Test]
        public void HandleRemoteAudioTrackSubscribed_AgainForOneCharacter_LeavesTheOtherCharactersStreamAlone()
        {
            var first = new SharedTrackPlayback();
            var second = new SharedTrackPlayback();
            UseSharedTrackPlayback(first, second, first);
            using AudioTrackManager manager = CreateMultiCharacterRoomManager(2);
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", "character:membership-1");
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-2", "character:membership-2");

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", "character:membership-1");

            AssertReplacedAndStillPlaying(first);
            Assert.AreEqual(1, second.Streams.Count);
            Assert.IsFalse(second.Newest.IsDisposed, "Routing one character again disposed another character's stream.");
            Assert.IsTrue(second.Newest.IsActive);
        }

        /// <summary>A manager on a real registry whose first <paramref name="characterCount" /> characters hold seats.</summary>
        private AudioTrackManager CreateMultiCharacterRoomManager(int characterCount)
        {
            var registry = new AgentRegistry();
            var memberships = new List<string>();
            for (int i = 1; i <= characterCount; i++)
            {
                var character = new TestCharacterAgent($"character-{i}", $"Test {i}");
                registry.RegisterCharacter(character);
                registry.SetAudioSource(character, CreateAudioSource($"character-{i}"));
                memberships.Add($@"{{
                    'membership_id':'membership-{i}',
                    'character_id':'character-{i}',
                    'session_id':'session-{i}',
                    'character_session_id':'character-session-{i}',
                    'participant_identity':'character:membership-{i}',
                    'is_initial':{(i == 1 ? "true" : "false")},
                    'provisioning_status':'dispatch_accepted'
                }}");
            }

            registry.Configure(
                new RoomDetails(
                    "token",
                    "room-name",
                    "session-1",
                    "wss://room",
                    roomSessionId: "room-1",
                    activeMembershipId: "membership-1",
                    routeEpoch: 0,
                    characters: JsonConvert.DeserializeObject<List<RoomCharacterDetails>>(
                        $"[{string.Join(",", memberships)}]")),
                registry.Characters);
            foreach (IConvaiCharacterAgent character in registry.Characters)
                Assert.IsNotNull(registry.CurrentMultiCharacterSession.FindByCharacter(character),
                    "The test needs every character to hold a seat in the room.");

            return new AudioTrackManager(
                () => _nullRoom,
                registry,
                _logger,
                _audioStreamFactory);
        }
    }
}
