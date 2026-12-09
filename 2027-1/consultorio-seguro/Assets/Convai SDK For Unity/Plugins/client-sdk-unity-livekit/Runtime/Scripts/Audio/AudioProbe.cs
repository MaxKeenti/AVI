using System;
using System.Threading;
using UnityEngine;

namespace LiveKit
{
    // from https://github.com/Unity-Technologies/com.unity.webrtc
    /// <summary>
    /// Intercepts audio data and invokes the <see cref="AudioRead"/> event.
    /// </summary>
    internal class AudioProbe : MonoBehaviour
    {
        public delegate void OnAudioDelegate(float[] data, int channels, int sampleRate);
        // Event is called from the Unity audio thread
        public event OnAudioDelegate AudioRead;
        internal event Action PlaybackUpdate;
        private static int s_activeCallbacks;
        internal static bool AnyCallbackInFlight => Volatile.Read(ref s_activeCallbacks) != 0;
        internal static void EnterCallback() => Interlocked.Increment(ref s_activeCallbacks);
        internal static void ExitCallback() => Interlocked.Decrement(ref s_activeCallbacks);
        private int _sampleRate;
        private AudioSource _gainSource;
        private volatile float _sourceGain = 1f;


        internal float SourceGain => _sourceGain;

        // Unity applies source volume to the carrier before this filter. Cache it on the main
        // thread so a stream replacing that carrier can distinguish quiet playback from a lost carrier.
        internal void TrackSourceGain(AudioSource source)
        {
            _gainSource = source;
            LateUpdate();
        }

        private void LateUpdate()
        {
            if (_gainSource != null) _sourceGain = _gainSource.mute ? 0f : _gainSource.volume;
            PlaybackUpdate?.Invoke();
        }


        private volatile bool _clearAfterInvocation = false;
        private volatile bool _silenceUntilReady = false;

        /// <summary>
        /// Once called, the audio data will be cleared after each invocation of
        /// the <see cref="AudioRead"/> event.
        /// </summary>
        public void ClearAfterInvocation()
        {
            _clearAfterInvocation = true;
        }

        /// <summary>
        /// Outputs silence instead of passing the source's own signal through while no sample
        /// rate is cached and <see cref="AudioRead"/> cannot run yet.
        /// </summary>
        public void SilenceUntilReady()
        {
            _silenceUntilReady = true;
        }

        void OnEnable()
        {
            OnAudioConfigurationChanged(false);
            AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;
        }

        void OnDisable()
        {
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
        }

        void OnAudioConfigurationChanged(bool deviceWasChanged)
        {
            _sampleRate = AudioSettings.outputSampleRate;
        }

        void OnAudioFilterRead(float[] data, int channels)
        {
            EnterCallback();
            try
            {
                // Called by Unity on the Audio thread. In edit mode Unity delivers this callback
                // without running OnEnable, so no sample rate is cached yet; consumers would build
                // zero-sample frames from it.
                if (_sampleRate > 0)
                    AudioRead?.Invoke(data, channels, _sampleRate);
                else if (_silenceUntilReady)
                    data.AsSpan().Clear();
                if (_clearAfterInvocation) data.AsSpan().Clear();
            }
            finally
            {
                ExitCallback();
            }
        }

        private void OnDestroy()
        {
            AudioRead = null;
            PlaybackUpdate = null;
        }
    }
}
