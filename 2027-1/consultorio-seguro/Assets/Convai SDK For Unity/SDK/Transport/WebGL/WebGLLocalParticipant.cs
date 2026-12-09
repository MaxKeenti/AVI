using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Tracks;
using LiveKit;
using UnityEngine;
using VideoCodec = Convai.Runtime.Networking.Tracks.VideoCodec;

namespace Convai.Transport.WebGL
{
    /// <summary>
    ///     WebGL implementation of <see cref="ILocalParticipant" /> wrapping the LiveKit WebGL LocalParticipant.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Key differences from NativeLocalParticipant:
    ///         <list type="bullet">
    ///             <item>
    ///                 <description>Uses coroutines instead of async/await for publishing operations</description>
    ///             </item>
    ///             <item>
    ///                 <description>Microphone operations require user gesture context</description>
    ///             </item>
    ///             <item>
    ///                 <description>Video track publishing has browser-specific constraints</description>
    ///             </item>
    ///         </list>
    ///     </para>
    /// </remarks>
    internal class WebGLLocalParticipant : ILocalParticipant
    {
        #region Constructor

        /// <summary>
        ///     Creates a new WebGL local participant wrapper.
        /// </summary>
        /// <param name="participant">The LiveKit local participant to wrap.</param>
        /// <param name="coroutineRunner">MonoBehaviour for running coroutines.</param>
        public WebGLLocalParticipant(LocalParticipant participant, MonoBehaviour coroutineRunner)
        {
            UnderlyingParticipant = participant ?? throw new ArgumentNullException(nameof(participant));
            _coroutineRunner = coroutineRunner ?? throw new ArgumentNullException(nameof(coroutineRunner));
        }

        #endregion

        #region ILocalParticipant Properties

        /// <inheritdoc />
        public IReadOnlyList<ILocalTrack> LocalTracks => _localTracks;

        #endregion

        #region Private Fields

        private readonly List<ILocalTrack> _localTracks = new();
        private readonly MonoBehaviour _coroutineRunner;

        #endregion

        #region IParticipant Properties

        /// <inheritdoc />
        public string Sid => UnderlyingParticipant.Sid;

        /// <inheritdoc />
        public string Identity => UnderlyingParticipant.Identity;

        /// <inheritdoc />
        public string Name => UnderlyingParticipant.Name;

        /// <inheritdoc />
        public ParticipantMetadata Metadata => new(
            UnderlyingParticipant.Metadata,
            UnderlyingParticipant.Name
        );

        #endregion

        #region ILocalParticipant Events

        /// <inheritdoc />
        public event Action<ILocalTrack> TrackPublished;

        /// <inheritdoc />
        public event Action<ILocalTrack> TrackUnpublished;

        #endregion

        /// <summary>
        ///     Stops every published microphone track from following its source, for a room that ends without
        ///     unpublishing, so a later mute change cannot reach a closed browser track.
        /// </summary>
        internal void DetachMuteSyncs()
        {
            foreach (ILocalTrack track in _localTracks)
            {
                if (track is WebGLLocalAudioTrack audioTrack) audioTrack.DetachMuteSync();
            }
        }

        #region ILocalParticipant Methods

        /// <inheritdoc />
        /// <remarks>
        ///     On WebGL, this requires a user gesture context (e.g., button click).
        ///     Audio publishing uses the browser's getUserMedia API.
        /// </remarks>
        public Task<ILocalAudioTrack> PublishAudioTrackAsync(
            IAudioSource source,
            AudioPublishOptions options = default,
            CancellationToken ct = default)
        {
            // On WebGL, we typically use SetMicrophoneEnabled instead of publishing a custom source
            // The WebGL SDK manages the microphone track internally
            var tcs = new TaskCompletionSource<ILocalAudioTrack>();
            _coroutineRunner.StartCoroutine(PublishAudioTrackCoroutine(source, options, tcs, ct));
            return tcs.Task;
        }

        private IEnumerator PublishAudioTrackCoroutine(
            IAudioSource source,
            AudioPublishOptions options,
            TaskCompletionSource<ILocalAudioTrack> tcs,
            CancellationToken ct)
        {
            // For WebGL, we use SetMicrophoneEnabled which handles getUserMedia internally
            JSPromise<LocalTrackPublication> micPromise = UnderlyingParticipant.SetMicrophoneEnabled(true);

            while (!micPromise.IsDone)
            {
                if (ct.IsCancellationRequested)
                {
                    tcs.TrySetCanceled(ct);
                    yield break;
                }

                yield return null;
            }

            if (micPromise.IsError)
            {
                tcs.TrySetException(WebGLMicrophoneFailure.FromRejectedCapture(micPromise));
                yield break;
            }

            // The browser owns the samples, so the level is measured there, on the track just enabled.
            (source as WebGLMicrophoneSource)?.AttachLevelProbe(UnderlyingParticipant);

            // Create a wrapper for the WebGL audio track
            var wrapper = new WebGLLocalAudioTrack(source);
            LocalTrack browserTrack = micPromise.ResolveValue?.Track;
            if (source is WebGLMicrophoneSource microphone && browserTrack != null)
            {
                wrapper.AttachMuteSync(new WebGLMicrophoneMuteSync(
                    microphone,
                    muted => StartTrackMute(browserTrack, muted),
                    routine => _coroutineRunner.StartCoroutine(routine)));
            }

            _localTracks.Add(wrapper);
            TrackPublished?.Invoke(wrapper);

            tcs.TrySetResult(wrapper);
        }

        private static Func<bool?> StartTrackMute(LocalTrack track, bool muted)
        {
            JSPromise<LocalTrack> promise = muted ? track.Mute() : track.Unmute();
            return () =>
            {
                if (!promise.IsDone) return null;
                if (!promise.IsError) return true;

                ConvaiLogger.Warning(
                    $"[WebGLLocalParticipant] Could not {(muted ? "mute" : "unmute")} the microphone track: " +
                    (promise.RejectError?.Message ?? "unknown browser error"),
                    LogCategory.Audio);
                return false;
            };
        }

        /// <inheritdoc />
        /// <remarks>
        ///     Video publishing on WebGL uses browser APIs and may have limitations
        ///     compared to native platforms.
        /// </remarks>
        public Task<ILocalVideoTrack> PublishVideoTrackAsync(
            IVideoSource source,
            VideoPublishOptions options = default,
            CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<ILocalVideoTrack>();
            _coroutineRunner.StartCoroutine(PublishVideoTrackCoroutine(source, options, tcs, ct));
            return tcs.Task;
        }

        private IEnumerator PublishVideoTrackCoroutine(
            IVideoSource source,
            VideoPublishOptions options,
            TaskCompletionSource<ILocalVideoTrack> tcs,
            CancellationToken ct)
        {
            bool isScreenShare = options.Source == VideoTrackSource.ScreenShare;

            if (source is IWebGLMediaStreamTrackSource canvasSource)
            {
                MediaStreamTrack mediaStreamTrack = canvasSource.MediaStreamTrack;
                if (mediaStreamTrack == null)
                {
                    tcs.TrySetException(new InvalidOperationException(
                        "WebGL canvas source does not have an active MediaStreamTrack. StartCapture() must succeed before publishing."));
                    yield break;
                }

                JSPromise<LocalTrackPublication> publishPromise = UnderlyingParticipant.PublishTrack(
                    mediaStreamTrack,
                    BuildTrackPublishOptions(source, options));

                // A cancelled caller is answered at once. The browser goes on publishing, and the wait with it,
                // so that a track it still publishes is unpublished: nothing here would own it.
                yield return WebGLPublishWait.Run(
                    () => publishPromise.IsDone ? !publishPromise.IsError : (bool?)null,
                    ct,
                    onSettled: published =>
                    {
                        if (!published)
                        {
                            tcs.TrySetException(
                                new InvalidOperationException("Failed to publish WebGL canvas video track"));
                            return;
                        }

                        LocalTrackPublication publication = publishPromise.ResolveValue;
                        WebGLLocalVideoTrack canvasWrapper = new(
                            source,
                            isScreenShare,
                            mediaStreamTrack,
                            publication?.TrackSid);
                        _localTracks.Add(canvasWrapper);
                        TrackPublished?.Invoke(canvasWrapper);

                        tcs.TrySetResult(canvasWrapper);
                    },
                    onCancelled: () => tcs.TrySetCanceled(ct),
                    retireLatePublication: () => UnderlyingParticipant.UnpublishTrack(mediaStreamTrack, true));
                yield break;
            }

            JSPromise<LocalTrackPublication> promise = isScreenShare
                ? UnderlyingParticipant.SetScreenShareEnabled(true)
                : UnderlyingParticipant.SetCameraEnabled(true);

            while (!promise.IsDone)
            {
                if (ct.IsCancellationRequested)
                {
                    tcs.TrySetCanceled(ct);
                    yield break;
                }

                yield return null;
            }

            if (promise.IsError)
            {
                tcs.TrySetException(new InvalidOperationException("Failed to enable video"));
                yield break;
            }

            LocalTrackPublication enabledPublication = promise.ResolveValue;
            WebGLLocalVideoTrack wrapper = new(source, isScreenShare, sid: enabledPublication?.TrackSid);
            _localTracks.Add(wrapper);
            TrackPublished?.Invoke(wrapper);

            tcs.TrySetResult(wrapper);
        }

        /// <inheritdoc />
        public Task UnpublishTrackAsync(ILocalTrack track, CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<bool>();
            _coroutineRunner.StartCoroutine(UnpublishTrackCoroutine(track, tcs, ct));
            return tcs.Task;
        }

        private IEnumerator UnpublishTrackCoroutine(
            ILocalTrack track,
            TaskCompletionSource<bool> tcs,
            CancellationToken ct)
        {
            if (track is WebGLLocalAudioTrack audioTrack)
            {
                audioTrack.DetachMuteSync();
                JSPromise<LocalTrackPublication> micPromise = UnderlyingParticipant.SetMicrophoneEnabled(false);

                while (!micPromise.IsDone)
                {
                    if (ct.IsCancellationRequested)
                    {
                        tcs.TrySetCanceled(ct);
                        yield break;
                    }

                    yield return null;
                }

                audioTrack.MarkUnpublished();
                _localTracks.Remove(track);
                TrackUnpublished?.Invoke(track);
            }
            else if (track is WebGLLocalVideoTrack videoTrack)
            {
                if (videoTrack.MediaStreamTrack != null)
                    UnderlyingParticipant.UnpublishTrack(videoTrack.MediaStreamTrack, true);
                else
                {
                    JSPromise promise;
                    if (videoTrack.IsScreenShare)
                        promise = UnderlyingParticipant.SetScreenShareEnabled(false);
                    else
                        promise = UnderlyingParticipant.SetCameraEnabled(false);

                    while (!promise.IsDone)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            tcs.TrySetCanceled(ct);
                            yield break;
                        }

                        yield return null;
                    }
                }

                videoTrack.MarkUnpublished();
                _localTracks.Remove(track);
                TrackUnpublished?.Invoke(track);
            }

            tcs.TrySetResult(true);
        }

        /// <inheritdoc />
        public void SetAudioMuted(bool muted)
        {
            foreach (ILocalAudioTrack track in _localTracks.OfType<ILocalAudioTrack>()) track.SetMuted(muted);
        }

        /// <inheritdoc />
        public void SetVideoMuted(bool muted)
        {
            foreach (ILocalVideoTrack track in _localTracks.OfType<ILocalVideoTrack>()) track.SetMuted(muted);
        }

        #endregion

        #region Helper Methods

        internal LocalParticipant UnderlyingParticipant { get; }

        private static TrackPublishOptions BuildTrackPublishOptions(IVideoSource source, VideoPublishOptions options)
        {
            return new TrackPublishOptions
            {
                Name = string.IsNullOrWhiteSpace(options.TrackName) ? source?.Name : options.TrackName,
                Source = ToLiveKitTrackSource(options.Source),
                Simulcast = options.Simulcast,
                VideoCodec = ToLiveKitVideoCodec(options.Codec),
                videoEncoding = new VideoEncoding
                {
                    MaxBitrate = options.MaxBitrate > 0 ? options.MaxBitrate : null,
                    MaxFramerate = options.MaxFrameRate > 0 ? options.MaxFrameRate : null
                }
            };
        }

        private static TrackSource ToLiveKitTrackSource(VideoTrackSource source)
        {
            return source switch
            {
                VideoTrackSource.Camera => TrackSource.Camera,
                VideoTrackSource.ScreenShare => TrackSource.ScreenShare,
                _ => TrackSource.Unknown
            };
        }

        private static LiveKit.VideoCodec ToLiveKitVideoCodec(VideoCodec codec)
        {
            return codec switch
            {
                VideoCodec.AV1 => LiveKit.VideoCodec.AV1,
                VideoCodec.H264 => LiveKit.VideoCodec.H264,
                VideoCodec.VP9 => LiveKit.VideoCodec.VP9,
                _ => LiveKit.VideoCodec.VP8
            };
        }

        #endregion
    }
}
