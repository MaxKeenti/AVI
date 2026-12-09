using System;
using System.Reflection;
using Convai.Runtime.Components;
using Convai.Runtime.Networking.Audio;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     A character's voice level, from <see cref="ConvaiAudioOutput.VoiceLevel" /> down to the stream
    ///     that measures it.
    /// </summary>
    public partial class AudioTrackManagerTests
    {
        private const string VoiceCharacterId = "test-char-1";

        /// <summary>A stream that measures itself, as the WebGL one does.</summary>
        private sealed class TestLevelAudioStream : IDisposable, IAudioOutputLevelSource
        {
            public bool Available { get; set; } = true;
            public float Level { get; set; }
            public int ReadCount { get; private set; }

            public bool IsOutputLevelAvailable => Available;

            public float ReadOutputLevel()
            {
                ReadCount++;
                return Level;
            }

            public void Dispose() { }
        }

        [Test]
        public void VoiceLevel_OfAStreamThatMeasuresItself_IsThatStreamsReading()
        {
            using AudioTrackManager manager = CreateManagerWithVoiceStream(out TestLevelAudioStream stream);
            stream.Level = 0.42f;

            Assert.IsTrue(manager.IsAudioOutputLevelAvailable(VoiceCharacterId));
            Assert.AreEqual(0.42f, manager.GetAudioOutputLevel(VoiceCharacterId), 1e-6f);
        }

        [Test]
        public void VoiceLevel_AsksOnlyForAvailability_WithoutMeasuring()
        {
            using AudioTrackManager manager = CreateManagerWithVoiceStream(out TestLevelAudioStream stream);

            Assert.IsTrue(manager.IsAudioOutputLevelAvailable(VoiceCharacterId));

            Assert.AreEqual(0, stream.ReadCount, "an availability check must not cost a measurement");
        }

        [TestCase(float.NaN, 0f)]
        [TestCase(-0.2f, 0f)]
        [TestCase(1.7f, 1f)]
        [TestCase(float.PositiveInfinity, 1f)]
        public void VoiceLevel_OutsideTheRange_IsBroughtIntoIt(float measured, float expected)
        {
            using AudioTrackManager manager = CreateManagerWithVoiceStream(out TestLevelAudioStream stream);
            stream.Level = measured;

            Assert.AreEqual(expected, manager.GetAudioOutputLevel(VoiceCharacterId));
        }

        [Test]
        public void VoiceLevel_WhileTheStreamCannotMeasure_IsUnavailableAndZero()
        {
            using AudioTrackManager manager = CreateManagerWithVoiceStream(out TestLevelAudioStream stream);
            stream.Level = 0.42f;
            stream.Available = false;

            Assert.IsFalse(manager.IsAudioOutputLevelAvailable(VoiceCharacterId));
            Assert.AreEqual(0f, manager.GetAudioOutputLevel(VoiceCharacterId));
            Assert.AreEqual(0, stream.ReadCount, "a stream that cannot measure is not asked to");
        }

        [Test]
        public void VoiceLevel_OfACharacterWithNoVoiceTrack_IsUnavailableAndZero()
        {
            using AudioTrackManager manager = CreateManagerWithVoiceStream(out TestLevelAudioStream stream);
            stream.Level = 0.42f;

            Assert.IsFalse(manager.IsAudioOutputLevelAvailable("someone-else"));
            Assert.AreEqual(0f, manager.GetAudioOutputLevel("someone-else"));
            Assert.IsFalse(manager.IsAudioOutputLevelAvailable(null));
            Assert.AreEqual(0f, manager.GetAudioOutputLevel(string.Empty));
        }

        [Test]
        public void VoiceLevel_AfterTheVoiceTrackIsGone_IsUnavailableAndZero()
        {
            using AudioTrackManager manager = CreateManagerWithVoiceStream(out TestLevelAudioStream stream);
            stream.Level = 0.42f;

            manager.HandleRemoteAudioTrackUnsubscribed("participant-1");

            Assert.IsFalse(manager.IsAudioOutputLevelAvailable(VoiceCharacterId));
            Assert.AreEqual(0f, manager.GetAudioOutputLevel(VoiceCharacterId));
        }

        [Test]
        public void VoiceLevel_AfterTheSessionsRemoteAudioIsCleared_IsUnavailableAndZero()
        {
            using AudioTrackManager manager = CreateManagerWithVoiceStream(out TestLevelAudioStream stream);
            stream.Level = 0.42f;
            Assert.IsTrue(manager.IsAudioOutputLevelAvailable(VoiceCharacterId));

            manager.ClearRemoteAudio();

            Assert.IsFalse(manager.IsAudioOutputLevelAvailable(VoiceCharacterId));
            Assert.AreEqual(0f, manager.GetAudioOutputLevel(VoiceCharacterId));
        }

        [Test]
        public void VoiceLevel_OfAStreamThatPlaysThroughTheAudioSource_IsAvailable()
        {
            // The default test stream measures nothing itself, as the native one: the reading is the
            // AudioSource's, which plays nothing in EditMode. What it reads from a playing source is
            // PlayMode's: APlaybackWhoseStreamPlaysThroughTheSource_IsMeasuredOnThatSource.
            using AudioTrackManager manager = CreateManager();
            CreateAudioSource(VoiceCharacterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(VoiceCharacterId, "Test"));
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", VoiceCharacterId);

            Assert.IsTrue(manager.IsAudioOutputLevelAvailable(VoiceCharacterId));
            Assert.AreEqual(0f, manager.GetAudioOutputLevel(VoiceCharacterId));
        }

        [Test]
        public void ConvaiAudioOutput_VoiceLevel_ReadsItsOwnCharactersStreamThroughTheRoom()
        {
            using AudioTrackManager manager = CreateManagerWithVoiceStream(out TestLevelAudioStream stream);
            stream.Level = 0.31f;
            ConvaiAudioOutput output = CreateAudioOutput(VoiceCharacterId, CreateRoomOver(manager));

            Assert.IsTrue(output.IsVoiceLevelAvailable);
            Assert.AreEqual(0.31f, output.VoiceLevel, 1e-6f);

            stream.Available = false;
            Assert.IsFalse(output.IsVoiceLevelAvailable);
            Assert.AreEqual(0f, output.VoiceLevel);
        }

        [Test]
        public void ConvaiAudioOutput_VoiceLevel_OfAnotherCharacter_IsNotThisOnes()
        {
            using AudioTrackManager manager = CreateManagerWithVoiceStream(out TestLevelAudioStream stream);
            stream.Level = 0.31f;
            ConvaiAudioOutput output = CreateAudioOutput("another-character", CreateRoomOver(manager));

            Assert.IsFalse(output.IsVoiceLevelAvailable);
            Assert.AreEqual(0f, output.VoiceLevel);
        }

        [Test]
        public void ConvaiAudioOutput_VoiceLevel_BeforeItHasARoomOrAnId_IsUnavailableAndZero()
        {
            using AudioTrackManager manager = CreateManagerWithVoiceStream(out TestLevelAudioStream stream);
            stream.Level = 0.31f;

            ConvaiAudioOutput withoutRoom = CreateAudioOutput(VoiceCharacterId, null);
            Assert.IsFalse(withoutRoom.IsVoiceLevelAvailable);
            Assert.AreEqual(0f, withoutRoom.VoiceLevel);

            ConvaiAudioOutput withoutId = CreateAudioOutput(string.Empty, CreateRoomOver(manager));
            Assert.IsFalse(withoutId.IsVoiceLevelAvailable);
            Assert.AreEqual(0f, withoutId.VoiceLevel);
        }

        [Test]
        public void ConvaiAudioOutput_VoiceLevel_AfterItsRoomIsDestroyed_IsUnavailableAndZero()
        {
            using AudioTrackManager manager = CreateManagerWithVoiceStream(out TestLevelAudioStream stream);
            stream.Level = 0.31f;
            ConvaiRoomManager room = CreateRoomOver(manager);
            ConvaiAudioOutput output = CreateAudioOutput(VoiceCharacterId, room);
            Assert.IsTrue(output.IsVoiceLevelAvailable);

            // A scene's own manager goes with its scene; a character that outlives it still holds it.
            UnityEngine.Object.DestroyImmediate(room.gameObject);

            Assert.IsFalse(output.IsVoiceLevelAvailable, "a destroyed room plays nothing");
            Assert.AreEqual(0f, output.VoiceLevel);
        }

        [Test]
        public void ConvaiAudioOutput_Volume_AfterItsRoomIsDestroyed_LetsTheStaleRoomGo()
        {
            // The output volume reaches the room through the same lookup as the level.
            using AudioTrackManager manager = CreateManagerWithVoiceStream(out TestLevelAudioStream _);
            ConvaiRoomManager room = CreateRoomOver(manager);
            ConvaiAudioOutput output = CreateAudioOutput(VoiceCharacterId, room);
            typeof(ConvaiAudioOutput).GetProperty(nameof(ConvaiAudioOutput.AudioSource))!
                .SetValue(output, output.GetComponent<AudioSource>());
            output.Volume = 0.8f;
            Assert.AreSame(room, GetOutputField(output, "_roomAudioService"), "a live room is kept");

            UnityEngine.Object.DestroyImmediate(room.gameObject);

            Assert.DoesNotThrow(() => output.Volume = 0.4f);
            Assert.IsNull(GetOutputField(output, "_roomAudioService"), "a destroyed room is not asked again");
            Assert.AreEqual(0.4f, output.AudioSource.volume, 1e-6f, "and the source still takes the volume");
        }

        [Test]
        public void ConvaiAudioOutput_VoiceLevel_AllocatesNothingPerRead()
        {
            using AudioTrackManager manager = CreateManagerWithVoiceStream(out TestLevelAudioStream stream);
            stream.Level = 0.31f;
            ConvaiAudioOutput output = CreateAudioOutput(VoiceCharacterId, CreateRoomOver(manager));
            float sum = 0f;
            for (int i = 0; i < 16; i++) sum += output.IsVoiceLevelAvailable ? output.VoiceLevel : 0f;

            long allocations = AllocationCounter.Measure(() =>
            {
                for (int i = 0; i < 1000; i++) sum += output.IsVoiceLevelAvailable ? output.VoiceLevel : 0f;
            });

            Assert.AreEqual(0L, allocations, "polling the level every frame must not feed the garbage collector");
            Assert.Greater(sum, 0f, "the reads must have reached the stream");
        }

        [Test]
        public void ConvaiRoomManager_VoiceLevel_BeforeARoomExists_IsUnavailableAndZero()
        {
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            IConvaiRoomAudioService room = go.AddComponent<ConvaiRoomManager>();

            Assert.IsFalse(room.IsCharacterAudioLevelAvailable(VoiceCharacterId));
            Assert.AreEqual(0f, room.GetCharacterAudioLevel(VoiceCharacterId));
        }

        [Test]
        public void IsVoicePlaying_FollowsThePlaybackSignal_ThroughTheRoom()
        {
            // Read by a listener that starts after the started event went out (group gaze turned on mid-line).
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStream(out TestPlaybackAudioStream stream);
            ConvaiRoomManager room = CreateRoomOver(manager);
            ConvaiAudioOutput output = CreateAudioOutput(VoiceCharacterId, room);
            ConvaiAudioOutput other = CreateAudioOutput("test-char-2", room);

            Assert.IsTrue(output.IsVoicePlaying, "between started and stopped");
            Assert.IsFalse(other.IsVoicePlaying, "a character with no voice track is not playing");

            stream.RaisePlaybackStopped();
            Assert.IsFalse(output.IsVoicePlaying, "stopped");
            stream.RaisePlaybackStarted();
            Assert.IsTrue(output.IsVoicePlaying, "started again");
        }

        [Test]
        public void IsVoicePlaying_WithoutARoom_IsFalse()
        {
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            ConvaiRoomManager room = go.AddComponent<ConvaiRoomManager>();
            Assert.IsFalse(((IConvaiRoomAudioService)room).IsCharacterAudioPlaying(VoiceCharacterId));
            Assert.IsFalse(CreateAudioOutput(VoiceCharacterId, room).IsVoicePlaying);
        }

        private AudioTrackManager CreateManagerWithVoiceStream(out TestLevelAudioStream stream)
        {
            var created = new TestLevelAudioStream();
            stream = created;
            _audioStreamFactory.StreamFactoryOverride = () => created;
            AudioTrackManager manager = CreateManager();
            CreateAudioSource(VoiceCharacterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(VoiceCharacterId, "Test"));
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", VoiceCharacterId);
            return manager;
        }

        private ConvaiRoomManager CreateRoomOver(AudioTrackManager manager)
        {
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            var room = go.AddComponent<ConvaiRoomManager>();
            SetRoomField(room, "_audioTrackManager", manager);
            return room;
        }

        private ConvaiAudioOutput CreateAudioOutput(string characterId, IConvaiRoomAudioService room)
        {
            var go = new GameObject("Character");
            _createdObjects.Add(go);
            ConvaiCharacter character;
            // Without a ConvaiManager in the scene, OnValidate warns when the character is added.
            using (QuietConsole.HideWarnings()) character = go.AddComponent<ConvaiCharacter>();
            if (!string.IsNullOrEmpty(characterId)) character.Configure(characterId);
            var output = go.AddComponent<ConvaiAudioOutput>();
            // EditMode does not run Awake or OnEnable for these components; wire what they would.
            SetOutputField(output, "_character", character);
            SetOutputField(output, "_roomAudioService", room);
            return output;
        }

        private static object GetOutputField(ConvaiAudioOutput output, string fieldName) =>
            typeof(ConvaiAudioOutput)
                .GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(output);

        private static void SetOutputField(ConvaiAudioOutput output, string fieldName, object value) =>
            typeof(ConvaiAudioOutput)
                .GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(output, value);
    }
}
