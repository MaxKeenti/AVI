using System;
using LiveKit;

namespace Convai.Transport.WebGL
{
    /// <summary>
    ///     The browser microphone of the connected room's local participant, as
    ///     <see cref="WebGLRealtimeTransport" /> drives it.
    /// </summary>
    /// <remarks>
    ///     Muting and releasing are different things in a browser. A muted microphone keeps its capture track
    ///     live: the device stays open, the browser is still capturing, and unmuting is immediate. A released
    ///     microphone is unpublished and its capture track stopped, so the browser captures nothing; enabling
    ///     it again asks the browser for the device again.
    /// </remarks>
    internal interface IWebGLMicrophoneControl
    {
        /// <summary>False when there is no room whose microphone could be driven.</summary>
        public bool IsAvailable { get; }

        /// <summary>
        ///     With true, publishes the microphone, or unmutes it when it is already published. With false, mutes
        ///     it and leaves the capture track live.
        /// </summary>
        public IWebGLMicrophoneRequest SetEnabled(bool enabled);

        /// <summary>
        ///     Unpublishes the microphone and stops its capture track. The track is stopped before this returns;
        ///     the request is done once the room has finished removing the publication. Done at once when nothing
        ///     is published.
        /// </summary>
        public IWebGLMicrophoneRequest Release();
    }

    /// <summary>A browser microphone operation, polled until it is done.</summary>
    internal interface IWebGLMicrophoneRequest
    {
        /// <summary>True once the browser has answered.</summary>
        public bool IsDone { get; }

        /// <summary>True when the browser refused; read after <see cref="IsDone" />.</summary>
        public bool IsError { get; }

        /// <summary>Why the browser refused, for a log line. Null unless <see cref="IsError" />.</summary>
        public string FailureMessage { get; }
    }

    /// <summary><see cref="IWebGLMicrophoneControl" /> over the LiveKit WebGL plugin.</summary>
    internal sealed class WebGLLiveKitMicrophoneControl : IWebGLMicrophoneControl
    {
        private readonly Func<LocalParticipant> _participantProvider;
        private LocalTrack _captureTrack;

        /// <param name="participantProvider">The current room's local participant, or null when there is no room.</param>
        internal WebGLLiveKitMicrophoneControl(Func<LocalParticipant> participantProvider)
        {
            _participantProvider = participantProvider ?? throw new ArgumentNullException(nameof(participantProvider));
        }

        /// <inheritdoc />
        public bool IsAvailable => _participantProvider() != null;

        /// <inheritdoc />
        public IWebGLMicrophoneRequest SetEnabled(bool enabled)
        {
            LocalParticipant participant = _participantProvider();
            // Room teardown can remove this publication while an unmute is acquiring a replacement
            // capture on the same track. Retain it before starting the browser operation.
            if (enabled) _captureTrack = participant.GetTrackPublication(TrackSource.Microphone)?.Track;
            return new CaptureRequest(participant.SetMicrophoneEnabled(enabled));
        }

        /// <inheritdoc />
        public IWebGLMicrophoneRequest Release()
        {
            LocalParticipant participant = _participantProvider();
            LocalTrack track = participant?.GetTrackPublication(TrackSource.Microphone)?.Track;
            if (track == null)
            {
                // An unmute that was still waiting when its track was released reopens the device on that
                // track, which is published nowhere by then. Stopping the track again closes it.
                _captureTrack?.Stop();
                // Keep ownership: an unfinished unmute can reopen it even after this stop.
                return CompletedRequest.Instance;
            }

            _captureTrack = track;

            // LocalParticipant.UnpublishTrack discards the promise, so the call is made here to be able to
            // wait for it. The stop is asked for explicitly: RoomOptions serializes
            // stopLocalTrackOnUnpublish as false, and without it the capture track would stay live.
            JSNative.PushObject(track.NativeHandle);
            JSNative.PushBoolean(true);
            return new ReleaseRequest(
                JSRef.Acquire<JSPromise>(JSNative.CallMethod(participant.NativeHandle, "unpublishTrack")));
        }

        private sealed class CaptureRequest : IWebGLMicrophoneRequest
        {
            private readonly JSPromise _promise;

            internal CaptureRequest(JSPromise promise) => _promise = promise;

            public bool IsDone => _promise.IsDone;
            public bool IsError => _promise.IsError;

            public string FailureMessage =>
                _promise.IsError ? WebGLMicrophoneFailure.FromRejectedCapture(_promise).Message : null;
        }

        private sealed class ReleaseRequest : IWebGLMicrophoneRequest
        {
            private readonly JSPromise _promise;

            internal ReleaseRequest(JSPromise promise) => _promise = promise;

            public bool IsDone => _promise.IsDone;
            public bool IsError => _promise.IsError;

            public string FailureMessage =>
                _promise.IsError ? _promise.RejectError?.Message ?? "the browser gave no reason" : null;
        }

        private sealed class CompletedRequest : IWebGLMicrophoneRequest
        {
            internal static readonly CompletedRequest Instance = new();

            public bool IsDone => true;
            public bool IsError => false;
            public string FailureMessage => null;
        }
    }
}
