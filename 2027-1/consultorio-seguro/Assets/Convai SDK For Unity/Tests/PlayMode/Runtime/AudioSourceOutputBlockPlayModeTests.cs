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
    ///     That the native voice level reads at the output rates and speaker modes Unity can run at, where
    ///     each output block holds a different number of frames and channels.
    /// </summary>
    public class AudioSourceOutputBlockPlayModeTests
    {
        private const float ToneAmplitude = 0.5f;
        private const float ToneLevel = 0.35355f;
        private const float Tolerance = 0.02f;

        private GameObject _listenerObject;
        private GameObject _sourceObject;
        private AudioSource _source;
        private RemoteAudioPlaybackRegistration _registration;
        private AudioConfiguration _configuration;
        private bool _configurationChanged;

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
            _configuration = AudioSettings.GetConfiguration();
            _configurationChanged = false;
        }

        [TearDown]
        public void TearDown()
        {
            DestroyObjects();
            if (_configurationChanged) AudioSettings.Reset(_configuration);
        }

        private float Level() => _registration.ReadOutputLevel();

        [UnityTest]
        public IEnumerator AStreamedVoice_ReadsItsLevel_InOtherSpeakerModes(
            [Values(AudioSpeakerMode.Mono, AudioSpeakerMode.Stereo, AudioSpeakerMode.Mode5point1)]
            AudioSpeakerMode speakerMode)
        {
            yield return UseOutput(AudioSettings.outputSampleRate, speakerMode);
            yield return PlayThrough<ToneFilter>();

            Assert.AreEqual(ToneLevel, Level(), Tolerance);
        }

        [UnityTest]
        [Explicit("Run by hand on an output device that takes 44.1, 48 and 96 kHz; most devices take only their own rate.")]
        [Category("AudioHardware")]
        public IEnumerator AStreamedVoice_ReadsItsLevel_AtOtherOutputRatesAndSpeakerModes(
            [Values(44100, 48000, 96000)] int sampleRate,
            [Values(AudioSpeakerMode.Mono, AudioSpeakerMode.Stereo, AudioSpeakerMode.Mode5point1)]
            AudioSpeakerMode speakerMode)
        {
            yield return UseOutput(sampleRate, speakerMode);
            yield return PlayThrough<ToneFilter>();

            Assert.AreEqual(ToneLevel, Level(), Tolerance);
        }

        [UnityTest]
        public IEnumerator AStreamedVoiceAroundTheListener_ReadsItsLevel_InSurroundModes(
            [Values(AudioSpeakerMode.Quad, AudioSpeakerMode.Mode5point1, AudioSpeakerMode.Mode7point1)]
            AudioSpeakerMode speakerMode)
        {
            // The reading takes the loudest channel. This filter writes the tone to every channel whatever
            // its direction, so each holds it in full; the stream's per-channel gains are covered by
            // LiveKitAudioStreamCarrierPlaybackTests.
            yield return UseOutput(AudioSettings.outputSampleRate, speakerMode);
            yield return PlayThrough<ToneFilter>();
            _source.spatialBlend = 1f;
            _source.rolloffMode = AudioRolloffMode.Logarithmic;
            _source.minDistance = 5f;
            _source.maxDistance = 50f;

            foreach (Vector3 position in new[]
                     {
                         new Vector3(0f, 0f, -3f), new Vector3(3f, 0f, 0f), new Vector3(-2f, 0f, -2f)
                     })
            {
                _sourceObject.transform.position = position;
                yield return new WaitForSecondsRealtime(0.3f);
                Assert.AreEqual(ToneLevel, Level(), Tolerance, $"at {position}");
            }
        }

        /// <summary>
        ///     Switches Unity's audio output. A machine whose device cannot take the rate or the mode gets an
        ///     inconclusive result, not a pass.
        /// </summary>
        private IEnumerator UseOutput(int sampleRate, AudioSpeakerMode speakerMode)
        {
            if (AudioSettings.outputSampleRate != sampleRate || AudioSettings.speakerMode != speakerMode)
            {
                AudioConfiguration configuration = AudioSettings.GetConfiguration();
                configuration.sampleRate = sampleRate;
                configuration.speakerMode = speakerMode;
                _configurationChanged = true;
                bool accepted = AudioSettings.Reset(configuration);
                yield return null;
                if (!accepted || AudioSettings.outputSampleRate != sampleRate || AudioSettings.speakerMode != speakerMode)
                    Assert.Inconclusive(
                        $"This machine's audio output did not take {sampleRate} Hz {speakerMode}: it runs at " +
                        $"{AudioSettings.outputSampleRate} Hz {AudioSettings.speakerMode}.");
            }
        }

        /// <summary>
        ///     Plays a clipless source through <typeparamref name="TFilter" />, then registers the playback as
        ///     the SDK registers one after its stream has started the source, and waits until the level reads:
        ///     the first block of a run takes up to a second.
        /// </summary>
        private IEnumerator PlayThrough<TFilter>() where TFilter : MonoBehaviour
        {
            DestroyObjects();
            _listenerObject = new GameObject("Listener");
            _listenerObject.AddComponent<AudioListener>();
            _sourceObject = new GameObject("Voice");
            _source = _sourceObject.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.spatialBlend = 0f;
            _sourceObject.AddComponent<TFilter>();
            _source.Play();
            _registration = new RemoteAudioPlaybackRegistration(
                "participant-1", "character-1", null, null, _source, new StreamWithNoLevel(), null, null);

            float deadline = Time.realtimeSinceStartup + 5f;
            while (Level() < 0.01f && Time.realtimeSinceStartup < deadline)
                yield return null;
            yield return new WaitForSecondsRealtime(0.3f);
        }

        private void DestroyObjects()
        {
            _registration?.Dispose();
            _registration = null;
            if (_sourceObject != null) Object.Destroy(_sourceObject);
            if (_listenerObject != null) Object.Destroy(_listenerObject);
            _sourceObject = null;
            _listenerObject = null;
        }
    }
}
