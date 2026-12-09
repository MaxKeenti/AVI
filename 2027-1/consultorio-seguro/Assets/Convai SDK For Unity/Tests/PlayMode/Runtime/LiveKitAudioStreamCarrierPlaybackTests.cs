#if !UNITY_WEBGL || UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Threading;
using Convai.Runtime.Networking.Media;
using Convai.Shared.Compatibility;
using LiveKit;
using LiveKit.Internal.FFI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Convai.Tests.PlayMode.Runtime
{
    /// <summary>
    ///     Queued PCM passes through LiveKit's real AudioProbe callback and Unity's source and listener.
    ///     This covers gain stages that direct callback tests cannot observe, without a room or native stream.
    ///     Ignored without an active Unity audio device. This is not a WebGL or spatializer-plugin qualification.
    /// </summary>
    public sealed class LiveKitAudioStreamCarrierPlaybackTests
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly List<(AudioSource Source, float Volume)> _otherSources = new();
        private readonly List<AudioListener> _otherListeners = new();
        private GameObject _host;
        private GameObject _listenerHost;
        private AudioClip _carrier;
        private AudioSource _source;
        private Component _probe;
        private EventInfo _readEvent;
        private Delegate _callback;
        private QueuedVoice _voice;
        private RemoteAudioPlaybackRegistration _registration;
        private bool _replacesProbe;
        private AudioConfiguration _oldConfiguration;
        private bool _configurationChanged;
        private float _oldVolume;
        private bool _oldPause;
#if UNITY_EDITOR
        private bool _oldEditorAudioMute;
#endif
        private readonly float[] _output = new float[1024];

        [SetUp]
        public void SetUp()
        {
            _oldConfiguration = AudioSettings.GetConfiguration();
            _configurationChanged = false;
            _oldVolume = AudioListener.volume;
            _oldPause = AudioListener.pause;
#if UNITY_EDITOR
            _oldEditorAudioMute = UnityEditor.EditorUtility.audioMasterMute;
#endif
            foreach (AudioSource source in ConvaiObjectFind.All<AudioSource>(FindObjectsInactive.Exclude))
            {
                _otherSources.Add((source, source.volume));
                source.volume = 0f;
            }
            foreach (AudioListener listener in ConvaiObjectFind.All<AudioListener>(FindObjectsInactive.Exclude))
                if (listener.enabled)
                {
                    _otherListeners.Add(listener);
                    listener.enabled = false;
                }
            AudioListener.volume = 1f;
            AudioListener.pause = false;
            _host = new GameObject("LiveKit carrier playback test");
            _listenerHost = new GameObject("LiveKit carrier test listener");
            _listenerHost.AddComponent<AudioListener>();
            _source = _host.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.loop = true;
            _source.dopplerLevel = 0f;
            _source.spatialize = false;
            _source.minDistance = 10f;
            _source.maxDistance = 20f;
            _carrier = AudioClip.Create("Carrier test", 4096, 1, 48000, false);
            var samples = new float[4096];
            Array.Fill(samples, 1f);
            _carrier.SetData(samples, 0);
            _source.clip = _carrier;

            // AudioProbe is internal to the fork. Bind its event without adding test-only vendor visibility.
            Type probeType = typeof(AudioStream).Assembly.GetType("LiveKit.AudioProbe", true);
            _probe = _host.AddComponent(probeType);
            probeType.GetMethod("TrackSourceGain", PrivateInstance).Invoke(_probe, new object[] { _source });
            _voice = new QueuedVoice(_probe, _source);
            _readEvent = probeType.GetEvent("AudioRead");
            _callback = Delegate.CreateDelegate(_readEvent.EventHandlerType, _voice,
                typeof(QueuedVoice).GetMethod(nameof(QueuedVoice.OnAudioRead)));
            _readEvent.AddEventHandler(_probe, _callback);
            AudioListener.GetOutputData(_output, 0); // Start Unity's output history before playback.
#if UNITY_EDITOR
            UnityEditor.EditorUtility.audioMasterMute = false;
#endif
        }

        [TearDown]
        public void TearDown()
        {
#if UNITY_EDITOR
            UnityEditor.EditorUtility.audioMasterMute = _oldEditorAudioMute;
#endif
            if (_replacesProbe) AudioSettings.OnAudioConfigurationChanged -= ReplaceProbeAsTheStreamDoes;
            _replacesProbe = false;
            if (_source != null) _source.Stop();
            _registration?.Dispose();
            _registration = null;
            if (_probe != null && _callback != null) _readEvent.RemoveEventHandler(_probe, _callback);
            _voice?.Dispose();
            if (_host != null) Object.DestroyImmediate(_host);
            if (_listenerHost != null) Object.DestroyImmediate(_listenerHost);
            if (_carrier != null) Object.DestroyImmediate(_carrier);
            foreach (var other in _otherSources)
                if (other.Source != null) other.Source.volume = other.Volume;
            foreach (AudioListener listener in _otherListeners)
                if (listener != null) listener.enabled = true;
            _otherSources.Clear();
            _otherListeners.Clear();
            AudioListener.volume = _oldVolume;
            AudioListener.pause = _oldPause;
            if (_configurationChanged) AudioSettings.Reset(_oldConfiguration);
        }

        [UnityTest]
        public IEnumerator TwoDimensionalVoice_ObeysSourceVolumeAndMute() => CheckVolumeAndMute(0f);

        [UnityTest]
        public IEnumerator ThreeDimensionalVoice_ObeysSourceVolumeAndMute() => CheckVolumeAndMute(1f);

        [UnityTest]
        public IEnumerator ThreeDimensionalVoice_ItsLevelIsWhatTheListenerHears()
        {
            yield return WaitForAudioDevice();
            _source.spatialBlend = 1f;
            _host.transform.position = new Vector3(3f, 0f, 4f);
            _source.Play();
            RemoteAudioPlaybackRegistration registration = RegisterPlayback();

            yield return CompareLevel(registration, "near, to the right");

            _source.volume = 0.5f;
            yield return CompareLevel(registration, "at half volume");

            _source.volume = 1f;
            AudioListener.volume = 0.25f;
            yield return CompareLevel(registration, "at a quarter of the listener's volume");

            AudioListener.volume = 1f;
            // Twice the minimum distance: the logarithmic rolloff halves the voice.
            _host.transform.position = new Vector3(0f, 0f, 20f);
            yield return CompareLevel(registration, "at 20 m");
            Assert.That(_voice.Failure, Is.Null);
        }

        [UnityTest]
        [Explicit("Run by hand on a surround output device; a stereo device mixes every mode down to two channels.")]
        [Category("AudioHardware")]
        public IEnumerator ThreeDimensionalVoiceBehindTheListener_ItsLevelIsItsLoudestChannel_InSurround(
            [Values(AudioSpeakerMode.Quad, AudioSpeakerMode.Mode5point1, AudioSpeakerMode.Mode7point1)]
            AudioSpeakerMode speakerMode)
        {
            // The stream writes the voice at the carrier's gain on each channel, so a voice behind the
            // listener is in the rear channels and the front pair holds little of it.
            yield return UseSpeakerMode(speakerMode);
            yield return WaitForAudioDevice();
            _source.spatialBlend = 1f;
            _host.transform.position = new Vector3(2f, 0f, -4f);
            _source.Play();
            RemoteAudioPlaybackRegistration registration = RegisterPlayback();
            var recorder = _host.AddComponent<ChannelRecorder>(); // Behind the tap: both see the same blocks.
            yield return MeasureOutput(_ => { }); // The voice primes and ramps up.

            registration.ReadOutputLevel(); // A meter polls every frame; this is not its first read.
            recorder.Restart();
            yield return new WaitForSecondsRealtime(0.3f);
            float level = registration.ReadOutputLevel();
            float[] channels = recorder.Rms();

            if (channels.Length <= 2)
                Assert.Inconclusive(
                    $"Unity mixes {speakerMode} at this machine's device's {channels.Length} channels, so no " +
                    "channel is behind the listener here; it needs a surround output device.");
            float loudest = 0f;
            foreach (float channel in channels) loudest = Math.Max(loudest, channel);
            Assert.That(loudest, Is.GreaterThan(0.01f), "the voice must play");
            Assert.That(Math.Max(channels[0], channels[1]), Is.LessThan(loudest * 0.5f),
                $"the voice must be mostly behind the listener: {string.Join(", ", channels)}");
            Assert.That(level, Is.EqualTo(loudest).Within(loudest * 0.1f),
                $"behind and to the right, {speakerMode}: channels {string.Join(", ", channels)}");
            Assert.That(_voice.Failure, Is.Null);
        }

        /// <summary>
        ///     Switches Unity's output to <paramref name="speakerMode" /> before anything plays. A machine
        ///     whose device cannot take it gets an inconclusive result, not a pass.
        /// </summary>
        private IEnumerator UseSpeakerMode(AudioSpeakerMode speakerMode)
        {
            if (AudioSettings.speakerMode == speakerMode) yield break;

            AudioConfiguration configuration = AudioSettings.GetConfiguration();
            configuration.speakerMode = speakerMode;
            _configurationChanged = true;
            bool accepted = AudioSettings.Reset(configuration);
            yield return null;
            if (!accepted || AudioSettings.speakerMode != speakerMode)
                Assert.Inconclusive(
                    $"This machine's audio output did not take {speakerMode}: it runs {AudioSettings.speakerMode}.");
        }

        [UnityTest]
        public IEnumerator TwoDimensionalVoice_ItsLevelFallsToSilenceBetweenWords() => CheckSilenceBetweenWords(0f);

        [UnityTest]
        public IEnumerator ThreeDimensionalVoice_ItsLevelFallsToSilenceBetweenWords() => CheckSilenceBetweenWords(1f);

        [UnityTest]
        public IEnumerator ThreeDimensionalVoice_ItsLevelFallsToSilenceBetweenWords_AfterTheAudioOutputIsReset()
        {
            // The stream replaces its probe with one added last when the configuration changes; the
            // registration is made later, as AudioTrackManager makes it, so its tap must move behind it.
            AudioSettings.OnAudioConfigurationChanged += ReplaceProbeAsTheStreamDoes;
            _replacesProbe = true;
            yield return WaitForAudioDevice();
            _source.spatialBlend = 1f;
            _host.transform.position = new Vector3(3f, 0f, 4f);
            _source.Play();
            RemoteAudioPlaybackRegistration registration = RegisterPlayback();
            yield return MeasureOutput(_ => { });
            Component probeBefore = _probe;

            Assert.That(AudioSettings.Reset(AudioSettings.GetConfiguration()), Is.True, "the output must take its own configuration");
            yield return WaitForAudioDevice();
            Assert.That(_probe, Is.Not.SameAs(probeBefore), "the reset must have replaced the stream's probe");
            yield return MeasureOutput(_ => { }); // The voice primes and ramps up again after the rebuild.

            yield return CheckSilenceBetweenWords(registration);
        }

        [UnityTest]
        public IEnumerator MicrophoneCapture_PreservesCaptureStateAcrossAudioOutputResets()
        {
            if (!UnityEngine.Application.HasUserAuthorization(UserAuthorization.Microphone) || Microphone.devices.Length == 0)
                Assert.Ignore("This check requires an already-authorized microphone; it never requests permission.");
            yield return WaitForAudioDevice();
            string device = Microphone.devices[0];
            var microphoneHost = new GameObject("Microphone reset test");
            MicrophoneSource microphone = null;
            int callbacks = 0;
            int published = 0;
            try
            {
                microphone = new MicrophoneSource(device, microphoneHost);
                microphone.SetMute(true);
                // Count callbacks only. Do not retain microphone samples or publish them.
                microphone.AudioRead += (data, channels, rate) => Interlocked.Increment(ref callbacks);
                microphone.ProcessedAudioRead += (data, channels, rate) => Interlocked.Increment(ref published);
                microphone.Start();
                yield return WaitForCaptureAfter(0);

                _configurationChanged = true;
                int beforeReset = Volatile.Read(ref callbacks);
                Assert.That(AudioSettings.Reset(AudioSettings.GetConfiguration()), Is.True);
                yield return WaitForCaptureAfter(beforeReset);
                AudioSource captureSource = microphoneHost.GetComponent<AudioSource>();
                Assert.That(captureSource.isPlaying, Is.True);
                Assert.That(captureSource.clip.samples, Is.GreaterThan(0));
                Assert.That(Microphone.IsRecording(device), Is.True);
                Assert.That(microphone.Muted, Is.True, "An output reset must preserve the microphone's mute state.");
                Assert.That(Volatile.Read(ref published), Is.Zero);

                var pause = (Action<bool>)Delegate.CreateDelegate(typeof(Action<bool>), microphone,
                    typeof(MicrophoneSource).GetMethod("OnApplicationPause", PrivateInstance));
                pause(true);
                Assert.That(AudioSettings.Reset(AudioSettings.GetConfiguration()), Is.True);
                yield return new WaitForSecondsRealtime(0.3f);
                Assert.That(Microphone.IsRecording(device), Is.False, "An output reset must not resume a paused microphone.");
                int beforeResume = Volatile.Read(ref callbacks);
                pause(false);
                yield return WaitForCaptureAfter(beforeResume);

                microphone.Stop();
                Assert.That(AudioSettings.Reset(AudioSettings.GetConfiguration()), Is.True);
                yield return new WaitForSecondsRealtime(0.3f);
                Assert.That(Microphone.IsRecording(device), Is.False, "An output reset must not restart a stopped microphone.");
                Assert.That(Volatile.Read(ref published), Is.Zero);
            }
            finally
            {
                microphone?.Dispose();
                Object.DestroyImmediate(microphoneHost);
            }

            IEnumerator WaitForCaptureAfter(int previous)
            {
                double deadline = Time.realtimeSinceStartupAsDouble + 5;
                while (Volatile.Read(ref callbacks) < previous + 10 && Time.realtimeSinceStartupAsDouble < deadline)
                    yield return null;
                Assert.That(Volatile.Read(ref callbacks), Is.GreaterThanOrEqualTo(previous + 10),
                    "An active microphone must deliver new callbacks after the output device resets.");
            }
        }

        [UnityTest]
        public IEnumerator MicrophoneCapture_RestartsIfASecondResetInvalidatesItsStartingClip()
        {
            if (!UnityEngine.Application.HasUserAuthorization(UserAuthorization.Microphone) || Microphone.devices.Length == 0)
                Assert.Ignore("This check requires an already-authorized microphone; it never requests permission.");
            yield return WaitForAudioDevice();
            var microphoneHost = new GameObject("Microphone rapid reset test");
            MicrophoneSource microphone = null;
            int callbacks = 0;
            try
            {
                microphone = new MicrophoneSource(Microphone.devices[0], microphoneHost);
                microphone.SetMute(true);
                microphone.AudioRead += (data, channels, rate) => Interlocked.Increment(ref callbacks);
                microphone.Start();
                double deadline = Time.realtimeSinceStartupAsDouble + 5;
                while (Volatile.Read(ref callbacks) < 10 && Time.realtimeSinceStartupAsDouble < deadline)
                    yield return null;
                Assert.That(Volatile.Read(ref callbacks), Is.GreaterThanOrEqualTo(10));

                AudioSource original = microphoneHost.GetComponent<AudioSource>();
                _configurationChanged = true;
                Assert.That(AudioSettings.Reset(AudioSettings.GetConfiguration()), Is.True);
                AudioSource starting = null;
                deadline = Time.realtimeSinceStartupAsDouble + 2;
                while (Time.realtimeSinceStartupAsDouble < deadline)
                {
                    starting = microphoneHost.GetComponent<AudioSource>();
                    if (starting != null && !ReferenceEquals(starting, original) &&
                        starting.clip != null && starting.clip.samples > 0 && !starting.isPlaying) break;
                    yield return null;
                }
                Assert.That(starting != null && !ReferenceEquals(starting, original) &&
                    starting.clip != null && starting.clip.samples > 0 && !starting.isPlaying, Is.True,
                    "The second reset must occur while the replacement microphone is waiting for its first samples.");
                int beforeReset = Volatile.Read(ref callbacks);
                Assert.That(AudioSettings.Reset(AudioSettings.GetConfiguration()), Is.True);
                deadline = Time.realtimeSinceStartupAsDouble + 5;
                while (Volatile.Read(ref callbacks) < beforeReset + 10 && Time.realtimeSinceStartupAsDouble < deadline)
                    yield return null;
                Assert.That(Volatile.Read(ref callbacks), Is.GreaterThanOrEqualTo(beforeReset + 10),
                    "A clip invalidated during startup must be replaced instead of leaving microphone capture silent.");
                Assert.That(microphone.Muted, Is.True);
            }
            finally
            {
                microphone?.Dispose();
                Object.DestroyImmediate(microphoneHost);
            }
        }

        [UnityTest]
        public IEnumerator LostRenderCallback_ResumesQueuedVoiceWithoutResettingTheAudioDevice()
        {
            yield return WaitForAudioDevice();
            _source.Play();
            yield return MeasureOutput(_ => { });
            _voice.StartIndependentProduction();
            _voice.ResetAudioOutput();
            yield return MeasureOutput(_ => { });
            Component originalProbe = _voice.Probe;
            _voice.LoseRenderCallback();
            AudioStreamPlaybackSnapshot before = _voice.Snapshot;

            Level silent = default;
            yield return MeasureOutput(value => silent = value);
            Assert.That(_source.isPlaying, Is.True,
                $"The carrier must keep playing during the reproduced stall. clip={_source.clip}, " +
                $"samples={_source.clip?.samples}, frequency={_source.clip?.frequency}, load={_source.clip?.loadState}");
            Assert.That(_voice.Snapshot.ReceivedFrames, Is.GreaterThan(before.ReceivedFrames));
            Assert.That(_voice.Snapshot.RenderedFrames, Is.EqualTo(before.RenderedFrames),
                "Incoming PCM must accumulate while the render callback is missing.");
            Assert.That(silent.Loudest, Is.LessThan(0.001f));

            double deadline = Time.realtimeSinceStartupAsDouble + 3;
            while (_voice.Snapshot.RenderedFrames == before.RenderedFrames &&
                   Time.realtimeSinceStartupAsDouble < deadline)
                yield return null;

            Assert.That(_voice.Snapshot.RenderedFrames, Is.GreaterThan(before.RenderedFrames),
                "A playing source with queued PCM must recover a lost render callback.");
            Assert.That(_voice.Probe, Is.Not.SameAs(originalProbe));
            Level heard = default;
            yield return MeasureOutput(value => heard = value);
            Assert.That(heard.Loudest, Is.GreaterThan(0.01f), "Recovery must restore actual listener output.");
            Assert.That(_voice.Failure, Is.Null);
        }

        [UnityTest]
        public IEnumerator LostRenderCallback_ItsLevelStillFollowsTheVoiceAfterTheRebuild()
        {
            yield return WaitForAudioDevice();
            _source.Play();
            yield return MeasureOutput(_ => { });
            _voice.StartIndependentProduction();
            _voice.ResetAudioOutput();
            yield return MeasureOutput(_ => { });
            // Registered behind the stream's filter, as AudioTrackManager registers a native playback.
            _registration = new RemoteAudioPlaybackRegistration(
                "participant-1", "character-1", null, null, _source, new StreamThatRebuilds(_voice), null, null);
            yield return CompareLevel(_registration, "before the stall");

            Component originalProbe = _voice.Probe;
            int rebuilds = 0;
            _voice.FilterRebuilt += () => rebuilds++;
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Rebuilding its audio filter once"));
            _voice.LoseRenderCallback();
            double deadline = Time.realtimeSinceStartupAsDouble + 3;
            while (_voice.Probe == originalProbe && Time.realtimeSinceStartupAsDouble < deadline)
                yield return null;
            Assert.That(_voice.Probe, Is.Not.SameAs(originalProbe), "the stalled stream must rebuild its filter");
            Assert.That(rebuilds, Is.EqualTo(1), "and must say so once");

            // The rebuild added the stream's new filter last. A tap left in front of it measures the
            // carrier: the same level in speech and in silence.
            yield return MeasureOutput(_ => { }); // The voice primes again.
            yield return CompareLevel(_registration, "after the rebuild");
            _voice.Silent = true;
            Level pause = default;
            yield return MeasureOutput(value => pause = value);
            Assert.That(pause.Loudest, Is.LessThan(0.001f), "the listener hears silence");
            Assert.That(_registration.ReadOutputLevel(), Is.LessThan(0.01f), "between words, after the rebuild");
            Assert.That(_voice.Failure, Is.Null);
        }

        [UnityTest]
        public IEnumerator LostRenderCallback_DoesNotCountTimeNobodyWatched()
        {
            yield return WaitForAudioDevice();
            _source.Play();
            yield return MeasureOutput(_ => { });
            _voice.StartIndependentProduction();
            _voice.ResetAudioOutput();
            yield return MeasureOutput(_ => { });
            Component originalProbe = _voice.Probe;
            _voice.LoseRenderCallback();
            // Wait for the stall the check acts on: nothing rendered, and a tenth of a second received
            // since, which is more than the stream needs queued to play. Rewinding earlier proves
            // nothing, because the check would start its window again for its own reasons. (The
            // snapshot's buffered count is only refreshed by a render, so it cannot be the test.)
            double stalledBy = Time.realtimeSinceStartupAsDouble + 2;
            long rendered = -1;
            long receivedAtStall = 0;
            AudioStreamPlaybackSnapshot stalled;
            do
            {
                stalled = _voice.Snapshot;
                if (stalled.RenderedFrames != rendered)
                {
                    rendered = stalled.RenderedFrames;
                    receivedAtStall = stalled.ReceivedFrames;
                }

                yield return null;
                stalled = _voice.Snapshot;
            } while ((stalled.RenderedFrames != rendered ||
                      stalled.ReceivedFrames - receivedAtStall < stalled.SampleRate / 10) &&
                     Time.realtimeSinceStartupAsDouble < stalledBy);
            Assert.That(stalled.RenderedFrames, Is.EqualTo(rendered), "the stall must be in place");
            Assert.That(stalled.ReceivedFrames - receivedAtStall, Is.GreaterThanOrEqualTo(stalled.SampleRate / 10),
                "audio must have queued up behind the stall");
            yield return null; // The health check has now seen the last block that rendered.

            // As after an Editor pause or with the probe inactive: no check ran for two seconds.
            _voice.RewindHealthChecks(2d);
            yield return null;
            yield return null;
            Assert.That(_voice.Probe, Is.SameAs(originalProbe),
                "Two seconds nobody watched are not a stall: the window starts again.");

            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Rebuilding its audio filter once"));
            double deadline = Time.realtimeSinceStartupAsDouble + 3;
            while (_voice.Probe == originalProbe && Time.realtimeSinceStartupAsDouble < deadline)
                yield return null;
            Assert.That(_voice.Probe, Is.Not.SameAs(originalProbe),
                "A stream watched for a full second without rendering is still rebuilt.");
            Assert.That(_voice.Failure, Is.Null);
        }

        [UnityTest]
        public IEnumerator LostRenderCallback_DoesNotRestartIntentionallySilentSources()
        {
            yield return WaitForAudioDevice();
            _source.Play();
            yield return MeasureOutput(_ => { });
            _voice.StartIndependentProduction();
            AudioClip silence = AudioClip.Create("Bypassed carrier silence", 4096, 1, 48000, false);
            try
            {
                foreach (string mode in new[] { "listener pause", "bypass", "mute", "source pause" })
                {
                    _voice.ResetAudioOutput();
                    yield return MeasureOutput(_ => { });
                    Component originalProbe = _voice.Probe;
                    _voice.LoseRenderCallback();
                    long rendered = _voice.Snapshot.RenderedFrames;
                    if (mode == "listener pause") AudioListener.pause = true;
                    else if (mode == "bypass")
                    {
                        _source.clip = silence; // A bypassed filter must not send the constant carrier to the device.
                        _source.Play();
                        _source.bypassEffects = true;
                    }
                    else if (mode == "mute") _source.mute = true;
                    else _source.Pause();

                    yield return new WaitForSecondsRealtime(1.3f);
                    Assert.That(_voice.Probe, Is.SameAs(originalProbe), mode + " must not rebuild the source.");
                    Assert.That(_voice.Snapshot.RenderedFrames, Is.EqualTo(rendered));

                    AudioListener.pause = false;
                    _source.bypassEffects = false;
                    _source.mute = false;
                    if (mode == "source pause") _source.UnPause();
                    yield return WaitForRecoveredOutput(rendered);
                }
            }
            finally
            {
                AudioListener.pause = false;
                _source.bypassEffects = false;
                _source.mute = false;
                Object.DestroyImmediate(silence);
            }
        }

        [UnityTest]
        public IEnumerator LostRenderCallback_DoesNotRebuildWhileAnAudioCallbackIsInFlight()
        {
            yield return WaitForAudioDevice();
            _source.Play();
            yield return MeasureOutput(_ => { });
            _voice.StartIndependentProduction();
            _voice.ResetAudioOutput();
            yield return MeasureOutput(_ => { });
            Component originalProbe = _voice.Probe;
            _voice.LoseRenderCallback();
            long rendered = _voice.Snapshot.RenderedFrames;
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            _voice.AddAudioCallback((data, channels, rate) =>
            {
                entered.Set();
                release.Wait(5000); // Bounded even if the test runner fails before cleanup.
                Array.Clear(data, 0, data.Length);
            });
            try
            {
                double deadline = Time.realtimeSinceStartupAsDouble + 2;
                while (!entered.IsSet && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
                Assert.That(entered.IsSet, Is.True, "The real Unity audio callback must be in flight.");
                yield return new WaitForSecondsRealtime(1.3f);
                Assert.That(_voice.Probe, Is.SameAs(originalProbe), "An in-flight callback must prevent a graph rebuild.");
                Assert.That(_voice.Snapshot.RenderedFrames, Is.EqualTo(rendered));
            }
            finally { release.Set(); }
            yield return WaitForRecoveredOutput(rendered);
        }

        [UnityTest]
        public IEnumerator LostRenderCallback_DoesNotRebuildAVirtualVoice()
        {
            yield return WaitForAudioDevice();
            _source.Play();
            yield return MeasureOutput(_ => { });
            _voice.StartIndependentProduction();
            AudioConfiguration configuration = AudioSettings.GetConfiguration();
            configuration.numRealVoices = 1;
            _configurationChanged = true;
            Assert.That(AudioSettings.Reset(configuration), Is.True);
            yield return WaitForAudioDevice();
            Assert.That(AudioSettings.GetConfiguration().numRealVoices, Is.EqualTo(1),
                "The device must apply the one-real-voice limit before testing virtualization.");
            _voice.ResetAudioOutput();
            yield return MeasureOutput(_ => { });
            var blockerHost = new GameObject("Higher-priority real voice");
            AudioSource blocker = blockerHost.AddComponent<AudioSource>();
            AudioClip blockerClip = AudioClip.Create("Higher-priority tone", 4800, 1, 48000, false);
            var tone = new float[4800];
            for (int index = 0; index < tone.Length; index++)
                tone[index] = 0.25f * Mathf.Sin(2f * Mathf.PI * 440f * index / 48000f);
            blockerClip.SetData(tone, 0);
            blocker.clip = blockerClip;
            blocker.loop = true;
            blocker.priority = 0;
            blocker.volume = 1f;
            _source.priority = 256;
            try
            {
                blocker.Play();
                double deadline = Time.realtimeSinceStartupAsDouble + 2;
                while (!_source.isVirtual && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
                Assert.That(_source.isVirtual, Is.True, "The higher-priority source must occupy the only real voice.");
                Component originalProbe = _voice.Probe;
                _voice.LoseRenderCallback();
                long rendered = _voice.Snapshot.RenderedFrames;
                long received = _voice.Snapshot.ReceivedFrames;
                yield return new WaitForSecondsRealtime(1.3f);
                Assert.That(_source.isVirtual, Is.True);
                Assert.That(_voice.Snapshot.ReceivedFrames, Is.GreaterThan(received));
                Assert.That(_voice.Probe, Is.SameAs(originalProbe), "Virtualization must not rebuild the source.");
                Assert.That(_voice.Snapshot.RenderedFrames, Is.EqualTo(rendered));
            }
            finally
            {
                Object.DestroyImmediate(blockerHost);
                Object.DestroyImmediate(blockerClip);
            }
        }

        private IEnumerator WaitForRecoveredOutput(long rendered)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 3;
            while (_voice.Snapshot.RenderedFrames == rendered && Time.realtimeSinceStartupAsDouble < deadline)
                yield return null;
            Assert.That(_voice.Snapshot.RenderedFrames, Is.GreaterThan(rendered),
                $"playing={_source.isPlaying}, virtual={_source.isVirtual}, mute={_source.mute}, " +
                $"bypass={_source.bypassEffects}, buffered={_voice.Snapshot.BufferedFrames}, " +
                $"received={_voice.Snapshot.ReceivedFrames}, rate={_voice.Snapshot.SampleRate}");
            Level heard = default;
            yield return MeasureOutput(value => heard = value);
            Assert.That(heard.Loudest, Is.GreaterThan(0.01f));
            Assert.That(_voice.Failure, Is.Null);
        }

        [UnityTest]
        public IEnumerator ThreeVoices_ContinueRenderingAfterRepeatedAudioOutputResets()
        {
            yield return WaitForAudioDevice();
            var voices = new List<QueuedVoice> { _voice };
            var hosts = new List<GameObject>();
            AudioSettings.AudioConfigurationChangeHandler reset = _ =>
            {
                foreach (QueuedVoice voice in voices) voice.ResetAudioOutput();
            };
            try
            {
                _source.Play();
                for (int index = 1; index < 3; index++)
                {
                    var host = new GameObject($"Additional voice {index}");
                    hosts.Add(host);
                    AudioSource source = host.AddComponent<AudioSource>();
                    source.playOnAwake = false;
                    source.loop = true;
                    source.clip = _carrier;
                    Type probeType = typeof(AudioStream).Assembly.GetType("LiveKit.AudioProbe", true);
                    Component probe = host.AddComponent(probeType);
                    probeType.GetMethod("TrackSourceGain", PrivateInstance).Invoke(probe, new object[] { source });
                    var voice = new QueuedVoice(probe, source);
                    voices.Add(voice);
                    EventInfo read = probeType.GetEvent("AudioRead");
                    Delegate callback = Delegate.CreateDelegate(read.EventHandlerType, voice,
                        typeof(QueuedVoice).GetMethod(nameof(QueuedVoice.OnAudioRead)));
                    read.AddEventHandler(probe, callback);
                    source.Play();
                }

                yield return MeasureOutput(_ => { });
                foreach (QueuedVoice voice in voices)
                {
                    Assert.That(voice.CallbackCount, Is.GreaterThan(0), "Every source must render before the resets.");
                    Assert.That(voice.Failure, Is.Null);
                    voice.StartIndependentProduction();
                }

                AudioSettings.OnAudioConfigurationChanged += reset;
                _configurationChanged = true;
                for (int iteration = 0; iteration < 8; iteration++)
                {
                    var before = new AudioStreamPlaybackSnapshot[voices.Count];
                    for (int index = 0; index < voices.Count; index++)
                        before[index] = voices[index].Snapshot;
                    Assert.That(AudioSettings.Reset(AudioSettings.GetConfiguration()), Is.True);
                    yield return WaitForAudioDevice();
                    Level heard = default;
                    yield return MeasureOutput(value => heard = value);
                    for (int index = 0; index < voices.Count; index++)
                    {
                        Assert.That(voices[index].Failure, Is.Null);
                        AudioSource source = voices[index].Source;
                        Assert.That(source.isPlaying, Is.True,
                            $"Voice {index}'s carrier stopped after reset {iteration}: samples={source.clip?.samples}, " +
                            $"frequency={source.clip?.frequency}, load={source.clip?.loadState}.");
                        Assert.That(voices[index].Snapshot.ReceivedFrames, Is.GreaterThan(before[index].ReceivedFrames),
                            $"Voice {index}'s producer must continue across output reset {iteration}.");
                        Assert.That(voices[index].Snapshot.RenderedFrames, Is.GreaterThan(before[index].RenderedFrames),
                            $"Voice {index} stopped rendering after output reset {iteration} while PCM was still arriving.");
                    }
                    Assert.That(heard.Loudest, Is.GreaterThan(0.01f), "The resumed streams must reach the listener.");
                }
            }
            finally
            {
                AudioSettings.OnAudioConfigurationChanged -= reset;
                foreach (GameObject host in hosts)
                    if (host != null) host.GetComponent<AudioSource>().Stop();
                for (int index = 1; index < voices.Count; index++) voices[index].Dispose();
                foreach (GameObject host in hosts)
                    if (host != null) Object.DestroyImmediate(host);
            }
        }

        // AudioStream.OnAudioConfigurationChanged (AudioStream.cs:1010-1037) with DestroyProbe (1242-1253): the old
        // probe loses the stream's callback and is destroyed, a new one is added to the GameObject and bound, and
        // the carrier is played again.
        private void ReplaceProbeAsTheStreamDoes(bool deviceWasChanged)
        {
            _readEvent.RemoveEventHandler(_probe, _callback);
            Object.Destroy(_probe);
            Type probeType = _probe.GetType();
            _probe = _host.AddComponent(probeType);
            probeType.GetMethod("SilenceUntilReady").Invoke(_probe, null);
            probeType.GetMethod("TrackSourceGain", PrivateInstance).Invoke(_probe, new object[] { _source });
            _readEvent.AddEventHandler(_probe, _callback);
            _voice.Rebind(_probe);
            _source.Stop();
            _source.clip = _carrier;
            _source.loop = true;
            _source.Play();
        }

        private IEnumerator CheckSilenceBetweenWords(float spatialBlend)
        {
            // The carrier keeps playing in a pause, at the same level as in speech: only the voice stops.
            yield return WaitForAudioDevice();
            _source.spatialBlend = spatialBlend;
            if (spatialBlend > 0f) _host.transform.position = new Vector3(3f, 0f, 4f);
            _source.Play();
            RemoteAudioPlaybackRegistration registration = RegisterPlayback();
            yield return CheckSilenceBetweenWords(registration);
        }

        private IEnumerator CheckSilenceBetweenWords(RemoteAudioPlaybackRegistration registration)
        {
            registration.ReadOutputLevel(); // A meter polls every frame; this is not its first read.
            Level heard = default;
            yield return MeasureOutput(value => heard = value);
            float speaking = registration.ReadOutputLevel();
            Assert.That(heard.Loudest, Is.GreaterThan(0.01f), "the listener must hear the voice");

            _voice.Silent = true;
            Level pause = default;
            yield return MeasureOutput(value => pause = value);
            Assert.That(pause.Loudest, Is.LessThan(0.001f), "the listener hears silence");
            Assert.That(registration.ReadOutputLevel(), Is.LessThan(0.01f), "between words");

            _voice.Silent = false;
            yield return CompareLevel(registration, "speaking again");
            Assert.That(speaking, Is.EqualTo(heard.Loudest).Within(heard.Loudest * 0.1f), "before the pause");
            Assert.That(_voice.Failure, Is.Null);
        }

        /// <summary>
        ///     A playback registered after the stream has started its source, as AudioTrackManager registers one
        ///     after AudioStream's constructor plays it, whose stream measures nothing itself, as the native one.
        /// </summary>
        private RemoteAudioPlaybackRegistration RegisterPlayback()
        {
            _registration = new RemoteAudioPlaybackRegistration(
                "participant-1", "character-1", null, null, _source, new StreamWithNoLevel(), null, null);
            return _registration;
        }

        private sealed class StreamWithNoLevel : IDisposable
        {
            public void Dispose() { }
        }

        /// <summary>Says when the voice's stream has replaced its filter, as the native playback adapter does.</summary>
        private sealed class StreamThatRebuilds : IDisposable, Convai.Runtime.Networking.Audio.IAudioFilterRebuildSource
        {
            private readonly QueuedVoice _voice;

            public StreamThatRebuilds(QueuedVoice voice) => _voice = voice;

            public event Action FilterRebuilt
            {
                add => _voice.FilterRebuilt += value;
                remove => _voice.FilterRebuilt -= value;
            }

            public void Dispose() { }
        }

        /// <summary>
        ///     Reads the level while the listener's output is measured, and requires the two to agree within
        ///     a tenth: the listener hears the whole mix, which no part of the level's measurement shares.
        /// </summary>
        private IEnumerator CompareLevel(RemoteAudioPlaybackRegistration registration, string where,
            Action<float> read = null)
        {
            registration.ReadOutputLevel(); // A meter polls every frame; this is not its first read.
            Level heard = default;
            yield return MeasureOutput(value => heard = value);
            float level = registration.ReadOutputLevel();
            Assert.That(heard.Loudest, Is.GreaterThan(0.01f), $"{where}: the listener must hear the voice");
            Assert.That(level, Is.EqualTo(heard.Loudest).Within(heard.Loudest * 0.1f), where);
            read?.Invoke(level);
        }

        private static IEnumerator WaitForAudioDevice()
        {
            double dspStart = AudioSettings.dspTime;
            double deviceDeadline = Time.realtimeSinceStartupAsDouble + 2;
            while (AudioSettings.outputSampleRate > 0 && AudioSettings.dspTime == dspStart &&
                   Time.realtimeSinceStartupAsDouble < deviceDeadline)
                yield return null;
            if (AudioSettings.outputSampleRate <= 0 || AudioSettings.dspTime == dspStart)
                Assert.Ignore("No active Unity audio device");
        }

        private IEnumerator CheckVolumeAndMute(float spatialBlend)
        {
            yield return WaitForAudioDevice();

            bool spatial = spatialBlend > 0f;
            _source.spatialBlend = spatialBlend;
            // Ahead and to the right, inside minDistance, so only direction changes the level.
            if (spatial) _host.transform.position = new Vector3(3f, 0f, 4f);
            _source.Play();
            Level baseline = default;
            yield return MeasureOutput(value => baseline = value);
            Assert.That(_voice.CallbackCount, Is.GreaterThan(0), "Unity must invoke AudioProbe on its audio thread.");
            Assert.That(_voice.Failure, Is.Null);
            Assert.That(baseline.Total, Is.GreaterThan(0.01f), "Queued voice PCM must reach the listener.");
            if (spatial)
                Assert.That(baseline.Balance, Is.GreaterThan(1.5f), "A source on the right must be louder on the right.");

            _source.volume = 0.5f;
            Level half = default;
            yield return MeasureOutput(value => half = value);
            Assert.That(half.Total / baseline.Total, Is.InRange(0.4f, 0.6f), "Source volume should scale the rendered voice once.");

            _source.volume = 0.05f;
            Level quiet = default;
            yield return MeasureOutput(value => quiet = value);
            Assert.That(quiet.Total / baseline.Total, Is.InRange(0.03f, 0.07f), "A quiet source must not trigger unity-gain carrier recovery.");
            if (spatial)
                Assert.That(quiet.Balance / baseline.Balance, Is.InRange(0.9f, 1.1f), "A quiet source must keep its direction.");

            _source.volume = 0f;
            int callbacks = _voice.CallbackCount;
            Level zero = default;
            yield return MeasureOutput(value => zero = value);
            Assert.That(zero.Total, Is.LessThan(baseline.Total * 0.005f), "Zero source volume must silence the voice.");
            Assert.That(_voice.CallbackCount, Is.GreaterThan(callbacks), "The voice must keep consuming queued PCM at zero volume.");

            _source.volume = 1f;
            _source.mute = true;
            callbacks = _voice.CallbackCount;
            Level muted = default;
            yield return MeasureOutput(value => muted = value);
            Assert.That(muted.Total, Is.LessThan(baseline.Total * 0.005f), "Source mute must silence the voice.");
            Assert.That(_voice.CallbackCount, Is.GreaterThan(callbacks), "The voice must keep consuming queued PCM while muted.");

            _source.mute = false;
            Level resumed = default;
            yield return MeasureOutput(value => resumed = value);
            Assert.That(resumed.Total / baseline.Total, Is.InRange(0.85f, 1.15f), "Unmuting must restore the original voice level.");
            Assert.That(_voice.Failure, Is.Null);
        }

        private readonly struct Level
        {
            public Level(float left, float right)
            {
                Left = left;
                Right = right;
            }

            public float Left { get; }
            public float Right { get; }
            public float Total => Left + Right;
            public float Loudest => Math.Max(Left, Right);
            public float Balance => Right / Left;
        }

        /// <summary>
        ///     Every channel of the blocks that pass it, as RMS since the last <see cref="Restart" />. Unity hands
        ///     a filter all the speaker mode's channels; <see cref="AudioListener.GetOutputData" /> refuses those
        ///     above the device's, so in surround on a stereo device this is the only place they can be read.
        /// </summary>
        private sealed class ChannelRecorder : MonoBehaviour
        {
            private readonly object _gate = new();
            private readonly double[] _squares = new double[8];
            private int _channels;
            private long _frames;

            public void Restart()
            {
                lock (_gate)
                {
                    Array.Clear(_squares, 0, _squares.Length);
                    _frames = 0;
                }
            }

            public float[] Rms()
            {
                lock (_gate)
                {
                    var rms = new float[_channels];
                    for (int channel = 0; channel < _channels; channel++)
                        rms[channel] = _frames > 0 ? (float)Math.Sqrt(_squares[channel] / _frames) : 0f;
                    return rms;
                }
            }

            private void OnAudioFilterRead(float[] data, int channels)
            {
                lock (_gate)
                {
                    _channels = Math.Min(channels, _squares.Length);
                    for (int i = 0; i + channels <= data.Length; i += channels, _frames++)
                        for (int channel = 0; channel < _channels; channel++)
                            _squares[channel] += data[i + channel] * data[i + channel];
                }
            }
        }

        private IEnumerator MeasureOutput(Action<Level> measured)
        {
            AudioSettings.GetDSPBufferSize(out int frames, out int buffers);
            double blockSeconds = (double)frames / Math.Max(1, AudioSettings.outputSampleRate);
            double nextSampleAt = AudioSettings.dspTime + blockSeconds * (buffers + 4);
            double deadline = Time.realtimeSinceStartupAsDouble + 5;
            double left = 0;
            double right = 0;
            int count = 0;
            while (count < 4)
            {
                if (Time.realtimeSinceStartupAsDouble > deadline)
                    Assert.Fail("Unity audio DSP stopped advancing during playback.");
                if (AudioSettings.dspTime >= nextSampleAt)
                {
                    left += ChannelRms(0);
                    right += ChannelRms(1);
                    count++;
                    nextSampleAt = AudioSettings.dspTime + blockSeconds;
                }
                yield return null;
            }
            measured(new Level((float)(left / count), (float)(right / count)));
        }

        private double ChannelRms(int channel)
        {
            AudioListener.GetOutputData(_output, channel);
            double squares = 0;
            foreach (float sample in _output) squares += sample * sample;
            return Math.Sqrt(squares / _output.Length);
        }

        private sealed class QueuedVoice : IDisposable
        {
            private delegate void WritePcm(ReadOnlySpan<byte> data);
            private readonly object _gate = new();
            private readonly object _streamGate = new();
            private readonly AudioStream _stream;
            private readonly Action<float[], int, int> _render;
            private readonly Action<bool> _resetAudioOutput;
            private readonly WritePcm _writePcm;
            private readonly FfiHandle _handle;
            private RingBuffer _buffer;
            private short[] _pcm;
            private int _channels;
            private int _sampleRate;
            private long _frames;
            private int _callbacks;
            private bool _disposed;
            private Exception _failure;
            private Timer _producer;
            private short[] _producerPcm;
            private System.Diagnostics.Stopwatch _producerClock;
            private long _producedFrames;

            public QueuedVoice(Component probe, AudioSource source)
            {
                _stream = (AudioStream)FormatterServices.GetUninitializedObject(typeof(AudioStream));
                GC.SuppressFinalize(_stream);
                _handle = (FfiHandle)Activator.CreateInstance(typeof(FfiHandle), PrivateInstance, null,
                    new object[] { new IntPtr(1) }, null);
                _handle.SetHandleAsInvalid(); // Never owns or releases a native handle.
                Set("_lock", _streamGate);
                Set("_handle", _handle);
                Set("_probe", probe);
                Set("_audioSource", source);
                Set("_mainContext", SynchronizationContext.Current);
                Set("_sourceName", "LiveKit carrier playback test");
                Set("_playbackGain", 1f);
                _render = (Action<float[], int, int>)Delegate.CreateDelegate(typeof(Action<float[], int, int>),
                    _stream, typeof(AudioStream).GetMethod("OnAudioRead", PrivateInstance));
                _resetAudioOutput = (Action<bool>)Delegate.CreateDelegate(typeof(Action<bool>),
                    _stream, typeof(AudioStream).GetMethod("OnAudioConfigurationChanged", PrivateInstance));
                _writePcm = (WritePcm)Delegate.CreateDelegate(typeof(WritePcm),
                    _stream, typeof(AudioStream).GetMethod("WriteSourceFrame", PrivateInstance));
            }

            /// <summary>Queues silence instead of the tone: a pause between words.</summary>
            public volatile bool Silent;

            public int CallbackCount => Volatile.Read(ref _callbacks);
            public AudioStreamPlaybackSnapshot Snapshot => _stream.PlaybackSnapshot;
            public Component Probe => (Component)typeof(AudioStream).GetField("_probe", PrivateInstance).GetValue(_stream);
            public AudioSource Source => (AudioSource)typeof(AudioStream).GetField("_audioSource", PrivateInstance).GetValue(_stream);

            public void ResetAudioOutput() => _resetAudioOutput(false);

            public event Action FilterRebuilt
            {
                add => _stream.FilterRebuilt += value;
                remove => _stream.FilterRebuilt -= value;
            }

            /// <summary>Moves the stream's health-check clock back, as if no check had run for that long.</summary>
            public void RewindHealthChecks(double seconds)
            {
                foreach (string name in new[] { "_healthLastCheckDsp", "_healthLastProgressDsp" })
                {
                    FieldInfo field = typeof(AudioStream).GetField(name, PrivateInstance);
                    field.SetValue(_stream, (double)field.GetValue(_stream) - seconds);
                }
            }

            public void LoseRenderCallback()
            {
                Component probe = Probe;
                EventInfo read = probe.GetType().GetEvent("AudioRead");
                read.RemoveEventHandler(probe, Delegate.CreateDelegate(read.EventHandlerType, _stream,
                    typeof(AudioStream).GetMethod("OnAudioRead", PrivateInstance)));
                // Keep the failed filter silent instead of leaking its constant carrier to the listener.
                read.AddEventHandler(probe, Delegate.CreateDelegate(read.EventHandlerType,
                    typeof(QueuedVoice).GetMethod(nameof(Silence), BindingFlags.Static | BindingFlags.NonPublic)));
            }

            private static void Silence(float[] data, int channels, int sampleRate) => Array.Clear(data, 0, data.Length);

            public void AddAudioCallback(Action<float[], int, int> callback)
            {
                Component probe = Probe;
                EventInfo read = probe.GetType().GetEvent("AudioRead");
                read.AddEventHandler(probe, Delegate.CreateDelegate(read.EventHandlerType, callback.Target, callback.Method));
            }

            // A native producer continues to deliver PCM even when Unity stops calling its filter.
            // Keep that boundary in this reset test instead of producing only inside the render callback.
            public void StartIndependentProduction()
            {
                lock (_gate)
                {
                    _producerPcm = new short[_sampleRate / 100 * _channels];
                    _producerClock = System.Diagnostics.Stopwatch.StartNew();
                    _producedFrames = 0;
                    _producer = new Timer(_ => Produce(), null, 0, 10);
                }
            }

            private void Produce()
            {
                lock (_gate)
                {
                    if (_disposed) return;
                    try
                    {
                        // A timer tick can come late. Produce what real time is owed, one block ahead,
                        // so a late tick does not leave the stream short; at most 200 ms in one tick.
                        int blockFrames = _producerPcm.Length / _channels;
                        long owed = (long)(_producerClock.Elapsed.TotalSeconds * _sampleRate) + blockFrames;
                        for (int block = 0; _producedFrames < owed && block < 20; block++)
                        {
                            for (int frame = 0; frame < blockFrames; frame++)
                            {
                                short sample = Silent
                                    ? (short)0
                                    : (short)(8192 * Math.Sin(2 * Math.PI * 440 * _frames / _sampleRate));
                                _frames++;
                                for (int channel = 0; channel < _channels; channel++)
                                    _producerPcm[frame * _channels + channel] = sample;
                            }
                            lock (_streamGate) _writePcm(MemoryMarshal.AsBytes(_producerPcm.AsSpan()));
                            _producedFrames += blockFrames;
                        }
                    }
                    catch (Exception exception) { _failure = exception; }
                }
            }

            /// <summary>Points the stream at a replacement probe, as AudioStream.OnAudioConfigurationChanged does.</summary>
            public void Rebind(Component probe) => Set("_probe", probe);
            public Exception Failure { get { lock (_gate) return _failure; } }

            public void OnAudioRead(float[] data, int channels, int sampleRate)
            {
                lock (_gate)
                {
                    if (_disposed) { Array.Clear(data, 0, data.Length); return; }
                    try
                    {
                        if (_pcm == null || _pcm.Length != data.Length || channels != _channels || sampleRate != _sampleRate)
                            Configure(data.Length, channels, sampleRate);
                        for (int frame = 0; _producer == null && frame < data.Length / channels; frame++)
                        {
                            short sample = Silent
                                ? (short)0
                                : (short)(8192 * Math.Sin(2 * Math.PI * 440 * _frames / sampleRate));
                            _frames++;
                            for (int channel = 0; channel < channels; channel++) _pcm[frame * channels + channel] = sample;
                        }
                        if (_producer == null) _buffer.WriteExact(MemoryMarshal.AsBytes(_pcm.AsSpan()));
                        _render(data, channels, sampleRate);
                        Interlocked.Increment(ref _callbacks);
                    }
                    catch (Exception exception)
                    {
                        _failure = exception;
                        Array.Clear(data, 0, data.Length);
                    }
                }
            }

            private void Configure(int samples, int channels, int sampleRate)
            {
                _buffer?.Dispose();
                _buffer = new RingBuffer(samples * sizeof(short) * 4);
                _pcm = new short[samples];
                _channels = channels;
                _sampleRate = sampleRate;
                Set("_buffer", _buffer);
                Set("_ffiNumChannels", (uint)channels);
                Set("_ffiSampleRate", (uint)sampleRate);
                Set("_numChannels", (uint)channels);
                Set("_sampleRate", (uint)sampleRate);
                Set("_tempBuffer", new short[samples]);
                Set("_crossfadeScratch", new short[128 * channels]);
                Set("_lastOutputFrame", new short[channels]);
                Set("_isPrimed", true);
            }

            private void Set(string name, object value) => typeof(AudioStream).GetField(name, PrivateInstance)
                .SetValue(_stream, value);

            public void Dispose()
            {
                lock (_gate)
                lock (_streamGate)
                {
                    _disposed = true;
                    _producer?.Dispose();
                    Set("_disposed", true);
                    _buffer?.Dispose();
                    _buffer = null;
                    _handle.Dispose();
                }
            }
        }
    }
}
#endif
