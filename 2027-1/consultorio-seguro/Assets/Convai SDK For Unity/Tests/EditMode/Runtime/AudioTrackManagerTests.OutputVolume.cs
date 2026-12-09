using System;
using System.Collections.Generic;
using System.Reflection;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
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
    ///     A character's output volume reaches a stream that plays outside the character's AudioSource,
    ///     as a WebGL stream does, and stays separate from the character's mute.
    /// </summary>
    public partial class AudioTrackManagerTests
    {
        private const string VolumeCharacterId = "test-char-1";

        [Test]
        public void ANewStream_StartsAtItsAudioSourcesVolume()
        {
            TestVolumeAudioStream stream = null;
            _audioStreamFactory.StreamFactoryOverride = () => stream = new TestVolumeAudioStream();
            using AudioTrackManager manager = CreateManager();
            AudioSource source = CreateAudioSource(VolumeCharacterId);
            source.volume = 0.3f;
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(VolumeCharacterId, "Test"));

            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", VolumeCharacterId);

            Assert.That(stream, Is.Not.Null);
            Assert.That(stream.VolumeCommands, Is.EqualTo(new[] { 0.3f }),
                "A volume set before the voice arrived must be the volume it starts at.");
        }

        [Test]
        public void SyncAudioOutputVolume_ReachesAStreamThatPlaysOutsideTheAudioSource()
        {
            using AudioTrackManager manager = CreateManagerWithVolumeStream(out TestVolumeAudioStream stream,
                out AudioSource source);
            Assert.That(stream.VolumeCommands, Is.EqualTo(new[] { 1f }));

            source.volume = 0.3f;
            manager.SyncAudioOutputVolume(source);
            Assert.That(stream.VolumeCommands, Is.EqualTo(new[] { 1f, 0.3f }));

            source.volume = 0f;
            manager.SyncAudioOutputVolume(source);
            Assert.That(stream.VolumeCommands, Is.EqualTo(new[] { 1f, 0.3f, 0f }));
        }

        [Test]
        public void SyncAudioOutputVolume_ReachesOnlyTheStreamsOfThatAudioSource()
        {
            var streams = new List<TestVolumeAudioStream>();
            _audioStreamFactory.StreamFactoryOverride = () =>
            {
                var stream = new TestVolumeAudioStream();
                streams.Add(stream);
                return stream;
            };
            using AudioTrackManager manager = CreateManager();
            AudioSource first = RegisterCharacterWithAudio(manager, "test-char-1", "participant-1");
            RegisterCharacterWithAudio(manager, "test-char-2", "participant-2");
            Assert.That(streams.Count, Is.EqualTo(2));

            first.volume = 0.5f;
            manager.SyncAudioOutputVolume(first);

            Assert.That(streams[0].VolumeCommands, Is.EqualTo(new[] { 1f, 0.5f }));
            Assert.That(streams[1].VolumeCommands, Is.EqualTo(new[] { 1f }),
                "Another character's voice must keep its own volume.");
        }

        [Test]
        public void TheVolumeAndTheCharacterMute_DoNotOverwriteEachOther()
        {
            using AudioTrackManager manager = CreateManagerWithVolumeStream(out TestVolumeAudioStream stream,
                out AudioSource source);

            // ConvaiAudioOutput.IsMuted is a volume of 0; a character mute is the stream's mute.
            source.volume = 0f;
            manager.SyncAudioOutputVolume(source);
            Assert.IsTrue(manager.SetCharacterAudioMuted(VolumeCharacterId, true));
            Assert.IsTrue(manager.SetCharacterAudioMuted(VolumeCharacterId, false));

            Assert.That(stream.VolumeCommands, Is.EqualTo(new[] { 1f, 0f }),
                "Lifting the character mute must not bring back a voice its output has silenced.");
            Assert.That(stream.MuteCommands, Is.EqualTo(new[] { false, true, false }));

            Assert.IsTrue(manager.SetCharacterAudioMuted(VolumeCharacterId, true));
            source.volume = 1f;
            manager.SyncAudioOutputVolume(source);
            Assert.That(stream.MuteCommands, Is.EqualTo(new[] { false, true, false, true }),
                "Raising the volume must not lift a character mute.");
        }

        [Test]
        public void SyncAudioOutputVolume_SendsNothingToAStreamThatPlaysThroughTheAudioSource()
        {
            // A native stream: it can be muted and ducked, and takes its volume from the AudioSource.
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStream(
                out TestPlaybackAudioStream stream);
            AudioSource source = _audioSources["test-char-1"];
            Assert.That(stream, Is.Not.InstanceOf<IPlaybackVolumeControl>());

            source.volume = 0.3f;
            manager.SyncAudioOutputVolume(source);
            manager.SyncAudioOutputVolume(null);

            Assert.That(stream.MuteCommands, Is.EqualTo(new[] { false }), "The volume must not arrive as a mute.");
            Assert.That(source.volume, Is.EqualTo(0.3f), "The AudioSource is the native volume and is not rewritten.");
            Assert.That(source.mute, Is.False);
        }

        [Test]
        public void SyncAudioOutputVolume_AfterDispose_SendsNothing()
        {
            AudioTrackManager manager = CreateManagerWithVolumeStream(out TestVolumeAudioStream stream,
                out AudioSource source);
            manager.Dispose();
            int commands = stream.VolumeCommands.Count;

            Assert.DoesNotThrow(() => manager.SyncAudioOutputVolume(source));
            Assert.That(stream.VolumeCommands.Count, Is.EqualTo(commands));
        }

        [Test]
        public void ConvaiAudioOutput_ReachesItsVoicesStream_ThroughTheRoomManager()
        {
            // The whole chain a WebGL player uses: component, room manager, track manager, stream.
            TestVolumeAudioStream stream = null;
            _audioStreamFactory.StreamFactoryOverride = () => stream = new TestVolumeAudioStream();
            using AudioTrackManager manager = CreateManager();

            var characterObject = new GameObject("VolumeCharacter");
            _createdObjects.Add(characterObject);
            ConvaiAudioOutput output;
            // The output requires a ConvaiCharacter, whose OnValidate warns without a ConvaiManager.
            using (QuietConsole.HideWarnings()) output = characterObject.AddComponent<ConvaiAudioOutput>();
            // EditMode does not run Awake, which is where the component finds its AudioSource.
            typeof(ConvaiAudioOutput).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(output, null);
            _audioSources[VolumeCharacterId] = output.AudioSource;
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(VolumeCharacterId, "Test"));
            manager.HandleRemoteAudioTrackSubscribed(null, "participant-1", VolumeCharacterId);

            var roomObject = new GameObject("RoomManager");
            _createdObjects.Add(roomObject);
            ConvaiRoomManager room = roomObject.AddComponent<ConvaiRoomManager>();
            SetRoomField(room, "_audioTrackManager", manager);
            ((IInjectable<IConvaiSceneServices>)output).InjectDependencies(new ConvaiSceneServices(roomAudio: room));

            output.Volume = 0.3f;
            output.IsMuted = true;
            output.IsMuted = false;

            Assert.That(stream, Is.Not.Null);
            Assert.That(stream.VolumeCommands, Is.EqualTo(new[] { 1f, 0.3f, 0f, 0.3f }));
            Assert.That(stream.MuteCommands, Is.EqualTo(new[] { false }), "IsMuted is not the character mute.");
        }

        private AudioTrackManager CreateManagerWithVolumeStream(out TestVolumeAudioStream stream,
            out AudioSource source)
        {
            TestVolumeAudioStream created = null;
            _audioStreamFactory.StreamFactoryOverride = () => created = new TestVolumeAudioStream();
            AudioTrackManager manager = CreateManager();
            source = RegisterCharacterWithAudio(manager, VolumeCharacterId, "participant-1");
            stream = created;
            Assert.That(stream, Is.Not.Null);
            return manager;
        }

        private AudioSource RegisterCharacterWithAudio(AudioTrackManager manager, string characterId,
            string participantSid)
        {
            AudioSource source = CreateAudioSource(characterId);
            _agentRegistry.RegisterCharacter(new TestCharacterAgent(characterId, characterId));
            manager.HandleRemoteAudioTrackSubscribed(null, participantSid, characterId);
            return source;
        }

        private sealed class TestVolumeAudioStream : IDisposable, IPlaybackMuteControl, IPlaybackVolumeControl
        {
            public List<bool> MuteCommands { get; } = new();
            public List<float> VolumeCommands { get; } = new();

            public void SetPlaybackMuted(bool muted) => MuteCommands.Add(muted);

            public void SetPlaybackVolume(float volume) => VolumeCommands.Add(volume);

            public void Dispose() { }
        }
    }
}
