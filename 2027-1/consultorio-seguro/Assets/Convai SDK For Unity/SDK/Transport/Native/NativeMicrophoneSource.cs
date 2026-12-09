using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Room;
using Convai.Runtime.Networking.Media;
using LiveKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Transport.Native
{
    internal sealed class NativeMicrophoneSource : IMicrophoneSource, IMicrophonePcmSource, IMicrophoneCaptureDrain, IMicrophoneAudioProcessing
    {
        private const float MonitoringIntervalSeconds = 0.5f;
        private readonly bool _ownsSourceObject;
        private readonly NativeMicrophoneSourceMonitor _monitor;
        private readonly GameObject _sourceObject;
        private readonly NativeVoiceProcessingSession _voiceProcessingSession;
        private string _lastDeviceListSignature;
        private int _lastRouteSignature;
        private bool _routeBaselineReady;
        private int _stopVersion;
        private volatile bool _sessionInvalidated;
        private bool _audioConfigurationSubscribed;
        private bool _disposed;
        private MicrophoneSource _underlyingSource;
        private bool _enableAcousticEchoCancellation;
        private bool _enableNoiseSuppression = true;
        private bool _enableAutomaticGainControl;
        private bool _speakerPlaybackActive;
        private volatile int _captureOutputSampleRate;
        private int _captureSpeakerMode;
        private int _captureFormatChanged;
        private Action<float[], int, int> _pcmFrame;
        private bool _processedAudioSubscribed;

        public NativeMicrophoneSource(string deviceName, int deviceIndex = 0, GameObject hostObject = null)
        {
            DeviceName = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim();
            DeviceIndex = deviceIndex;
            string displayName = string.IsNullOrWhiteSpace(DeviceName) ? "System Default" : DeviceName;

            string hostSuffix = hostObject != null ? $" @ {hostObject.name}" : string.Empty;
            _sourceObject = new GameObject($"[Convai] MicrophoneSource ({displayName}){hostSuffix}");
            _sourceObject.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(_sourceObject);
            _ownsSourceObject = true;
            _monitor = _sourceObject.AddComponent<NativeMicrophoneSourceMonitor>();
            _voiceProcessingSession = new NativeVoiceProcessingSession();
        }

        public MicrophoneSource UnderlyingSource
        {
            get
            {
                if (_underlyingSource != null) return _underlyingSource;
                ThrowIfDisposed();
                _underlyingSource = new MicrophoneSource(DeviceName, _sourceObject, ProcessingOptions);
                _underlyingSource.SetSpeakerPlaybackActive(_speakerPlaybackActive);
                return _underlyingSource;
            }
        }

        internal AudioProcessingOptions ProcessingOptions => CreateProcessingOptions(
            _enableAcousticEchoCancellation, _enableNoiseSuppression, _enableAutomaticGainControl);

        internal static AudioProcessingOptions CreateProcessingOptions(bool aec, bool noiseSuppression, bool gainControl) => new()
        {
            EchoCancellation = aec,
            NoiseSuppression = noiseSuppression,
            AutoGainControl = gainControl
        };

        public bool AudioProcessingEnabled => _enableAcousticEchoCancellation || _enableNoiseSuppression ||
                                              _enableAutomaticGainControl;
        public bool IsAudioProcessingAvailable => IsCapturing && !_sessionInvalidated &&
            Volatile.Read(ref _captureFormatChanged) == 0 && _underlyingSource?.IsAudioProcessingAvailable == true;
        public bool SupportsCaptureDrain => !_sessionInvalidated && Volatile.Read(ref _captureFormatChanged) == 0 &&
            (_underlyingSource?.SupportsCaptureDrain ??
             NativeMicrophoneSourceFactory.IsDirectCaptureFormat(AudioSettings.outputSampleRate));

        public bool EnableNoiseSuppression
        {
            get => _enableNoiseSuppression;
            set
            {
                ThrowIfDisposed();
                if (_underlyingSource == null && !IsCapturing) _enableNoiseSuppression = value;
            }
        }

        public bool EnableAutomaticGainControl
        {
            get => _enableAutomaticGainControl;
            set
            {
                ThrowIfDisposed();
                if (_underlyingSource == null && !IsCapturing) _enableAutomaticGainControl = value;
            }
        }

        public void SetSpeakerPlaybackActive(bool active)
        {
            if (_disposed) return;
            _speakerPlaybackActive = active;
            _underlyingSource?.SetSpeakerPlaybackActive(active);
        }

        public string Name => DeviceName;

        public bool IsCapturing { get; private set; }

        public string DeviceName { get; }

        public int DeviceIndex { get; }

        public event Action<IMicrophoneSource, MicrophoneSessionInvalidationReason> SessionInvalidated;
        public event Action<float[], int, int> PcmFrame
        {
            add
            {
                bool subscribeToSource = _pcmFrame == null;
                _pcmFrame += value;
                if (subscribeToSource)
                    SubscribeToProcessedAudio();
            }
            remove
            {
                _pcmFrame -= value;
                if (_pcmFrame == null)
                    UnsubscribeFromProcessedAudio();
            }
        }

        public bool IsAcousticEchoCancellationActive =>
            _enableAcousticEchoCancellation && IsAudioProcessingAvailable &&
            _underlyingSource?.IsAcousticEchoCancellationActive == true;

        public bool IsMuted
        {
            get => _underlyingSource?.Muted ?? false;
            set => _underlyingSource?.SetMute(value);
        }

        public bool EnableAcousticEchoCancellation
        {
            get => _enableAcousticEchoCancellation;
            set
            {
                ThrowIfDisposed();
                if (_underlyingSource != null || IsCapturing)
                    return;

                _enableAcousticEchoCancellation = value;
            }
        }

        /// <summary>
        ///     Enters the platform voice-processing session ahead of <see cref="StartCapture" /> and completes once it
        ///     has settled. Android applies communication mode asynchronously, and opening the microphone while that
        ///     switch was in progress blocked the main thread for 290-627 ms (Xiaomi Redmi Note 12, Android 15), so
        ///     the publish path awaits this first; <see cref="StartCapture" /> then reuses the running session.
        ///     Completes synchronously where the session applies at once (iOS, Editor, desktop) and when echo
        ///     cancellation is off.
        /// </summary>
        /// <exception cref="OperationCanceledException">
        ///     The token was cancelled, or the capture was stopped or disposed while the session settled. The session
        ///     is released in both cases.
        /// </exception>
        internal async Task PrepareCaptureAsync(CancellationToken ct)
        {
            ThrowIfDisposed();
            ct.ThrowIfCancellationRequested();
            if (IsCapturing || !_enableAcousticEchoCancellation)
                return;

            _voiceProcessingSession.Start();
            Task settled = _voiceProcessingSession.WhenSettled;
            if (settled.IsCompleted)
                return;

            int stopVersion = _stopVersion;
            try
            {
                await ConvaiTimers.WithCancellation(settled, ct);
                ct.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                // Nobody else releases a session that was only prepared.
                if (stopVersion == _stopVersion)
                    StopCapture();
                throw;
            }

            // StopCapture or Dispose ran meanwhile and already released the session.
            if (stopVersion != _stopVersion)
                throw new OperationCanceledException("Microphone capture was stopped while its voice-processing session settled.");
        }

        public void StartCapture()
        {
            ThrowIfDisposed();

            if (IsCapturing) return;

            try
            {
                if (_enableAcousticEchoCancellation)
                    _voiceProcessingSession.Start();

                MicrophoneSource source = UnderlyingSource;
                SubscribeToProcessedAudio();
                source.Start();
                IsCapturing = true;
                BeginSessionMonitoring();
            }
            catch
            {
                UnsubscribeFromProcessedAudio();
                StopSessionMonitoring();
                _voiceProcessingSession.Stop();
                throw;
            }
        }

        public async Task StopAndDrainCaptureAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            // Like StopCapture: a PrepareCaptureAsync still awaiting the session must not start capture after this.
            _stopVersion++;
            if (!IsCapturing)
            {
                // Nothing to drain; release a session started by PrepareCaptureAsync.
                _voiceProcessingSession.Stop();
                return;
            }
            // Do not mute or unsubscribe first: that would discard the final
            // partial APM frame before the source can submit it.
            Task drained = UnderlyingSource.StopAndDrainCaptureAsync();
            IsCapturing = false;
            StopSessionMonitoring();
            try
            {
                await ConvaiTimers.WithCancellation(drained, cancellationToken);
            }
            finally
            {
                UnsubscribeFromProcessedAudio();
                _voiceProcessingSession.Stop();
                EnsureAllRecordingDevicesReleased();
            }
        }

        public void StopCapture()
        {
            // A PrepareCaptureAsync still awaiting the session sees this and does not start capture.
            _stopVersion++;
            if (!IsCapturing)
            {
                // Releases a session started by PrepareCaptureAsync; no-op when none is running.
                _voiceProcessingSession.Stop();
                return;
            }

            try
            {
                UnsubscribeFromProcessedAudio();
                _underlyingSource?.Stop();
            }
            finally
            {
                IsCapturing = false;
                StopSessionMonitoring();
                _voiceProcessingSession.Stop();

                // LiveKit's MicrophoneSource.Stop() ends capture in a coroutine, so Microphone.End may not have run yet.
                // A fast reconnect or second Play session can call Microphone.Start while the device is still recording,
                // which fails silently on some platforms until the editor process restarts.
                EnsureAllRecordingDevicesReleased();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;

            StopCapture();
            _underlyingSource?.Dispose();
            _voiceProcessingSession.Dispose();
            SessionInvalidated = null;
            _pcmFrame = null;

            if (_ownsSourceObject) Object.Destroy(_sourceObject);

            _disposed = true;
            GC.SuppressFinalize(this);
        }

        private void HandleProcessedAudioRead(float[] samples, int channels, int sampleRate)
        {
            if (_captureOutputSampleRate > 0 && sampleRate != _captureOutputSampleRate)
                Interlocked.Exchange(ref _captureFormatChanged, 1);
            _pcmFrame?.Invoke(samples, channels, sampleRate);
        }

        private void SubscribeToProcessedAudio()
        {
            if (_processedAudioSubscribed || _pcmFrame == null || _underlyingSource == null)
                return;

            _underlyingSource.ProcessedAudioRead += HandleProcessedAudioRead;
            _processedAudioSubscribed = true;
        }

        private void UnsubscribeFromProcessedAudio()
        {
            if (!_processedAudioSubscribed)
                return;

            if (_underlyingSource != null)
                _underlyingSource.ProcessedAudioRead -= HandleProcessedAudioRead;
            _processedAudioSubscribed = false;
        }

        /// <summary>
        ///     Best-effort synchronous release of Unity's microphone capture. Complements LiveKit's async stop coroutine.
        ///     Safe to call from any native teardown path that uses <see cref="LiveKit.MicrophoneSource" />.
        /// </summary>
        internal static void EnsureAllRecordingDevicesReleased()
        {
            try
            {
                Microphone.End(null);
                string[] devices = Microphone.devices;
                if (devices == null || devices.Length == 0) return;

                foreach (string device in devices)
                {
                    if (string.IsNullOrEmpty(device)) continue;
                    if (Microphone.IsRecording(device)) Microphone.End(device);
                }
            }
            catch
            {
                // Ignore — teardown must never throw; LiveKit will also attempt End in its coroutine.
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(NativeMicrophoneSource));
        }

        private void BeginSessionMonitoring()
        {
            _sessionInvalidated = false;
            _lastDeviceListSignature = BuildDeviceListSignature();
            _captureOutputSampleRate = AudioSettings.outputSampleRate;
            _captureSpeakerMode = (int)AudioSettings.speakerMode;
            Interlocked.Exchange(ref _captureFormatChanged, 0);
            // On Android the route is read off the main thread and only once the session has settled, so a capture
            // started before that takes its baseline from a later poll.
            _lastRouteSignature = 0;
            _routeBaselineReady = ShouldMonitorRoutes &&
                                  _voiceProcessingSession.TryGetRouteSignature(out _lastRouteSignature);
            if (!_audioConfigurationSubscribed)
            {
                AudioSettings.OnAudioConfigurationChanged += HandleAudioConfigurationChanged;
                _audioConfigurationSubscribed = true;
            }
            _monitor.StartPolling(PollCaptureState, MonitoringIntervalSeconds);
        }

        private void StopSessionMonitoring()
        {
            _monitor.StopPolling();
            if (_audioConfigurationSubscribed)
            {
                AudioSettings.OnAudioConfigurationChanged -= HandleAudioConfigurationChanged;
                _audioConfigurationSubscribed = false;
            }
            _sessionInvalidated = false;
        }

        private void HandleAudioConfigurationChanged(bool deviceWasChanged)
        {
            if (_disposed || !IsCapturing || _sessionInvalidated) return;
            if (!deviceWasChanged && _captureOutputSampleRate == AudioSettings.outputSampleRate &&
                _captureSpeakerMode == (int)AudioSettings.speakerMode) return;
            Interlocked.Exchange(ref _captureFormatChanged, 1);
            RaiseSessionInvalidated(MicrophoneSessionInvalidationReason.RouteChanged);
        }

        private bool PollCaptureState()
        {
            if (_disposed || !IsCapturing || _sessionInvalidated)
                return false;

            // The SDK owns route/format recreation. The fork only corrects microphone read-head drift.
            if (Volatile.Read(ref _captureFormatChanged) != 0 ||
                _captureOutputSampleRate != AudioSettings.outputSampleRate ||
                _captureSpeakerMode != (int)AudioSettings.speakerMode)
            {
                RaiseSessionInvalidated(MicrophoneSessionInvalidationReason.RouteChanged);
                return false;
            }

            if (HasCaptureDeviceChanged())
            {
                RaiseSessionInvalidated(MicrophoneSessionInvalidationReason.DeviceChanged);
                return false;
            }

            if (ShouldMonitorRoutes && _voiceProcessingSession.TryGetRouteSignature(out int currentRouteSignature))
            {
                if (!_routeBaselineReady)
                {
                    _lastRouteSignature = currentRouteSignature;
                    _routeBaselineReady = true;
                }
                else if (currentRouteSignature != _lastRouteSignature)
                {
                    // Names the part of the route that changed; some devices log none of the AudioManager getters.
                    ConvaiLogger.Debug(
                        $"Microphone route changed: {NativeVoiceProcessingSession.DescribeRouteSignature(_lastRouteSignature)} -> " +
                        $"{NativeVoiceProcessingSession.DescribeRouteSignature(currentRouteSignature)}",
                        LogCategory.Audio);
                    RaiseSessionInvalidated(MicrophoneSessionInvalidationReason.RouteChanged);
                    return false;
                }
            }

            return true;
        }

        private bool HasCaptureDeviceChanged()
        {
            string currentSignature = BuildDeviceListSignature();
            if (string.Equals(currentSignature, _lastDeviceListSignature, StringComparison.Ordinal))
                return false;

            _lastDeviceListSignature = currentSignature;

            if (string.IsNullOrWhiteSpace(DeviceName))
                return true;

            string[] devices = Microphone.devices ?? Array.Empty<string>();
            for (int i = 0; i < devices.Length; i++)
            {
                if (string.Equals(devices[i], DeviceName, StringComparison.Ordinal) ||
                    string.Equals(devices[i], DeviceName, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            return true;
        }

        private bool ShouldMonitorRoutes => _enableAcousticEchoCancellation && _voiceProcessingSession.SupportsRouteMonitoring;

        private static string BuildDeviceListSignature()
        {
            string[] devices = Microphone.devices ?? Array.Empty<string>();
            if (devices.Length == 0)
                return string.Empty;

            return string.Join("\u001f", devices);
        }

        private void RaiseSessionInvalidated(MicrophoneSessionInvalidationReason reason)
        {
            if (_sessionInvalidated)
                return;

            _sessionInvalidated = true;
            SessionInvalidated?.Invoke(this, reason);
        }
    }
}
