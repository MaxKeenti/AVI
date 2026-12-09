using System;
using System.Collections;
using Convai.Runtime.Networking.Media;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Convai.Tests.PlayMode.Runtime
{
    /// <summary>
    ///     What the native voice level reads from a playing <see cref="AudioSource" />, against a tone
    ///     whose level is known: a sine of amplitude 0.5 has a root-mean-square of 0.3536. The voice of
    ///     LiveKit's own stream, which plays a carrier clip, is <c>LiveKitAudioStreamCarrierPlaybackTests</c>'s.
    /// </summary>
    public class AudioSourceOutputLevelPlayModeTests
    {
        private const float ToneAmplitude = 0.5f;
        private const float ToneLevel = 0.35355f;
        private const float Tolerance = 0.02f;
        private const float SettleSeconds = 0.3f;

        private GameObject _listenerObject;
        private GameObject _sourceObject;
        private AudioSource _source;
        private AudioClip _clip;
        private RemoteAudioPlaybackRegistration _registration;
        private float _listenerVolume;

        /// <summary>
        ///     Writes the tone into every channel from a filter, with no clip on the source.
        /// </summary>
        private sealed class ToneFilter : MonoBehaviour
        {
            private int _sampleRate;
            private long _frame;

            private void OnEnable() => _sampleRate = AudioSettings.outputSampleRate;

            private void OnAudioFilterRead(float[] data, int channels)
            {
                for (int i = 0; i < data.Length; i += channels, _frame++)
                {
                    float sample = ToneAmplitude * Mathf.Sin(2f * Mathf.PI * 440f * _frame / _sampleRate);
                    for (int channel = 0; channel < channels; channel++) data[i + channel] = sample;
                }
            }
        }

        /// <summary>A stream that measures nothing itself, as the native one.</summary>
        private sealed class StreamWithNoLevel : IDisposable
        {
            public void Dispose() { }
        }

        [SetUp]
        public void SetUp()
        {
            _listenerVolume = AudioListener.volume;
            _listenerObject = new GameObject("Listener");
            _listenerObject.AddComponent<AudioListener>();
            _sourceObject = new GameObject("Voice");
            _source = _sourceObject.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.spatialBlend = 0f;
        }

        [TearDown]
        public void TearDown()
        {
            AudioListener.volume = _listenerVolume;
            _registration?.Dispose();
            Object.Destroy(_sourceObject);
            Object.Destroy(_listenerObject);
            if (_clip != null) Object.Destroy(_clip);
        }

        private float Level() => _registration.ReadOutputLevel();

        /// <summary>
        ///     Plays the source and then registers the playback, as AudioTrackManager registers it after its
        ///     stream has started the source, and waits for sound: Unity's audio output takes up to a second
        ///     to deliver its first block after the first <c>Play</c> of a run.
        /// </summary>
        private IEnumerator Play()
        {
            _source.Play();
            _registration = new RemoteAudioPlaybackRegistration(
                "participant-1", "character-1", null, null, _source, new StreamWithNoLevel(), null, null);
            float deadline = Time.realtimeSinceStartup + 5f;
            while (Level() < 0.01f && Time.realtimeSinceStartup < deadline)
                yield return null;
            yield return new WaitForSecondsRealtime(SettleSeconds);
        }

        [UnityTest]
        public IEnumerator AStreamedVoice_ReadsItsLevel_AtTheVolumeItPlays()
        {
            _sourceObject.AddComponent<ToneFilter>();
            yield return Play();
            Assert.AreEqual(ToneLevel, Level(), Tolerance, "at full volume");

            _source.volume = 0.5f;
            yield return new WaitForSecondsRealtime(SettleSeconds);
            Assert.AreEqual(ToneLevel * 0.5f, Level(), Tolerance, "at half volume");

            _source.volume = 1f;
            AudioListener.volume = 0.25f;
            yield return new WaitForSecondsRealtime(SettleSeconds);
            Assert.AreEqual(ToneLevel * 0.25f, Level(), Tolerance, "at a quarter of the listener's volume");
        }

        [UnityTest]
        public IEnumerator AMutedVoice_ReadsSilence_AndReadsAgainOnceUnmuted()
        {
            _sourceObject.AddComponent<ToneFilter>();
            yield return Play();
            Assert.AreEqual(ToneLevel, Level(), Tolerance, "before the mute");

            _source.mute = true;
            yield return new WaitForSecondsRealtime(SettleSeconds);
            Assert.AreEqual(0f, Level(), 0.001f, "while muted");

            _source.mute = false;
            yield return new WaitForSecondsRealtime(SettleSeconds);
            Assert.AreEqual(ToneLevel, Level(), Tolerance, "after the mute");
        }

        [UnityTest]
        public IEnumerator AVoiceFurtherThanItsMinimumDistance_ReadsAsFaintAsItSounds()
        {
            _sourceObject.AddComponent<ToneFilter>();
            _source.spatialBlend = 1f;
            _source.rolloffMode = AudioRolloffMode.Logarithmic;
            _source.minDistance = 5f;
            _source.maxDistance = 50f;
            _sourceObject.transform.position = new Vector3(0f, 0f, 3f);
            yield return Play();
            Assert.AreEqual(ToneLevel, Level(), Tolerance, "inside the minimum distance");

            _sourceObject.transform.position = new Vector3(0f, 0f, 40f);
            yield return new WaitForSecondsRealtime(SettleSeconds);
            Assert.AreEqual(ToneLevel * 5f / 40f, Level(), 0.005f, "at 40 m");
        }

        [UnityTest]
        public IEnumerator AStreamedVoiceBesideTheListener_ReadsItsLevel()
        {
            // 3D audio is the component's default, and a character is rarely straight ahead.
            _sourceObject.AddComponent<ToneFilter>();
            _source.spatialBlend = 1f;
            _source.rolloffMode = AudioRolloffMode.Logarithmic;
            _source.minDistance = 5f;
            _source.maxDistance = 50f;
            _sourceObject.transform.position = new Vector3(3f, 0f, 0f);
            yield return Play();
            Assert.AreEqual(ToneLevel, Level(), Tolerance, "to the right");

            _sourceObject.transform.position = new Vector3(-3f, 0f, 0f);
            yield return new WaitForSecondsRealtime(SettleSeconds);
            Assert.AreEqual(ToneLevel, Level(), Tolerance, "to the left");
        }

        [UnityTest]
        public IEnumerator APlaybackWhoseStreamPlaysThroughTheSource_IsMeasuredOnThatSource()
        {
            _sourceObject.AddComponent<ToneFilter>();
            yield return Play();

            Assert.IsTrue(_registration.IsOutputLevelAvailable);
            Assert.AreEqual(ToneLevel, Level(), Tolerance);

            _registration.Dispose();
            Assert.IsFalse(_registration.IsOutputLevelAvailable, "a disposed playback measures nothing");
            Assert.AreEqual(0f, Level());
            yield return null;
            Assert.IsNull(_sourceObject.GetComponent<AudioOutputLevelTap>(), "and leaves no filter on the source");
        }

        [UnityTest]
        public IEnumerator AVoicePannedToOneSide_StillReadsItsLevel()
        {
            // A clip, because Unity pans a clip's signal between the channels; hard right leaves the
            // left channel silent, which a reading of one fixed channel would report as no voice.
            int sampleRate = AudioSettings.outputSampleRate;
            var samples = new float[sampleRate];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = ToneAmplitude * Mathf.Sin(2f * Mathf.PI * 440f * i / sampleRate);
            _clip = AudioClip.Create("Tone", samples.Length, 1, sampleRate, false);
            _clip.SetData(samples, 0);
            _source.clip = _clip;
            _source.loop = true;
            _source.panStereo = 1f;
            yield return Play();

            Assert.AreEqual(ToneLevel, Level(), Tolerance);
        }

        [UnityTest]
        public IEnumerator AStoppedVoice_ReadsSilence()
        {
            _sourceObject.AddComponent<ToneFilter>();
            yield return Play();
            Assert.AreEqual(ToneLevel, Level(), Tolerance, "while playing");

            _source.Stop();
            yield return new WaitForSecondsRealtime(SettleSeconds);
            Assert.AreEqual(0f, Level(), 0.001f, "once stopped");
        }

        [UnityTest]
        public IEnumerator APausedOutput_DoesNotHoldTheLastLevel()
        {
            _sourceObject.AddComponent<ToneFilter>();
            yield return Play();
            Assert.AreEqual(ToneLevel, Level(), Tolerance, "while playing");

            AudioListener.pause = true;
            try
            {
                yield return new WaitForSecondsRealtime(AudioOutputLevelTap.StaleSeconds + SettleSeconds);
                Assert.AreEqual(0f, Level(), 0.001f, "the last word's level must not stand while nothing plays");
            }
            finally
            {
                AudioListener.pause = false;
            }

            yield return new WaitForSecondsRealtime(SettleSeconds);
            Assert.AreEqual(ToneLevel, Level(), Tolerance, "after the pause");
        }
    }
}
