using System.Reflection;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     <see cref="ConvaiAudioOutput.Volume" /> and <see cref="ConvaiAudioOutput.IsMuted" /> set the
    ///     AudioSource's volume and tell the room, which carries it to a voice that plays outside the
    ///     AudioSource (WebGL).
    /// </summary>
    internal sealed class ConvaiAudioOutputVolumeTests
    {
        private GameObject _gameObject;
        private ConvaiAudioOutput _output;
        private MockRoomAudioService _room;

        [SetUp]
        public void SetUp()
        {
            _gameObject = new GameObject("ConvaiAudioOutputVolumeTests");
            // The output requires a ConvaiCharacter, whose OnValidate warns without a ConvaiManager.
            using (QuietConsole.HideWarnings()) _output = _gameObject.AddComponent<ConvaiAudioOutput>();
            // EditMode does not run Awake, which is where the component finds its AudioSource.
            typeof(ConvaiAudioOutput)
                .GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(_output, null);
            _room = new MockRoomAudioService();
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_gameObject);

        [Test]
        public void Volume_SetsTheAudioSourceAndTellsTheRoom()
        {
            InjectRoom();

            _output.Volume = 0.3f;

            Assert.That(_output.AudioSource.volume, Is.EqualTo(0.3f));
            Assert.That(_room.OutputVolumeSyncs, Is.EqualTo(new[] { (_output.AudioSource, 0.3f) }));
        }

        [Test]
        public void IsMuted_IsAVolumeOfZero_AndUnmutingReturnsToTheVolume()
        {
            InjectRoom();
            _output.Volume = 0.3f;

            _output.IsMuted = true;
            Assert.That(_output.AudioSource.volume, Is.EqualTo(0f));
            Assert.That(_output.AudioSource.mute, Is.False, "The AudioSource's mute belongs to the character mute.");
            Assert.That(_output.Volume, Is.EqualTo(0.3f), "Muting keeps the volume to return to.");

            _output.IsMuted = false;
            Assert.That(_output.AudioSource.volume, Is.EqualTo(0.3f));
            Assert.That(_room.OutputVolumeSyncs, Is.EqualTo(new[]
            {
                (_output.AudioSource, 0.3f), (_output.AudioSource, 0f), (_output.AudioSource, 0.3f)
            }));
        }

        [Test]
        public void AVolumeSetWhileMuted_StaysSilentUntilUnmuted()
        {
            InjectRoom();
            _output.IsMuted = true;

            _output.Volume = 0.6f;
            Assert.That(_output.AudioSource.volume, Is.EqualTo(0f));

            _output.IsMuted = false;
            Assert.That(_output.AudioSource.volume, Is.EqualTo(0.6f));
            Assert.That(_room.OutputVolumeSyncs[_room.OutputVolumeSyncs.Count - 1],
                Is.EqualTo((_output.AudioSource, 0.6f)));
        }

        [Test]
        public void Volume_IsClampedBeforeItReachesTheRoom()
        {
            InjectRoom();

            _output.Volume = 4f;
            _output.Volume = -1f;

            Assert.That(_room.OutputVolumeSyncs, Is.EqualTo(new[] { (_output.AudioSource, 1f), (_output.AudioSource, 0f) }));
        }

        [Test]
        public void WithoutARoom_TheAudioSourceStillFollows()
        {
            Assert.DoesNotThrow(() => _output.Volume = 0.4f);
            Assert.That(_output.AudioSource.volume, Is.EqualTo(0.4f));

            Assert.DoesNotThrow(() => _output.IsMuted = true);
            Assert.That(_output.AudioSource.volume, Is.EqualTo(0f));
        }

        private void InjectRoom() =>
            ((IInjectable<IConvaiSceneServices>)_output).InjectDependencies(new ConvaiSceneServices(roomAudio: _room));
    }
}
