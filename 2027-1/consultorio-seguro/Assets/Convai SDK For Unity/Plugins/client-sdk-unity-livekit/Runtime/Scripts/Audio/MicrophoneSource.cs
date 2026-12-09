using System;
using System.Collections;
using System.Threading;
using UnityEngine;
using LiveKit.Internal;

using LiveKit.Internal.Threading;
namespace LiveKit
{
    /// <summary>
    /// An audio source which captures from the device's microphone.
    /// </summary>
    /// <remarks>
    /// Ensure microphone permissions are granted before calling <see cref="Start"/>.
    /// </remarks>
    public sealed class MicrophoneSource : RtcAudioSource
    {
        private const float DefaultCaptureStartTimeoutSeconds = 2f;

        /// <remarks>
        ///     Voice processing re-routes the audio input, and on Android the first samples
        ///     regularly arrive more than two seconds after <see cref="Microphone.Start" /> on
        ///     hardware where capture then works perfectly well. A source that asked for echo
        ///     cancellation therefore waits longer before it says anything.
        /// </remarks>
        private const float VoiceProcessingCaptureStartTimeoutSeconds = 6f;

        private const float AndroidAecStartupHealthCheckDelaySeconds = 0.5f;
        private const float AndroidSilentSignalThreshold = 0.000001f;

        private readonly bool _enableAcousticEchoCancellation;
        private readonly GameObject _sourceObject;
        private readonly string _deviceName;
        private string _activeDeviceName;

        public override event Action<float[], int, int> AudioRead;

        private bool _disposed = false;
        private bool _started = false;
        // True from the request for a (re)start until that attempt has started capture or given up.
        private bool _captureStartInFlight;
        private bool _applicationPaused;
        private int _captureAttemptId;
        private int _audioReadCountThisAttempt;
        private volatile bool _isMonitoringAndroidAecStartup;
        private bool _performedAndroidAecStartupRecovery;
        private volatile float _latestAudioPeak;
        private float[] _monoBuffer;
        private AudioProbe.OnAudioDelegate _probeReadHandler;

        /// <summary>
        /// Creates a new microphone source for the given device.
        /// </summary>
        /// <param name="deviceName">The name of the device to capture from. Use <see cref="Microphone.devices"/> to
        /// get the list of available devices.</param>
        /// <param name="sourceObject">The GameObject to attach the AudioSource to. The object must be kept in the scene
        /// for the duration of the source's lifetime.</param>
        /// <param name="enableAcousticEchoCancellation">Whether to enable explicit APM-based acoustic echo cancellation.</param>
        public MicrophoneSource(string deviceName, GameObject sourceObject, bool enableAcousticEchoCancellation = false)
            : this(deviceName, sourceObject, enableAcousticEchoCancellation
                ? new AudioProcessingOptions { EchoCancellation = true, NoiseSuppression = true, AutoGainControl = false }
                : new AudioProcessingOptions()) { }

        public MicrophoneSource(string deviceName, GameObject sourceObject, AudioProcessingOptions processing)
            : base(RtcAudioSourceType.AudioSourceMicrophone, (uint)ResolveUnityCaptureSampleRate(), 1, processing)
        {
            _enableAcousticEchoCancellation = processing.EchoCancellation;
            _deviceName = deviceName;
            _sourceObject = sourceObject;
        }

        /// <summary>
        /// Begins capturing audio from the microphone.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the microphone is not available or unauthorized.
        /// </exception>
        /// <remarks>
        /// Ensure microphone permissions are granted before calling this method
        /// by calling <see cref="Application.RequestUserAuthorization"/>.
        /// </remarks>
        public override void Start()
        {
            if (_started) return;
            if (!Application.HasUserAuthorization(mode: UserAuthorization.Microphone))
                throw new InvalidOperationException("Microphone access not authorized");
            base.Start();

            _isMonitoringAndroidAecStartup = false;
            _performedAndroidAecStartupRecovery = false;
            _applicationPaused = false;
            MonoBehaviourContext.OnApplicationPauseEvent += OnApplicationPause;
            AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;
            _started = true;
            _captureStartInFlight = true;
            MonoBehaviourContext.RunCoroutine(StartMicrophone(++_captureAttemptId));
        }

        private IEnumerator StartMicrophone(int attemptId)
        {
            if (!IsCaptureAttemptCurrent(attemptId)) yield break;
            // Every capture (re)start changes the delay between rendered audio and its echo,
            // whether it is the first start, a resume from background, or the Android
            // silent-start recovery. None of those recreate the RtcAudioSource, so say so here.
            SuspendCapture();
            ResetEchoCancellationWarmup();
            _audioReadCountThisAttempt = 0;
            _latestAudioPeak = 0f;

            // Validate that the GameObject is still valid before starting
            if (_sourceObject == null)
            {
                Utils.Error("MicrophoneSource: GameObject is null, cannot start microphone");
                EndCaptureStart(attemptId);
                yield break;
            }

            // Verify microphone is still authorized (could change during background)
            if (!Application.HasUserAuthorization(UserAuthorization.Microphone))
            {
                Utils.Error("MicrophoneSource: Microphone authorization lost");
                EndCaptureStart(attemptId);
                yield break;
            }

            string resolvedDeviceName = ResolveCaptureDeviceName(_deviceName);
            int sampleRate = ResolveUnityCaptureSampleRate();
            AudioClip clip = null;
            try
            {
                clip = Microphone.Start(
                    resolvedDeviceName,
                    loop: true,
                    lengthSec: 1,
                    frequency: sampleRate
                );
            }
            catch (ArgumentException) when (!string.IsNullOrWhiteSpace(resolvedDeviceName))
            {
                resolvedDeviceName = null;
                try
                {
                    clip = Microphone.Start(
                        resolvedDeviceName,
                        loop: true,
                        lengthSec: 1,
                        frequency: sampleRate
                    );
                }
                catch (Exception e)
                {
                    Utils.Error($"MicrophoneSource: Exception starting microphone: {e.Message}");
                    EndCaptureStart(attemptId);
                    yield break;
                }
            }
            catch (Exception e)
            {
                Utils.Error($"MicrophoneSource: Exception starting microphone: {e.Message}");
                EndCaptureStart(attemptId);
                yield break;
            }

            if (clip == null)
            {
                Utils.Error("MicrophoneSource: Microphone.Start returned null, audio session may not be ready");
                EndCaptureStart(attemptId);
                yield break;
            }

            var position = new MicrophoneReadPosition(clip.samples, clip.frequency, DspBlockSamples());
            _activeDeviceName = resolvedDeviceName;

            // Ensure no duplicate components exist before adding new ones.
            // This is important during app resume on iOS where components might not be
            // fully destroyed yet due to Unity's deferred Destroy().
            var existingSource = _sourceObject.GetComponent<AudioSource>();
            if (existingSource != null)
                UnityEngine.Object.DestroyImmediate(existingSource);

            var existingProbe = _sourceObject.GetComponent<AudioProbe>();
            if (existingProbe != null)
            {
                existingProbe.AudioRead -= _probeReadHandler;
                UnityEngine.Object.DestroyImmediate(existingProbe);
            }

            var source = _sourceObject.AddComponent<AudioSource>();
            source.clip = clip;
            source.loop = true;
            source.playOnAwake = false;
            source.priority = 0;
            source.ignoreListenerPause = true;
            source.ignoreListenerVolume = true;

            var probe = _sourceObject.AddComponent<AudioProbe>();
            // Clear the audio data after it is read as to not play it through the speaker locally.
            probe.ClearAfterInvocation();
            _probeReadHandler = (data, channels, rate) =>
            {
                // Snapshot before conversion: an old probe must never find a replacement generation's subscription.
                var captureReaders = AudioRead;
                if (IsCaptureAttemptCurrent(attemptId)) OnAudioRead(data, channels, rate, captureReaders);
            };
            probe.AudioRead += _probeReadHandler;

            // Hardware readiness is independent of game time. Stop/restart invalidates this waiter.
            float timeout = ResolveCaptureStartTimeoutSeconds();
            float deadline = Time.realtimeSinceStartup + timeout;
            while (IsCaptureAttemptCurrent(attemptId) &&
                   clip != null && clip.samples > 0 && clip.frequency > 0 &&
                   Microphone.GetPosition(_activeDeviceName) < position.Target &&
                   Time.realtimeSinceStartup < deadline)
            {
                yield return new WaitForSecondsRealtime(0.05f);
            }

            if (!IsCaptureAttemptCurrent(attemptId)) yield break;
            if (source == null)
            {
                EndCaptureStart(attemptId);
                yield break;
            }
            // Another output reset can empty the replacement clip during this startup wait.
            // It has not reached active capture yet, so the configuration callback leaves this
            // attempt in charge of replacing it before playback or drift monitoring starts.
            if (clip == null || clip.samples <= 0 || clip.frequency <= 0)
            {
                yield return RestartMicrophone(++_captureAttemptId);
                yield break;
            }

            bool startedLate = Microphone.GetPosition(_activeDeviceName) <= 0;
            if (startedLate)
            {
                Utils.Warning(
                    $"MicrophoneSource: microphone had not produced data after {timeout}s. Starting " +
                    "capture anyway; Android AEC startup recovery remains available.");
            }

            bool shouldMonitorAndroidAecStartup = CanRecoverFromSilentStart(attemptId);
            _isMonitoringAndroidAecStartup = shouldMonitorAndroidAecStartup;
            int writer = Math.Max(0, Microphone.GetPosition(_activeDeviceName));
            source.timeSamples = position.CorrectedReadPosition(writer);
            SetMicrophoneReadBehind((int)Math.Round(position.Target * 1000.0 / clip.frequency));
            ResumeCapture();
            source.Play();
            EndCaptureStart(attemptId);
            if (shouldMonitorAndroidAecStartup)
                MonoBehaviourContext.RunCoroutine(MonitorAndroidAecStartupRecovery(attemptId));
            MonoBehaviourContext.RunCoroutine(MaintainCapturePosition(attemptId, source, clip));

            Utils.Debug($"MicrophoneSource device='{_activeDeviceName ?? "default"}' started successfully");
        }

        private static int DspBlockSamples()
        {
            AudioSettings.GetDSPBufferSize(out int samples, out _);
            return Math.Max(1, samples);
        }

        /// <summary>Current controlled read lag and recovery count for offline/device telemetry.</summary>
        public int CaptureLagSamples { get; private set; }
        public int CapturePositionRecoveryCount { get; private set; }

        private IEnumerator MaintainCapturePosition(int attemptId, AudioSource source, AudioClip clip)
        {
            int dsp = DspBlockSamples();
            var position = new MicrophoneReadPosition(clip.samples, clip.frequency, dsp);
            var wait = new WaitForSecondsRealtime(0.05f);
            position.Observe(Microphone.GetPosition(_activeDeviceName), source.timeSamples, Time.realtimeSinceStartupAsDouble);
            while (IsCaptureAttemptCurrent(attemptId) && source != null && clip != null)
            {
                yield return wait;
                if (!IsCaptureAttemptCurrent(attemptId) || source == null || clip == null) yield break;
                int writer = Microphone.GetPosition(_activeDeviceName);
                if (writer < 0 || writer >= clip.samples) continue;
                CaptureLagSamples = (writer - source.timeSamples + clip.samples) % clip.samples;
                if (!position.Observe(writer, source.timeSamples, Time.realtimeSinceStartupAsDouble)) continue;
                MicrophoneReadFault fault = position.LastFault;
                SuspendCapture();
                source.Pause();
                source.timeSamples = position.CorrectedReadPosition(writer);
                SetMicrophoneReadBehind((int)Math.Round(position.Target * 1000.0 / clip.frequency));
                ResumeCapture();
                source.Play();
                CapturePositionRecoveryCount++;
                Utils.Warning($"MicrophoneSource corrected capture lag={CaptureLagSamples * 1000.0 / clip.frequency:F1}ms recovery={CapturePositionRecoveryCount} reason={MicrophoneReadPosition.Describe(fault)}");
                position.Reset(writer, source.timeSamples, Time.realtimeSinceStartupAsDouble);
            }
        }

        /// <summary>
        /// Stops capturing audio from the microphone.
        /// </summary>
        public override void Stop()
        {
            _started = false;
            ++_captureAttemptId;
            base.Stop();
            _isMonitoringAndroidAecStartup = false;
            StopMicrophoneImmediately();
            _captureStartInFlight = false;
            MonoBehaviourContext.OnApplicationPauseEvent -= OnApplicationPause;
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
        }

        private IEnumerator StopMicrophone()
        {
            StopMicrophoneImmediately();
            yield return null;
        }

        private void StopMicrophoneImmediately()
        {
            SuspendCapture();
            if (string.IsNullOrWhiteSpace(_activeDeviceName))
            {
                Microphone.End(null);
            }
            else if (Microphone.IsRecording(_activeDeviceName))
            {
                Microphone.End(_activeDeviceName);
            }

            _activeDeviceName = null;

            // Check if GameObject is still valid before trying to access components
            if (_sourceObject != null)
            {
                var probe = _sourceObject.GetComponent<AudioProbe>();
                if (probe != null)
                {
                    probe.AudioRead -= _probeReadHandler;
                    UnityEngine.Object.Destroy(probe);
                }

                var source = _sourceObject.GetComponent<AudioSource>();
                if (source != null)
                    UnityEngine.Object.Destroy(source);
            }

            Utils.Debug($"MicrophoneSource device='{_deviceName ?? "default"}' stopped");
        }

        private void OnAudioRead(float[] data, int channels, int sampleRate, Action<float[], int, int> captureReaders)
        {
            float[] captureData = data;
            int captureChannels = channels;
            if (channels > 1 && data != null && data.Length % channels == 0)
            {
                int frameCount = data.Length / channels;
                if (_monoBuffer == null || _monoBuffer.Length != frameCount)
                    _monoBuffer = new float[frameCount];

                float channelScale = 1f / channels;
                for (int frame = 0; frame < frameCount; frame++)
                {
                    float mixedSample = 0f;
                    int frameStart = frame * channels;
                    for (int channel = 0; channel < channels; channel++)
                        mixedSample += data[frameStart + channel];

                    _monoBuffer[frame] = mixedSample * channelScale;
                }

                captureData = _monoBuffer;
                captureChannels = 1;
            }

            if (_isMonitoringAndroidAecStartup)
            {
                float peak = 0f;
                for (int i = 0; i < captureData.Length; i++)
                {
                    float abs = Mathf.Abs(captureData[i]);
                    if (abs > peak)
                        peak = abs;
                }

                _latestAudioPeak = peak;
                Interlocked.Increment(ref _audioReadCountThisAttempt);
            }

            captureReaders?.Invoke(captureData, captureChannels, sampleRate);
        }

        private void OnAudioConfigurationChanged(bool deviceWasChanged)
        {
            // Unity discards generated microphone clips on an output reset as well as a device
            // change. Leave a start that is still in flight alone: Microphone.Start/End may
            // themselves reconfigure audio, and that attempt replaces an emptied clip itself. An
            // attempt that gave up is no longer in flight, so the next change tries again.
            if (!_started || _disposed || _applicationPaused || _captureStartInFlight) return;
            _captureStartInFlight = true;
            MonoBehaviourContext.RunCoroutine(RestartMicrophone(++_captureAttemptId));
        }

        private void OnApplicationPause(bool pause)
        {
            _applicationPaused = pause;
            if (!_started)
                return;

            if (pause)
            {
                // On iOS, when app goes to background, we should stop using audio resources
                // to avoid AVAudioSession interruption errors (FigCaptureSourceRemote -17281)
                ++_captureAttemptId;
                SuspendCapture();
                _isMonitoringAndroidAecStartup = false;
                StopMicrophoneImmediately();
            }
            else
            {
                // When resuming, restart the microphone
                _captureStartInFlight = true;
                MonoBehaviourContext.RunCoroutine(RestartMicrophone(++_captureAttemptId));
            }
        }

        // A replaced attempt must not end the start of the attempt that replaced it.
        private void EndCaptureStart(int attemptId)
        {
            if (attemptId == _captureAttemptId) _captureStartInFlight = false;
        }

        private IEnumerator RestartMicrophone(int attemptId)
        {
            if (!IsCaptureAttemptCurrent(attemptId)) yield break;
            yield return StopMicrophone();
            if (!IsCaptureAttemptCurrent(attemptId)) yield break;

            // Wait for iOS audio session to be ready before attempting to restart.
            // On iOS, after app resumes from background, the audio session needs time to
            // recover from interruption. Poll for readiness instead of using arbitrary delay.
            yield return WaitForMicrophoneReady(attemptId);
            if (!IsCaptureAttemptCurrent(attemptId)) yield break;

            yield return StartMicrophone(attemptId);
        }

        private IEnumerator WaitForMicrophoneReady(int attemptId)
        {
            // Wait for microphone devices to become available again after iOS audio session interruption.
            // This is more reliable than a fixed delay because we wait for actual system readiness.
            const float timeout = 2f;
            float deadline = Time.realtimeSinceStartup + timeout;

            // On iOS, Microphone.devices may be empty immediately after resume while
            // AVAudioSession is recovering from interruption. Wait until devices are available.
            while (IsCaptureAttemptCurrent(attemptId) && Microphone.devices.Length == 0 &&
                   Time.realtimeSinceStartup < deadline)
            {
                yield return new WaitForSecondsRealtime(0.05f);
            }

            if (!IsCaptureAttemptCurrent(attemptId)) yield break;
            if (Microphone.devices.Length == 0)
            {
                Utils.Error($"MicrophoneSource: Microphone devices not available after {timeout}s timeout");
                yield break;
            }

            // Extra frame to ensure audio session is fully ready
            yield return null;
        }

        // Some Android devices start the first AEC-backed capture session with silent PCM until the mic is restarted.
        private IEnumerator MonitorAndroidAecStartupRecovery(int attemptId)
        {
            yield return new WaitForSecondsRealtime(AndroidAecStartupHealthCheckDelaySeconds);

            if (!CanRecoverFromSilentStart(attemptId))
            {
                // A stale monitor must not disable monitoring for a replacement attempt.
                if (attemptId == _captureAttemptId) _isMonitoringAndroidAecStartup = false;
                yield break;
            }

            bool shouldRestart =
                Volatile.Read(ref _audioReadCountThisAttempt) == 0 ||
                _latestAudioPeak <= AndroidSilentSignalThreshold;
            _isMonitoringAndroidAecStartup = false;
            if (!shouldRestart)
                yield break;

            _performedAndroidAecStartupRecovery = true;
            Debug.LogWarning(
                "[LiveKit] Android microphone started silently with AEC enabled. Restarting capture once.");
            _captureStartInFlight = true;
            yield return RestartMicrophone(++_captureAttemptId);
        }

        private static string ResolveCaptureDeviceName(string requestedDeviceName)
        {
            if (string.IsNullOrWhiteSpace(requestedDeviceName))
                return null;

            string[] devices = Microphone.devices;
            if (devices == null || devices.Length == 0)
                return null;

            for (int i = 0; i < devices.Length; i++)
                if (string.Equals(devices[i], requestedDeviceName, StringComparison.Ordinal))
                    return requestedDeviceName;

            for (int i = 0; i < devices.Length; i++)
                if (string.Equals(devices[i], requestedDeviceName, StringComparison.OrdinalIgnoreCase))
                    return devices[i];

            return null;
        }

        private bool IsCaptureAttemptCurrent(int attemptId) =>
            _started && !_disposed && attemptId == _captureAttemptId;

        // At most one recovery per Start/Stop lifecycle, including resumed/route-changed attempts.
        private bool CanRecoverFromSilentStart(int attemptId) =>
            IsCaptureAttemptCurrent(attemptId) &&
            !_performedAndroidAecStartupRecovery &&
            _enableAcousticEchoCancellation &&
            Application.platform == RuntimePlatform.Android;

        private float ResolveCaptureStartTimeoutSeconds() =>
            _enableAcousticEchoCancellation && Application.platform == RuntimePlatform.Android
                ? VoiceProcessingCaptureStartTimeoutSeconds
                : DefaultCaptureStartTimeoutSeconds;

        protected override void Dispose(bool disposing)
        {
            if (!_disposed && disposing) Stop();
            _disposed = true;
            base.Dispose(disposing);
        }

        ~MicrophoneSource()
        {
            Dispose(false);
        }
    }
}
