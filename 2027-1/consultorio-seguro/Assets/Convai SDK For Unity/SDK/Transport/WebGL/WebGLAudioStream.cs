using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AOT;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Audio;
using LiveKit;
using UnityEngine;

namespace Convai.Transport.WebGL
{
    /// <summary>
    ///     WebGL remote audio playback stream, created by <see cref="WebGLAudioStreamFactory" />.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         On WebGL, audio is played through browser HTML audio elements rather than Unity's audio system.
    ///     </para>
    /// </remarks>
    internal sealed class WebGLAudioStream : IDisposable, IAudioPlaybackStateSource,
        IAudioMediaTimelineSnapshotSource, IBargeInPlaybackControl, IPlaybackMuteControl, IPlaybackVolumeControl,
        IAudioOutputLevelSource
    {
        internal static Func<RemoteTrack, IEnumerable<HTMLMediaElement>> TrackElementsReader = ReadTrackElements;
        internal static Func<RemoteTrack, HTMLMediaElement> TrackAttacher = AttachTrack;
        internal static Func<HTMLAudioElement, bool> ElementPlayingEvaluator = IsElementPlaying;
        internal static Action<HTMLAudioElement, bool> ElementMutedSetter = SetElementMuted;
        internal static Action<HTMLAudioElement, float> ElementVolumeSetter = SetElementVolume;
        internal static Func<HTMLAudioElement, int> TimingProbeCreator = CreateTimingProbe;
        internal static Action<int, HTMLAudioElement> TimingProbeElementUpdater = UpdateTimingProbeElement;
        internal static Func<int, AudioMediaTimelineSnapshot?> TimingProbeReader = ReadTimingProbe;
        internal static Func<int, float?> TimingProbeLevelReader = ReadTimingProbeLevel;
        internal static Action<int> TimingProbeDisposer = DisposeTimingProbe;
        internal static Action<int, float, float> TimingProbeGainSetter = SetTimingProbeGain;
        internal static Action<int, float> TimingProbeBaseVolumeSetter = SetTimingProbeBaseVolume;
        internal static Action TimingContextResumer = ResumeTimingContextInternal;
        internal static Func<int> FrameCounter = CurrentFrame;
        private static readonly Dictionary<IntPtr, WeakReference<WebGLAudioStream>> s_streamsByElement = new();
        private static readonly object s_streamsByElementLock = new();

        #region Constructor

        /// <summary>
        ///     Creates a new WebGL audio stream.
        /// </summary>
        /// <param name="track">The remote track to stream audio from.</param>
        public WebGLAudioStream(RemoteTrack track)
        {
            _track = track ?? throw new ArgumentNullException(nameof(track));
        }

        #endregion

        #region IDisposable

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed) return;

            TeardownPlaybackTracking();
            Detach();
            _disposed = true;
            GC.SuppressFinalize(this);
        }

        #endregion

        private sealed class ElementRegistration
        {
            public ElementRegistration(HTMLAudioElement element, JSRef playingListener, JSRef pauseListener,
                JSRef endedListener)
            {
                Element = element;
                PlayingListener = playingListener;
                PauseListener = pauseListener;
                EndedListener = endedListener;
            }

            public HTMLAudioElement Element { get; }
            public JSRef PlayingListener { get; }
            public JSRef PauseListener { get; }
            public JSRef EndedListener { get; }
        }

        #region Playback Events

        public event Action PlaybackStarted
        {
            add
            {
                bool wasTrackingInitialized = _playbackTrackingInitialized;
                _playbackStarted += value;
                EnsurePlaybackTrackingInitialized();

                if (ShouldInvokePlaybackStartedImmediately(wasTrackingInitialized, _playingElementHandles.Count))
                    value?.Invoke();
            }
            remove => _playbackStarted -= value;
        }

        public event Action PlaybackStopped
        {
            add
            {
                _playbackStopped += value;
                EnsurePlaybackTrackingInitialized();
            }
            remove => _playbackStopped -= value;
        }

        #endregion

        #region Private Fields

        private readonly RemoteTrack _track;
        private readonly HashSet<IntPtr> _playingElementHandles = new();
        private readonly Dictionary<IntPtr, ElementRegistration> _registeredElements = new();
        private bool _isActive;
        private bool _disposed;
        private bool _playbackMuted;
        private float? _playbackVolume;
        private bool _playbackTrackingInitialized;
        private int _timingProbeId;
        private IntPtr _timingElementHandle;
        private int _timingSnapshotFrame;
        private bool _timingSnapshotCached;
        private bool _timingSnapshotValid;
        private AudioMediaTimelineSnapshot _timingSnapshot;
        private int _levelFrame;
        private bool _levelCached;
        private float? _level;
        private Action _playbackStarted;
        private Action _playbackStopped;

        // The volume an audio element has before anything sets one.
        private const float UnsetElementVolume = 1f;

        #endregion

        #region Properties

        internal bool IsActive => _isActive && !_disposed;

        bool IAudioMediaTimelineSnapshotSource.TryGetAudioMediaTimelineSnapshot(
            out AudioMediaTimelineSnapshot snapshot)
        {
            snapshot = default;
            if (_disposed || _timingProbeId == 0) return false;

            int currentFrame = Time.frameCount;
            // The first WebGL timing read creates/resumes a cold analyser graph. Do not let a
            // signal-less snapshot hide analyser readiness or first speech onset for the rest of
            // that Unity frame. Once the first signal is known, normal per-frame caching resumes.
            if (_timingSnapshotCached &&
                _timingSnapshotFrame == currentFrame &&
                _timingSnapshot.HasSignalStart)
            {
                snapshot = _timingSnapshot;
                return _timingSnapshotValid;
            }

            AudioMediaTimelineSnapshot? value = TimingProbeReader?.Invoke(_timingProbeId);
            _timingSnapshotFrame = currentFrame;
            _timingSnapshotCached = true;
            _timingSnapshotValid = value.HasValue && value.Value.IsValid;
            _timingSnapshot = _timingSnapshotValid ? value.Value : default;
            if (!_timingSnapshotValid) return false;

            snapshot = _timingSnapshot;
            return true;
        }

        void IBargeInPlaybackControl.Duck(float targetGain, float durationSeconds) =>
            ApplyPlaybackGain(targetGain, durationSeconds);

        void IBargeInPlaybackControl.CommitInterruption(float durationSeconds) =>
            ApplyPlaybackGain(0f, durationSeconds);

        bool IBargeInPlaybackControl.Restore(float durationSeconds)
        {
            ApplyPlaybackGain(1f, durationSeconds);

            // Browser media elements remain active while their gain is at zero, so
            // there may be no new HTML "playing" event when the gain is restored.
            return !_disposed && _playingElementHandles.Count > 0;
        }

        /// <remarks>
        ///     Mutes every element the track plays through, including one attached before this stream
        ///     existed, and each element attached later. The <c>muted</c> flag is separate from the
        ///     volume the barge-in envelope writes, so the two never overwrite each other.
        /// </remarks>
        void IPlaybackMuteControl.SetPlaybackMuted(bool muted)
        {
            if (_disposed) return;

            _playbackMuted = muted;
            ApplyElementMuted();
            _levelCached = false;
        }

        /// <remarks>
        ///     Sets the volume of every element the track plays through, and of each element attached
        ///     later. The element that carries the barge-in envelope gets it as the envelope's base
        ///     volume, so a duck scales it and a restore returns to it. Until a volume is set, the
        ///     elements keep the volume the page gave them. A volume of 0 also sets the elements'
        ///     <c>muted</c> flag, because a browser that does not let a page set media volume (iOS
        ///     Safari) would otherwise keep playing; the flag is lifted only when neither a mute nor a
        ///     volume of 0 asks for it.
        /// </remarks>
        void IPlaybackVolumeControl.SetPlaybackVolume(float volume)
        {
            if (_disposed || float.IsNaN(volume)) return;

            bool wasMuted = IsElementMuted;
            _playbackVolume = Mathf.Clamp01(volume);
            foreach (ElementRegistration registration in _registeredElements.Values)
                ApplyPlaybackVolume(registration.Element);
            if (IsElementMuted != wasMuted)
                ApplyElementMuted();
            _levelCached = false;
        }

        /// <summary>One answer for the elements' <c>muted</c> flag, so its two reasons cannot undo each other.</summary>
        private bool IsElementMuted => _playbackMuted || _playbackVolume == 0f;

        private void ApplyElementMuted()
        {
            bool muted = IsElementMuted;
            foreach (ElementRegistration registration in _registeredElements.Values)
                ElementMutedSetter?.Invoke(registration.Element, muted);
        }

        /// <remarks>
        ///     True while the browser can measure: the timing probe is bound to an element the track
        ///     plays through and its analyser runs, which takes a WebGL player, Web Audio and an audio
        ///     context the page has been allowed to start.
        /// </remarks>
        bool IAudioOutputLevelSource.IsOutputLevelAvailable => ReadLevelOncePerFrame().HasValue;

        /// <remarks>
        ///     Measured by the browser on the stream the element plays, through the analyser lip sync
        ///     timing already runs, and scaled by the element's volume, which carries the playback
        ///     volume and the barge-in duck. A muted or paused element reads 0.
        /// </remarks>
        float IAudioOutputLevelSource.ReadOutputLevel() => ReadLevelOncePerFrame() ?? 0f;

        /// <summary>
        ///     The browser's reading, or null while it cannot measure. Availability and level are one
        ///     call into the page, so both are answered from one read per frame; a mute, a volume or a
        ///     duck set in that frame asks for a new one.
        /// </summary>
        private float? ReadLevelOncePerFrame()
        {
            if (_disposed || _timingProbeId == 0) return null;

            int currentFrame = FrameCounter();
            if (_levelCached && _levelFrame == currentFrame) return _level;

            _level = TimingProbeLevelReader?.Invoke(_timingProbeId);
            _levelFrame = currentFrame;
            _levelCached = true;
            return _level;
        }

        #endregion

        #region Attachment

        /// <remarks>
        ///     On WebGL, audio cannot be attached to a Unity AudioSource, so <paramref name="target" /> is
        ///     ignored and audio plays through browser HTML audio elements.
        ///     The stream plays through the element the track already has and attaches one only when
        ///     the track has none, so the voice is heard once and the barge-in envelope, which is
        ///     bound to a single element, shapes all of it.
        /// </remarks>
        internal void AttachToAudioSource(AudioSource target)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WebGLAudioStream));

            if (_isActive)
            {
                ConvaiLogger.Warning("Stream is already active.", LogCategory.Audio);
                return;
            }

            // The transport attaches an audio track when it is subscribed, so the track usually has
            // its element already. A second element would play the same voice again.
            EnsurePlaybackTrackingInitialized();
            if (_registeredElements.Count == 0)
                RegisterAttachedElement(TrackAttacher(_track));
            _isActive = true;
        }

        private void Detach()
        {
            if (!_isActive) return;

            _track.Detach();
            ClearRegisteredElements();
            _isActive = false;
        }

        #endregion

        #region Playback Tracking

        [MonoPInvokeCallback(typeof(JSNative.JSDelegate))]
        private static void OnHtmlAudioPlaying(IntPtr iptr)
        {
            using (var handle = new JSHandle(iptr, true))
            {
                if (!TryGetStream(handle.DangerousGetHandle(), out WebGLAudioStream stream))
                    return;

                stream.MarkElementPlaybackStarted(handle.DangerousGetHandle());
            }
        }

        [MonoPInvokeCallback(typeof(JSNative.JSDelegate))]
        private static void OnHtmlAudioStopped(IntPtr iptr)
        {
            using (var handle = new JSHandle(iptr, true))
            {
                if (!TryGetStream(handle.DangerousGetHandle(), out WebGLAudioStream stream))
                    return;

                stream.MarkElementPlaybackStopped(handle.DangerousGetHandle());
            }
        }

        private static bool TryGetStream(IntPtr elementHandle, out WebGLAudioStream stream)
        {
            lock (s_streamsByElementLock)
            {
                if (s_streamsByElement.TryGetValue(elementHandle, out WeakReference<WebGLAudioStream> reference) &&
                    reference.TryGetTarget(out stream) &&
                    stream != null)
                    return true;

                s_streamsByElement.Remove(elementHandle);
            }

            stream = null;
            return false;
        }

        private void EnsurePlaybackTrackingInitialized()
        {
            if (_disposed || _playbackTrackingInitialized)
                return;

            _playbackTrackingInitialized = true;
            _track.ElementAttached += OnTrackElementAttached;
            _track.ElementDetached += OnTrackElementDetached;

            foreach (HTMLMediaElement element in TrackElementsReader(_track))
                RegisterAttachedElement(element);

            if (_registeredElements.Count > 0)
                _isActive = true;
        }

        private void TeardownPlaybackTracking()
        {
            if (!_playbackTrackingInitialized)
                return;

            _track.ElementAttached -= OnTrackElementAttached;
            _track.ElementDetached -= OnTrackElementDetached;
            _playbackTrackingInitialized = false;
            ClearRegisteredElements();
        }

        private void OnTrackElementAttached(HTMLMediaElement element)
        {
            RegisterAttachedElement(element);
            _isActive = true;
        }

        private void OnTrackElementDetached(HTMLMediaElement element)
        {
            if (element == null)
                return;

            UnregisterElement(element.NativeHandle.DangerousGetHandle());
            _isActive = _registeredElements.Count > 0;
        }

        private void RegisterAttachedElement(HTMLMediaElement element)
        {
            var audioElement = element as HTMLAudioElement;
            if (audioElement == null)
                return;

            IntPtr elementHandle = audioElement.NativeHandle.DangerousGetHandle();
            if (_registeredElements.ContainsKey(elementHandle))
                return;

            lock (s_streamsByElementLock)
                s_streamsByElement[elementHandle] = new WeakReference<WebGLAudioStream>(this);

            JSRef playingListener =
                audioElement.AddEventListener("playing", OnHtmlAudioPlaying, audioElement.NativeHandle);
            JSRef pauseListener = audioElement.AddEventListener("pause", OnHtmlAudioStopped, audioElement.NativeHandle);
            JSRef endedListener = audioElement.AddEventListener("ended", OnHtmlAudioStopped, audioElement.NativeHandle);
            _registeredElements[elementHandle] =
                new ElementRegistration(audioElement, playingListener, pauseListener, endedListener);
            if (IsElementMuted)
                ElementMutedSetter?.Invoke(audioElement, true);
            // Before the timing probe can adopt the element: the probe reads the element's volume as
            // the base volume of its barge-in envelope.
            if (_playbackVolume.HasValue)
                ElementVolumeSetter?.Invoke(audioElement, _playbackVolume.Value);

            if (_timingElementHandle == IntPtr.Zero)
                ConfigureTimingProbe(audioElement);
            SyncPlaybackState(audioElement);
        }

        private void SyncPlaybackState(HTMLAudioElement audioElement)
        {
            IntPtr elementHandle = audioElement.NativeHandle.DangerousGetHandle();
            if (ElementPlayingEvaluator(audioElement))
                MarkElementPlaybackStarted(elementHandle);
            else
                MarkElementPlaybackStopped(elementHandle);
        }

        private void ClearRegisteredElements()
        {
            var elementHandles = new IntPtr[_registeredElements.Count];
            _registeredElements.Keys.CopyTo(elementHandles, 0);

            foreach (IntPtr elementHandle in elementHandles)
                UnregisterElement(elementHandle);
        }

        private void UnregisterElement(IntPtr elementHandle)
        {
            if (!_registeredElements.TryGetValue(elementHandle, out ElementRegistration registration))
                return;

            registration.Element.RemoveEventListener("playing", registration.PlayingListener);
            registration.Element.RemoveEventListener("pause", registration.PauseListener);
            registration.Element.RemoveEventListener("ended", registration.EndedListener);
            _registeredElements.Remove(elementHandle);

            if (_timingElementHandle == elementHandle)
                SelectReplacementTimingElement();

            // After the timing probe has let go of the element, which leaves it at the stream's
            // volume. The browser client keeps a detached audio element and hands it to the next
            // track that attaches, resetting its muted flag but not its volume: an element left at
            // this stream's volume would play another voice at it.
            if (_playbackVolume.HasValue)
                ElementVolumeSetter?.Invoke(registration.Element, UnsetElementVolume);

            lock (s_streamsByElementLock)
                s_streamsByElement.Remove(elementHandle);

            MarkElementPlaybackStopped(elementHandle);
        }

        private void ConfigureTimingProbe(HTMLAudioElement audioElement)
        {
            if (audioElement == null) return;

            IntPtr elementHandle = audioElement.NativeHandle.DangerousGetHandle();
            if (_timingProbeId == 0)
            {
                _timingProbeId = TimingProbeCreator?.Invoke(audioElement) ?? 0;
                if (_timingProbeId == 0) return;
            }
            else if (_timingElementHandle != elementHandle)
            {
                TimingProbeElementUpdater?.Invoke(_timingProbeId, audioElement);
            }

            _timingElementHandle = elementHandle;
            _timingSnapshotCached = false;
            _levelCached = false;
        }

        private void SelectReplacementTimingElement()
        {
            _timingElementHandle = IntPtr.Zero;
            _timingSnapshotCached = false;
            foreach (ElementRegistration registration in _registeredElements.Values)
            {
                ConfigureTimingProbe(registration.Element);
                return;
            }

            if (_timingProbeId == 0) return;

            TimingProbeDisposer?.Invoke(_timingProbeId);
            _timingProbeId = 0;
        }

        private void MarkElementPlaybackStarted(IntPtr elementHandle)
        {
            if (_disposed || !_registeredElements.ContainsKey(elementHandle))
                return;

            _timingSnapshotCached = false;
            if (!_playingElementHandles.Add(elementHandle))
                return;

            if (_playingElementHandles.Count != 1)
                return;
            _playbackStarted?.Invoke();
        }

        private void MarkElementPlaybackStopped(IntPtr elementHandle)
        {
            _timingSnapshotCached = false;
            if (!_playingElementHandles.Remove(elementHandle))
                return;

            if (_playingElementHandles.Count != 0)
                return;
            _playbackStopped?.Invoke();
        }

        private static bool IsElementPlaying(HTMLAudioElement audioElement)
        {
            JSNative.PushString("paused");
            bool isPaused = JSNative.GetBoolean(JSNative.GetProperty(audioElement.NativeHandle));
            if (isPaused)
                return false;

            JSNative.PushString("ended");
            bool isEnded = JSNative.GetBoolean(JSNative.GetProperty(audioElement.NativeHandle));
            return !isEnded;
        }

        private static IEnumerable<HTMLMediaElement> ReadTrackElements(RemoteTrack track) => track.AttachedElements;

        private static HTMLMediaElement AttachTrack(RemoteTrack track) => track.Attach();

        private static void SetElementMuted(HTMLAudioElement audioElement, bool muted)
        {
            JSNative.PushString("muted");
            JSNative.PushBoolean(muted);
            JSNative.SetProperty(audioElement.NativeHandle);
        }

        private void ApplyPlaybackVolume(HTMLAudioElement audioElement)
        {
            // The barge-in envelope writes the timing element's volume as base volume times gain, so
            // a volume written to that element directly would be overwritten by the envelope's next
            // step and forgotten by its restore.
            if (_timingProbeId != 0 && audioElement.NativeHandle.DangerousGetHandle() == _timingElementHandle)
                TimingProbeBaseVolumeSetter?.Invoke(_timingProbeId, _playbackVolume.Value);
            else
                ElementVolumeSetter?.Invoke(audioElement, _playbackVolume.Value);
        }

        private static void SetElementVolume(HTMLAudioElement audioElement, float volume) =>
            audioElement.Volume = volume;

        internal static bool ShouldInvokePlaybackStartedImmediately(bool wasTrackingInitialized,
            int playingElementCount) =>
            wasTrackingInitialized && playingElementCount > 0;

        internal static void ResumeTimingContext() => TimingContextResumer?.Invoke();

        internal static void ResetTestHooks()
        {
            TrackElementsReader = ReadTrackElements;
            TrackAttacher = AttachTrack;
            ElementPlayingEvaluator = IsElementPlaying;
            ElementMutedSetter = SetElementMuted;
            ElementVolumeSetter = SetElementVolume;
            TimingProbeCreator = CreateTimingProbe;
            TimingProbeElementUpdater = UpdateTimingProbeElement;
            TimingProbeReader = ReadTimingProbe;
            TimingProbeLevelReader = ReadTimingProbeLevel;
            TimingProbeDisposer = DisposeTimingProbe;
            TimingProbeGainSetter = SetTimingProbeGain;
            TimingProbeBaseVolumeSetter = SetTimingProbeBaseVolume;
            TimingContextResumer = ResumeTimingContextInternal;
            FrameCounter = CurrentFrame;
        }

        private static int CurrentFrame() => Time.frameCount;

        private void ApplyPlaybackGain(float targetGain, float durationSeconds)
        {
            if (_disposed || _timingProbeId == 0)
                return;

            TimingProbeGainSetter?.Invoke(
                _timingProbeId,
                Mathf.Clamp01(targetGain),
                Mathf.Max(0f, durationSeconds));
            _levelCached = false;
        }

        private static int CreateTimingProbe(HTMLAudioElement element)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return ConvaiWebGLAudioTiming_Create(element.NativeHandle.DangerousGetHandle());
#else
            return 0;
#endif
        }

        private static void UpdateTimingProbeElement(int probeId, HTMLAudioElement element)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            ConvaiWebGLAudioTiming_SetElement(probeId, element.NativeHandle.DangerousGetHandle());
#endif
        }

        private static AudioMediaTimelineSnapshot? ReadTimingProbe(int probeId)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            int read = ConvaiWebGLAudioTiming_Read(
                probeId,
                out double positionSeconds,
                out double signalStartSeconds,
                out int signalGeneration,
                out int discontinuityGeneration,
                out int playbackState,
                out int analyserAvailable,
                out int stallCount,
                out int elementReplacementCount,
                out int signalActive);
            if (read == 0) return null;

            var state = playbackState >= (int)AudioTimelinePlaybackState.Idle &&
                        playbackState <= (int)AudioTimelinePlaybackState.Disposed
                ? (AudioTimelinePlaybackState)playbackState
                : AudioTimelinePlaybackState.Idle;
            return new AudioMediaTimelineSnapshot(
                positionSeconds,
                state,
                signalStartSeconds,
                signalGeneration,
                discontinuityGeneration,
                analyserAvailable != 0,
                stallCount,
                elementReplacementCount,
                signalActive != 0);
#else
            return null;
#endif
        }

        private static float? ReadTimingProbeLevel(int probeId)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return ConvaiWebGLAudioTiming_ReadLevel(probeId, out float level) != 0 ? level : (float?)null;
#else
            return null;
#endif
        }

        private static void DisposeTimingProbe(int probeId)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            ConvaiWebGLAudioTiming_Dispose(probeId);
#endif
        }

        private static void SetTimingProbeGain(int probeId, float targetGain, float durationSeconds)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            ConvaiWebGLAudioTiming_SetGain(
                probeId,
                Mathf.Clamp01(targetGain),
                Mathf.Max(0f, durationSeconds) * 1000f);
#endif
        }

        private static void SetTimingProbeBaseVolume(int probeId, float volume)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            ConvaiWebGLAudioTiming_SetBaseVolume(probeId, Mathf.Clamp01(volume));
#endif
        }

        private static void ResumeTimingContextInternal()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            ConvaiWebGLAudioTiming_ResumeContext();
#endif
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern void ConvaiWebGLAudioTiming_ResumeContext();

        [DllImport("__Internal")]
        private static extern int ConvaiWebGLAudioTiming_Create(IntPtr elementPtr);

        [DllImport("__Internal")]
        private static extern void ConvaiWebGLAudioTiming_SetElement(int probeId, IntPtr elementPtr);

        [DllImport("__Internal")]
        private static extern int ConvaiWebGLAudioTiming_Read(
            int probeId,
            out double positionSeconds,
            out double signalStartSeconds,
            out int signalGeneration,
            out int discontinuityGeneration,
            out int playbackState,
            out int analyserAvailable,
            out int stallCount,
            out int elementReplacementCount,
            out int signalActive);

        [DllImport("__Internal")]
        private static extern int ConvaiWebGLAudioTiming_ReadLevel(int probeId, out float level);

        [DllImport("__Internal")]
        private static extern void ConvaiWebGLAudioTiming_SetGain(
            int probeId,
            float targetGain,
            float durationMilliseconds);

        [DllImport("__Internal")]
        private static extern void ConvaiWebGLAudioTiming_SetBaseVolume(int probeId, float volume);

        [DllImport("__Internal")]
        private static extern void ConvaiWebGLAudioTiming_Dispose(int probeId);
#endif

        #endregion
    }
}
