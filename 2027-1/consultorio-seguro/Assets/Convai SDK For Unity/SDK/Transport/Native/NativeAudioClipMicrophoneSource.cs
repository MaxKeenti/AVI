using System;
using Convai.Runtime.Networking.Tracks;
using LiveKit;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Transport.Native
{
    /// <summary>
    ///     Test-friendly local audio source that publishes a pre-recorded <see cref="AudioClip" />
    ///     through the same audio-track path used by native microphone capture.
    /// </summary>
    internal sealed class NativeAudioClipMicrophoneSource : IMicrophoneSource
    {
        private readonly bool _ownsSourceObject;
        private readonly GameObject _sourceObject;
        private readonly AudioSource _audioSource;
        private bool _disposed;
        private bool _isMuted;

        public NativeAudioClipMicrophoneSource(AudioClip clip, GameObject hostObject = null, string sourceName = null)
        {
            if (clip == null)
                throw new ArgumentNullException(nameof(clip));

            DeviceName = string.IsNullOrWhiteSpace(sourceName) ? clip.name : sourceName.Trim();
            DeviceIndex = 0;

            string hostSuffix = hostObject != null ? $" @ {hostObject.name}" : string.Empty;
            _sourceObject = new GameObject($"[Convai] AudioClipSource ({DeviceName}){hostSuffix}");
            _sourceObject.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(_sourceObject);
            _ownsSourceObject = true;

            _audioSource = _sourceObject.AddComponent<AudioSource>();
            _audioSource.clip = clip;
            _audioSource.loop = false;
            _audioSource.playOnAwake = false;
            _audioSource.spatialBlend = 0f;

            // Unity invokes OnAudioFilterRead with its DSP buffer size (commonly 1024 samples),
            // while LiveKit's zero-queue sender requires 10 ms frames. Use the microphone-style
            // framing path to split prerecorded validation audio without explicit AEC.
            UnderlyingSource = new NativeFrameAlignedAudioSource(
                _audioSource,
                (int)RtcAudioSource.DefaultChannels,
                processAudio: false);
        }

        public RtcAudioSource UnderlyingSource { get; }

        public string Name => DeviceName;

        public bool IsCapturing { get; private set; }

        public string DeviceName { get; }

        public int DeviceIndex { get; }

        // A prerecorded clip never loses its device, so this event is never raised.
        public event Action<IMicrophoneSource, MicrophoneSessionInvalidationReason> SessionInvalidated
        {
            add { }
            remove { }
        }

        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                _isMuted = value;
                UnderlyingSource?.SetMute(value);
            }
        }

        public bool EnableAcousticEchoCancellation { get; set; }

        public void StartCapture()
        {
            ThrowIfDisposed();

            if (IsCapturing)
                return;

            _audioSource.Stop();
            _audioSource.time = 0f;
            UnderlyingSource.Start();
            UnderlyingSource.SetMute(_isMuted);
            IsCapturing = true;
        }

        public void StopCapture()
        {
            if (!IsCapturing)
                return;

            try
            {
                UnderlyingSource.Stop();
            }
            finally
            {
                _audioSource.Stop();
                IsCapturing = false;
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            StopCapture();
            UnderlyingSource?.Dispose();

            if (_ownsSourceObject)
                Object.Destroy(_sourceObject);

            _disposed = true;
            GC.SuppressFinalize(this);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(NativeAudioClipMicrophoneSource));
        }
    }

    /// <summary>
    ///     Captures a Unity <see cref="AudioSource" /> through LiveKit's microphone framing path,
    ///     which converts arbitrary Unity DSP callback sizes into 10 ms native frames.
    /// </summary>
    internal sealed class NativeFrameAlignedAudioSource : RtcAudioSource
    {
        private readonly AudioSource _source;
        private readonly NativeAudioFrameBuffer _frameBuffer = new();
        private NativeFrameAlignedAudioProbe _probe;
        private bool _disposed;
        private bool _started;

        internal NativeFrameAlignedAudioSource(AudioSource source, int channels, bool processAudio)
            : base(
                RtcAudioSourceType.AudioSourceMicrophone,
                (uint)Math.Max(1, AudioSettings.outputSampleRate),
                (uint)Math.Max(1, channels),
                processAudio)
        {
            _source = source != null ? source : throw new ArgumentNullException(nameof(source));
        }

        public override event Action<float[], int, int> AudioRead;

        public override void Start()
        {
            _frameBuffer.Clear();
            base.Start();
            if (_started)
                return;

            _probe = _source.gameObject.AddComponent<NativeFrameAlignedAudioProbe>();
            _probe.AudioRead += HandleAudioRead;
            _source.Play();
            _started = true;
        }

        public override void Stop()
        {
            if (!_started)
            {
                base.Stop();
                return;
            }

            if (_probe != null)
                _probe.AudioRead -= HandleAudioRead;

            _source.Stop();

            // Submit the final partial 10 ms frame after stopping new DSP callbacks and before
            // the base source removes its capture callback.
            _frameBuffer.Flush(EmitAlignedFrame);
            base.Stop();

            if (_probe != null)
            {
                Object.Destroy(_probe);
                _probe = null;
            }

            _started = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (_disposed)
                return;

            if (disposing)
                Stop();

            _disposed = true;
            base.Dispose(disposing);
        }

        private void HandleAudioRead(float[] data, int channels, int sampleRate)
        {
            _frameBuffer.Write(data, channels, sampleRate, EmitAlignedFrame);

            // The fixture is a microphone replacement and must not play through local speakers.
            if (data != null)
                Array.Clear(data, 0, data.Length);
        }

        private void EmitAlignedFrame(float[] data, int channels, int sampleRate) =>
            AudioRead?.Invoke(data, channels, sampleRate);
    }

    /// <summary>
    ///     Converts arbitrary Unity DSP callback sizes into the 10 ms frames required by
    ///     LiveKit's zero-queue native microphone source without enabling explicit AEC.
    /// </summary>
    internal sealed class NativeAudioFrameBuffer
    {
        private readonly object _sync = new();
        private float[] _frame;
        private int _count;
        private int _channels;
        private int _sampleRate;

        internal void Write(
            float[] data,
            int channels,
            int sampleRate,
            Action<float[], int, int> emit)
        {
            if (data == null || data.Length == 0 || channels <= 0 || sampleRate <= 0 ||
                data.Length % channels != 0)
                return;

            lock (_sync)
            {
                PrepareFormat(channels, sampleRate, emit);

                int offset = 0;
                while (offset < data.Length)
                {
                    int copied = Math.Min(_frame.Length - _count, data.Length - offset);
                    Array.Copy(data, offset, _frame, _count, copied);
                    _count += copied;
                    offset += copied;

                    if (_count == _frame.Length)
                    {
                        emit?.Invoke(_frame, _channels, _sampleRate);
                        _count = 0;
                    }
                }
            }
        }

        internal void Flush(Action<float[], int, int> emit)
        {
            lock (_sync)
                FlushLocked(emit);
        }

        internal void Clear()
        {
            lock (_sync)
            {
                _count = 0;
                _channels = 0;
                _sampleRate = 0;
                _frame = null;
            }
        }

        private void PrepareFormat(int channels, int sampleRate, Action<float[], int, int> emit)
        {
            if (_frame != null && channels == _channels && sampleRate == _sampleRate)
                return;

            FlushLocked(emit);
            _channels = channels;
            _sampleRate = sampleRate;
            int samplesPerChannel = Math.Max(1, sampleRate / 100);
            _frame = new float[checked(samplesPerChannel * channels)];
        }

        private void FlushLocked(Action<float[], int, int> emit)
        {
            if (_frame == null || _count == 0)
                return;

            Array.Clear(_frame, _count, _frame.Length - _count);
            emit?.Invoke(_frame, _channels, _sampleRate);
            _count = 0;
        }
    }

    internal sealed class NativeFrameAlignedAudioProbe : MonoBehaviour
    {
        private int _sampleRate;

        internal event Action<float[], int, int> AudioRead;

        private void OnEnable()
        {
            UpdateSampleRate(deviceWasChanged: false);
            AudioSettings.OnAudioConfigurationChanged += UpdateSampleRate;
        }

        private void OnDisable() =>
            AudioSettings.OnAudioConfigurationChanged -= UpdateSampleRate;

        private void OnAudioFilterRead(float[] data, int channels) =>
            AudioRead?.Invoke(data, channels, _sampleRate);

        private void OnDestroy() => AudioRead = null;

        private void UpdateSampleRate(bool deviceWasChanged) =>
            _sampleRate = AudioSettings.outputSampleRate;
    }
}
