using System;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Networking.Tracks;
using LiveKit;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Convai.Transport.WebGL
{
    /// <summary>
    ///     WebGL implementation of <see cref="IMicrophoneSource" />.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         On WebGL, microphone access is handled through the browser's getUserMedia API.
    ///         This is a placeholder/marker class that represents the microphone source.
    ///         The actual capture is managed by the LiveKit WebGL SDK internally when
    ///         SetMicrophoneEnabled(true) is called on the LocalParticipant.
    ///     </para>
    ///     <para>
    ///         Key differences from NativeMicrophoneSource:
    ///         <list type="bullet">
    ///             <item>
    ///                 <description>Requires user gesture to access microphone</description>
    ///             </item>
    ///             <item>
    ///                 <description>Browser prompts for permission</description>
    ///             </item>
    ///             <item>
    ///                 <description>Device selection is limited to browser capabilities</description>
    ///             </item>
    ///         </list>
    ///     </para>
    /// </remarks>
    internal sealed class WebGLMicrophoneSource : IMicrophoneSource, IMicrophoneLevelProbe
    {
        #region Constructor

        /// <summary>
        ///     Creates a new WebGL microphone source.
        /// </summary>
        /// <param name="deviceName">The device name (for reference only on WebGL).</param>
        /// <param name="deviceIndex">The device index (for reference only on WebGL).</param>
        public WebGLMicrophoneSource(string deviceName = null, int deviceIndex = 0)
        {
            Name = deviceName ?? "default";
            DeviceIndex = deviceIndex;
        }

        #endregion

        #region IDisposable

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            StopCapture();
            ReleaseLevelProbe();
            GC.SuppressFinalize(this);
        }

        #endregion

        #region Private Fields

        private bool _isCapturing;
        private bool _isMuted;
        private bool _disposed;
        private int _levelProbeId;

        #endregion

        #region IAudioSource Properties

        /// <inheritdoc />
        public string Name { get; }

        /// <inheritdoc />
        public bool IsCapturing => _isCapturing && !_disposed;

        #endregion

        #region IMicrophoneSource Properties

        /// <inheritdoc />
        public string DeviceName => Name;

        /// <inheritdoc />
        public int DeviceIndex { get; }

        /// <inheritdoc />
        public event Action<IMicrophoneSource, MicrophoneSessionInvalidationReason> SessionInvalidated
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        /// <remarks>
        ///     The browser captures the audio, so muting here only takes effect through
        ///     <see cref="MuteChanged" />, which the published track follows.
        /// </remarks>
        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                if (_isMuted == value) return;
                _isMuted = value;
                MuteChanged?.Invoke(value);
            }
        }

        /// <summary>Raised when <see cref="IsMuted" /> changes.</summary>
        internal event Action<bool> MuteChanged;

        /// <inheritdoc />
        public bool EnableAcousticEchoCancellation { get; set; }

        #endregion

        #region IMicrophoneLevelProbe

        /// <inheritdoc />
        /// <remarks>
        ///     True once <see cref="AttachLevelProbe" /> has bound the browser-side analyser, which only
        ///     happens in a WebGL player.
        /// </remarks>
        public bool IsLevelAvailable => _levelProbeId != 0 && !_disposed;

        /// <inheritdoc />
        /// <remarks>
        ///     Measured by the browser on the published microphone track, which carries the browser's own
        ///     echo cancellation and noise suppression. A muted track delivers silence and reads 0.
        /// </remarks>
        public float ReadLevel()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (!IsLevelAvailable) return 0f;
            return ConvaiWebGLMicrophoneLevel_Read(_levelProbeId, out float level) != 0 ? level : 0f;
#else
            return 0f;
#endif
        }

        /// <summary>
        ///     Binds a browser-side analyser to <paramref name="participant" />'s microphone, once the
        ///     microphone is enabled. The analyser follows the participant's current microphone track, so
        ///     a track the browser replaces (a device change) keeps being measured.
        /// </summary>
        internal void AttachLevelProbe(LocalParticipant participant)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (_disposed || participant == null || _levelProbeId != 0) return;
            _levelProbeId = ConvaiWebGLMicrophoneLevel_Create(participant.NativeHandle.DangerousGetHandle());
#endif
        }

        private void ReleaseLevelProbe()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (_levelProbeId != 0)
                ConvaiWebGLMicrophoneLevel_Dispose(_levelProbeId);
#endif
            _levelProbeId = 0;
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern int ConvaiWebGLMicrophoneLevel_Create(IntPtr participantPtr);

        [DllImport("__Internal")]
        private static extern int ConvaiWebGLMicrophoneLevel_Read(int probeId, out float level);

        [DllImport("__Internal")]
        private static extern void ConvaiWebGLMicrophoneLevel_Dispose(int probeId);
#endif

        #endregion

        #region IAudioSource Methods

        /// <inheritdoc />
        /// <remarks>
        ///     On WebGL, this marks the source as "capturing" but actual capture is started
        ///     through the LiveKit SDK's SetMicrophoneEnabled(true) method.
        /// </remarks>
        public void StartCapture()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WebGLMicrophoneSource));

            if (_isCapturing)
            {
                ConvaiLogger.Warning("Capture is already started.", LogCategory.Audio);
                return;
            }

            _isCapturing = true;
            ConvaiLogger.Info("Microphone capture marked as started. " +
                              "Actual capture is managed by the LiveKit WebGL SDK.",
                LogCategory.Audio);
        }

        /// <inheritdoc />
        public void StopCapture()
        {
            if (!_isCapturing) return;

            _isCapturing = false;
            ConvaiLogger.Info("Microphone capture marked as stopped.", LogCategory.Audio);
        }

        #endregion
    }
}
