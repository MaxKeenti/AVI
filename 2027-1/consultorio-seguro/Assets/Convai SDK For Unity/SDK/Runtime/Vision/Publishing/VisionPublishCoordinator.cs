using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Permissions;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Sources;
using Convai.Runtime.Vision.Transport;
using UnityEngine;
using ILogger = Convai.Domain.Logging.ILogger;

namespace Convai.Runtime.Vision.Publishing
{
    internal sealed class VisionPublishCoordinator : IDisposable
    {
        private enum SourceReadinessResult
        {
            Ready,
            TimedOut,
            Failed
        }

        private enum PageCanvasPublishResult
        {
            Published,
            NotPublished,

            // The page has not got the element (yet), or the browser refuses to capture it.
            CanvasUnavailable
        }

        private static readonly TimeSpan DefaultFrameReadyTimeout = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan DefaultPublishRetryInterval = TimeSpan.FromSeconds(1);

        // A texture source that delivers no frame for this long (or three frame intervals, if longer) has stalled.
        private const double MinimumStallSeconds = 3;

        // Stands for the visible Unity canvas where a failed publication records what it was tried with.
        private static readonly object UnityCanvasPicture = new();
        private readonly Action<string> _backgroundFailureReporter;
        private readonly ILogger _logger;
        private readonly bool _browserPlayer;
        private readonly TimeSpan _frameReadyTimeout;
        private readonly TimeSpan _publishRetryInterval;
        private readonly Func<long> _timestampProvider;
        private readonly object _syncRoot = new();

        private IRoomSessionEvents _connectionService;
        private bool _disposed;
        private IVisionFrameSource _frameSource;

        // Own the start request, including permission/initialization before IsCapturing becomes true.
        private IVisionFrameSource _startedFrameSource;
        private RenderTexture _publishedTexture;

        // The canvas element a WebGL publication was captured from; null while a texture or the Unity canvas is.
        private string _publishedPageCanvasElementId;

        // What a page canvas source is waiting for, as last reported: said once, not on every frame.
        private string _reportedPageCanvasWait;

        // What a publication that failed was tried with (a texture, a canvas element's id, the Unity canvas), and
        // when a frame may try it again: the page may add its canvas a moment late, and neither a room that
        // refuses the track nor a canvas the browser refuses is asked again on every frame.
        private object _failedPublishPicture;

        // A Stopwatch timestamp, not a time of day: a clock that is set back must not lengthen the wait.
        private long _publishRetryNotBefore;
        private Task _publishTask;
        private Task _publicationCleanup = Task.CompletedTask;
        private bool _publishingStopped;
        private bool _stoppingFrameSource;
        private CancellationTokenSource _publishCts;
        // Whether the active publication is of the visible Unity canvas; null while nothing is published.
        private bool? _activePublishesUnityCanvas;
        private bool _hasExplicitPublishingEnabled;
        private bool _publishingEnabled = true;
        private int _publishVersion;
        private bool _subscribedToFrameSource;
        private bool _subscribedToRoomEvents;
        private bool _paused;

        // The source's frames stopped while its texture was published, or before it was: nothing is published until
        // the next frame, so the last image is never sent as if it were live.
        private bool _stalled;

        // The stall was logged, so its end is logged too.
        private bool _stallReported;

        // Stopwatch timestamps of the source's last FrameReady, of the last Tick, and of the start of the stall
        // window: that frame, or a later resume or player-loop gap during which no frame could arrive.
        private long _lastFrameTimestamp;
        private long _lastTickTimestamp;
        private long _stallWindowStart;
        private IVideoSourceFactory _videoSourceFactory;
        private IVideoTrackManager _videoTrackManager;

        public VisionPublishCoordinator(
            bool? browserPlayer = null,
            TimeSpan? frameReadyTimeout = null,
            Action<string> backgroundFailureReporter = null,
            ILogger logger = null,
            TimeSpan? publishRetryInterval = null,
            Func<long> timestampProvider = null)
        {
            _publishRetryInterval = publishRetryInterval ?? DefaultPublishRetryInterval;
            _timestampProvider = timestampProvider ?? System.Diagnostics.Stopwatch.GetTimestamp;
            _logger = (logger ?? new ConvaiLogger()).WithSource(nameof(VisionPublishCoordinator), LogCategory.Vision);
            _browserPlayer = browserPlayer ?? ConvaiPlatform.IsBrowserPlayer;
            _frameReadyTimeout = frameReadyTimeout ?? DefaultFrameReadyTimeout;
            _backgroundFailureReporter = backgroundFailureReporter ?? ReportBackgroundFailure;
        }

        public bool IsPublishing => _videoTrackManager?.IsPublishing ?? false;

        internal bool IsStalled => _stalled;

        public VisionPublishPolicy PublishPolicy { get; private set; } = VisionPublishPolicy.AutoCompatible;

        public int FrameRateOverride { get; private set; }

        public int MaxBitrateOverride { get; private set; }

        public string VideoTrackName { get; private set; } = VideoPublishOptions.Default.TrackName;

        public VisionWebGLPublishSource WebGLPublishSource { get; private set; } = VisionWebGLPublishSource.FrameSource;

        public void Dispose()
        {
            if (_disposed) return;

            _disposed = true;
            CancelPendingPublish();
            UnsubscribeFromConnectionEvents();
            UnsubscribeFromFrameSource();

            try
            {
                StopFrameSourceIfStartedHere();
            }
            catch
            {
                // Best-effort shutdown.
            }

            _ = ObserveBackgroundOperationAsync(UnpublishCurrentAsync(), "dispose");
        }

        public void ConfigureDependencies(
            IVideoSourceFactory videoSourceFactory,
            IRoomSessionEvents connectionService)
        {
            ThrowIfDisposed();

            _videoSourceFactory = videoSourceFactory;

            if (ReferenceEquals(_connectionService, connectionService))
                return;

            UnsubscribeFromConnectionEvents();
            _connectionService = connectionService;
            SubscribeToConnectionEvents();
        }

        public void SetFrameSource(IVisionFrameSource frameSource)
        {
            ThrowIfDisposed();

            if (ReferenceEquals(_frameSource, frameSource))
                return;

            // Replacement only carries over a publication that already existed. It must not start one:
            // callers may set the source before ApplyConfiguration has selected a Manual policy.
            bool hadActiveOrPendingPublish = _videoTrackManager?.IsPublishing == true || _publishCts != null;
            CancelPendingPublish();
            UnsubscribeFromFrameSource();
            try
            {
                StopFrameSourceIfStartedHere();
            }
            finally
            {
                _ = ObserveBackgroundOperationAsync(UnpublishCurrentAsync(), "source replacement");
            }
            _frameSource = frameSource;
            _reportedPageCanvasWait = null;
            SubscribeToFrameSource();
            if (hadActiveOrPendingPublish)
                SchedulePublish();
        }

        public void ApplyConfiguration(
            VisionPublishPolicy publishPolicy,
            int frameRateOverride,
            int maxBitrateOverride,
            string videoTrackName)
        {
            ThrowIfDisposed();

            string resolvedTrackName = string.IsNullOrWhiteSpace(videoTrackName)
                ? VideoPublishOptions.Default.TrackName
                : videoTrackName.Trim();
            bool publishSettingsChanged =
                PublishPolicy != publishPolicy ||
                FrameRateOverride != frameRateOverride ||
                MaxBitrateOverride != maxBitrateOverride ||
                VideoTrackName != resolvedTrackName ||
                (_activePublishesUnityCanvas.HasValue &&
                 _activePublishesUnityCanvas.Value != PublishesUnityCanvas(_frameSource));
            bool hasActiveOrPendingPublish = _videoTrackManager?.IsPublishing == true || _publishCts != null;

            PublishPolicy = publishPolicy;
            FrameRateOverride = frameRateOverride;
            MaxBitrateOverride = maxBitrateOverride;
            VideoTrackName = resolvedTrackName;

            if (!_hasExplicitPublishingEnabled)
                _publishingEnabled = publishPolicy != VisionPublishPolicy.Manual;

            if (!_publishingEnabled)
            {
                if (hasActiveOrPendingPublish)
                    _ = ObserveBackgroundOperationAsync(
                        StopPublishingAsync().AsTask(),
                        "configuration stop");
                return;
            }

            if (hasActiveOrPendingPublish && publishSettingsChanged)
            {
                _ = ObserveBackgroundOperationAsync(
                    RestartPublishingAsync(),
                    "configuration restart");
                return;
            }

            SchedulePublish();
        }

        public void SetPublishPolicy(VisionPublishPolicy publishPolicy)
        {
            ThrowIfDisposed();

            ApplyConfiguration(publishPolicy, FrameRateOverride, MaxBitrateOverride, VideoTrackName);
        }

        public void SetWebGLPublishSource(VisionWebGLPublishSource webGLPublishSource)
        {
            ThrowIfDisposed();

            if (WebGLPublishSource == webGLPublishSource)
                return;

            IVisionFrameSource frameSource = _frameSource;
            bool publishedUnityCanvas = PublishesUnityCanvas(frameSource);
            WebGLPublishSource = webGLPublishSource;
            // Only a WebGL player with a texture source publishes another picture now.
            if (publishedUnityCanvas == PublishesUnityCanvas(frameSource))
                return;

            // The setting starts nothing where nothing was published or tried (a Manual policy, no room yet).
            // A publication, an attempt, one that failed and a source that was started here and has no frame
            // yet are all replaced by the other picture.
            bool hadPublicationOrAttempt = _videoTrackManager?.IsPublishing == true || _publishCts != null ||
                _failedPublishPicture != null || _startedFrameSource != null;
            if (!hadPublicationOrAttempt)
                return;

            CancelPendingPublish();
            try
            {
                // The game view needs no source: one that was started for its texture is stopped again.
                StopFrameSourceIfStartedHere();
            }
            finally
            {
                _ = ObserveBackgroundOperationAsync(UnpublishCurrentAsync(), "WebGL publish source change");
            }

            SchedulePublish();
        }

        public void SetPublishingEnabled(bool enabled)
        {
            ThrowIfDisposed();

            _hasExplicitPublishingEnabled = true;
            _publishingEnabled = enabled;
            if (enabled)
            {
                _publishingStopped = false;
                SchedulePublish();
            }
            else
                _ = ObserveBackgroundOperationAsync(
                    StopPublishingAsync().AsTask(),
                    "publishing stop");
        }

        /// <summary>
        ///     Pauses or resumes publishing. A pause cancels a pending attempt, unpublishes, and stops a source this
        ///     coordinator started, never one it borrowed. A started source still waiting for a permission answer keeps
        ///     waiting, because the permission dialog itself can pause the application; it is stopped once answered
        ///     if the pause still holds. Resuming schedules publishing again.
        /// </summary>
        public Task SetPausedAsync(bool paused)
        {
            ThrowIfDisposed();

            if (_paused == paused)
                return Task.CompletedTask;

            _paused = paused;
            if (!paused)
            {
                // Frames that did not arrive during the pause are no stall: the source gets a full window again.
                _stallWindowStart = _timestampProvider();
                SchedulePublish();
                return Task.CompletedTask;
            }

            CancelPendingPublish();
            Task unpublish = null;
            try
            {
                if (StateOf(_startedFrameSource) != VisionSourceState.AwaitingPermission)
                    StopFrameSourceIfStartedHere();
            }
            finally
            {
                unpublish = UnpublishCurrentAsync();
            }

            return unpublish;
        }

        /// <summary>
        ///     Checks once per rendered frame whether a published texture source has stalled. A stall unpublishes
        ///     the track, leaves the source running and is reported once; the next frame publishes again. A stale
        ///     picture held back after a resume is reported only if no frame follows within the window.
        /// </summary>
        public void Tick()
        {
            if (_disposed)
                return;

            long now = _timestampProvider();
            long sinceLastTick = now - _lastTickTimestamp;
            _lastTickTimestamp = now;
            long stallTimeout = StallTimeoutOf(_frameSource);
            // The player loop did not run (an Editor pause, a long hitch), so no frame could have arrived either.
            if (sinceLastTick > stallTimeout)
                _stallWindowStart = now;

            // Frames are only tracked while subscribed. A logged stall waits for the next frame.
            if (_paused || _stallReported || !_subscribedToFrameSource || now - _stallWindowStart <= stallTimeout)
                return;

            // A stale picture held back from publishing (after a resume, say) still gets no frame.
            if (_stalled)
            {
                ReportStall(_frameSource, stallTimeout);
                return;
            }

            if (ReferenceEquals(_publishedTexture, null) || _videoTrackManager?.IsPublishing != true)
                return;

            _stalled = true;
            ReportStall(_frameSource, stallTimeout);
            CancelPendingPublish();
            _ = ObserveBackgroundOperationAsync(UnpublishCurrentAsync(), "stall");
        }

        public ValueTask StartAsync(CancellationToken ct = default)
        {
            ThrowIfDisposed();

            _publishingStopped = false;
            SubscribeToConnectionEvents();
            SubscribeToFrameSource();

            if (_publishingEnabled && _connectionService?.IsConnected == true)
                SchedulePublish();

            return default;
        }

        public async ValueTask StopAsync(CancellationToken ct = default)
        {
            if (_disposed)
                return;

            UnsubscribeFromConnectionEvents();
            UnsubscribeFromFrameSource();
            await StopPublishingAsync(ct);
        }

        public async ValueTask StopPublishingAsync(CancellationToken ct = default)
        {
            if (_disposed)
                return;

            _publishingStopped = true;
            CancelPendingPublish();
            try
            {
                StopFrameSourceIfStartedHere();
            }
            finally
            {
                // Cleanup is not caller-cancellable: the old publication must be retired.
                await UnpublishCurrentAsync();
            }
        }

        private Task UnpublishCurrentAsync()
        {
            IVideoTrackManager manager = _videoTrackManager;
            Task attempt = _publishTask;
            _videoTrackManager = null;
            _publishTask = null;
            _publishedTexture = null;
            _publishedPageCanvasElementId = null;
            _reportedPageCanvasWait = null;
            _failedPublishPicture = null;
            _activePublishesUnityCanvas = null;
            Task cleanup = UnpublishAfterAttemptAsync(_publicationCleanup, attempt, manager);
            _publicationCleanup = WaitForCleanupCompletionAsync(cleanup);
            return cleanup;
        }

        private static async Task WaitForCleanupCompletionAsync(Task cleanup)
        {
            try { await cleanup; }
            catch
            {
                // The operation's caller observes the error. A completed cleanup must not poison reconnect.
            }
        }

        private static async Task UnpublishAfterAttemptAsync(
            Task previousCleanup, Task attempt, IVideoTrackManager manager)
        {
            try
            {
                await previousCleanup;
                if (attempt != null) await attempt;
            }
            finally
            {
                if (manager != null)
                {
                    try { await manager.UnpublishVideoAsync(); }
                    finally { manager.Dispose(); }
                }
            }
        }

        private void SubscribeToConnectionEvents()
        {
            if (_subscribedToRoomEvents || _connectionService == null)
                return;

            _connectionService.Connected += OnConnected;
            _connectionService.OnSessionStateChanged += OnSessionStateChanged;
            _subscribedToRoomEvents = true;
        }

        private void UnsubscribeFromConnectionEvents()
        {
            if (!_subscribedToRoomEvents || _connectionService == null)
                return;

            _connectionService.Connected -= OnConnected;
            _connectionService.OnSessionStateChanged -= OnSessionStateChanged;
            _subscribedToRoomEvents = false;
        }

        private void StopFrameSourceIfStartedHere()
        {
            IVisionFrameSource source = _startedFrameSource;
            _startedFrameSource = null;
            // A source started again later begins without the stall it may have had.
            if (source != null) _stalled = _stallReported = false;
            // StopCapture also cancels a pending permission/startup request.
            _stoppingFrameSource = true;
            try { source?.StopCapture(); }
            finally { _stoppingFrameSource = false; }
        }

        private void SubscribeToFrameSource()
        {
            if (_subscribedToFrameSource || _frameSource == null)
                return;

            _frameSource.FrameReady += OnFrameReady;
            if (_frameSource is IVisionFrameSourceStatusProvider statusProvider)
                statusProvider.StatusChanged += OnFrameSourceStatusChanged;
            _subscribedToFrameSource = true;
            // Frames before the subscription are unknown, so the stall deadline counts from now.
            _lastFrameTimestamp = _stallWindowStart = _timestampProvider();
            _stalled = _stallReported = false;
        }

        private void UnsubscribeFromFrameSource()
        {
            if (!_subscribedToFrameSource || _frameSource == null)
                return;

            _frameSource.FrameReady -= OnFrameReady;
            if (_frameSource is IVisionFrameSourceStatusProvider statusProvider)
                statusProvider.StatusChanged -= OnFrameSourceStatusChanged;
            _subscribedToFrameSource = false;
        }

        private void OnConnected()
        {
            _publishingStopped = false;
            SchedulePublish();
        }

        private void OnSessionStateChanged(SessionStateChanged stateChanged)
        {
            switch (stateChanged.NewState)
            {
                case SessionState.Connected:
                    OnConnected();
                    return;
                case SessionState.Connecting:
                case SessionState.Reconnecting:
                    // Keep coordinator active while transport/session is progressing.
                    // Stopping here would unsubscribe before Connected is emitted.
                    return;
                default:
                    _ = ObserveBackgroundOperationAsync(
                        StopPublishingAsync().AsTask(),
                        "session stop");
                    return;
            }
        }

        private void OnFrameReady()
        {
            _lastFrameTimestamp = _stallWindowStart = _timestampProvider();
            _stalled = false;
            if (_stallReported)
            {
                _stallReported = false;
                _logger.Info($"Vision frame source '{_frameSource?.SourceId}' delivers frames again.", LogCategory.Vision);
            }

            // Nothing is published after a failed publication, so a frame has nothing else to report. A frame
            // with another picture is let through, and so is one from a source that is not capturing: it was stopped,
            // and what starts it again is not held back.
            if (_failedPublishPicture != null && _frameSource?.IsCapturing == true &&
                IsSamePicture(_failedPublishPicture, PublishPictureOf(_frameSource)) &&
                _timestampProvider() < _publishRetryNotBefore)
                return;

            OnFrameSourceStatusChanged();
        }

        private void OnFrameSourceStatusChanged()
        {
            if (_disposed || _publishingStopped || _stoppingFrameSource) return;
            if (_paused)
            {
                // A permission request the pause left running has been answered: stop the camera it would open.
                // A refusal stays as it is, so resuming does not ask the user again.
                VisionSourceState? startedState = StateOf(_startedFrameSource);
                if (startedState.HasValue && startedState != VisionSourceState.AwaitingPermission &&
                    startedState != VisionSourceState.Failed)
                    StopFrameSourceIfStartedHere();
                return;
            }

            bool publishedTextureChanged = !ReferenceEquals(_publishedTexture, null) &&
                !ReferenceEquals(_publishedTexture, _frameSource?.CurrentRenderTexture);
            bool publishedCanvasChanged = _publishedPageCanvasElementId != null &&
                _publishedPageCanvasElementId != PageCanvasElementIdOf(_frameSource);
            bool publishedFromSource = !ReferenceEquals(_publishedTexture, null) || _publishedPageCanvasElementId != null;
            if (publishedFromSource &&
                (publishedTextureChanged || publishedCanvasChanged ||
                 !IsSourceReady(_frameSource, _frameSource as IVisionFrameSourceStatusProvider)))
            {
                var status = _frameSource as IVisionFrameSourceStatusProvider;
                if (_frameSource?.IsCapturing != true || status?.State == VisionSourceState.Failed ||
                    status?.State == VisionSourceState.Stopped)
                {
                    _ = ObserveBackgroundOperationAsync(StopPublishingAsync().AsTask(), "source stopped");
                    return;
                }
                _ = ObserveBackgroundOperationAsync(RestartPublishingAsync(), "texture replacement");
                return;
            }
            SchedulePublish();
        }

        private void SchedulePublish()
        {
            // Publishing is only allowed once Dynamic Vision Context resolves this room to video-capable.
            // This keeps vision components inert in audio-only rooms, tracking ConvaiRoomManager's resolved
            // vision capability (surfaced here as the connection service's ConnectionType).
            if (_disposed || _publishingStopped || _paused || _stalled || !_publishingEnabled ||
                _connectionService?.IsConnected != true || _videoTrackManager?.IsPublishing == true)
                return;

            // Guard: only publish once the room resolves to video-capable (Dynamic Vision Context enabled).
            if (_connectionService?.ConnectionType != ConvaiConnectionType.Video)
            {
                _logger.Debug(
                    "Vision publishing blocked: Vision is off for this room. " +
                    "Set Vision to On on the ConvaiRoomManager.",
                    LogCategory.Vision);
                return;
            }

            lock (_syncRoot)
            {
                if (_publishCts != null && !_publishCts.IsCancellationRequested)
                    return;

                _publishCts = new CancellationTokenSource();
                _publishVersion++;
                // Register ownership before StartCapture/transport can synchronously raise callbacks.
                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _publishTask = completion.Task;
                _ = CompletePublishAttemptAsync(_publishVersion, _publishCts, completion);
            }
        }

        private async Task CompletePublishAttemptAsync(
            int publishVersion, CancellationTokenSource publishCts, TaskCompletionSource<bool> completion)
        {
            try
            {
                await ObserveBackgroundOperationAsync(
                    PublishWhenReadyAsync(publishVersion, publishCts), "publish cleanup");
            }
            finally
            {
                completion.TrySetResult(true);
            }
        }

        private async Task PublishWhenReadyAsync(int publishVersion, CancellationTokenSource publishCts)
        {
            CancellationToken ct = publishCts.Token;
            IVisionFrameSource frameSource = _frameSource;
            bool published = false;
            // An owned startup that may still become publishable (a first frame, a page canvas) keeps running.
            bool awaitingSource = false;
            // What this attempt asks to have published, until it is: an attempt that ends with it failed.
            object refusedPicture = null;
            try
            {
                await _publicationCleanup;
                ct.ThrowIfCancellationRequested();
                VisionPublishProfile profile = VisionPublishProfileResolver.Resolve(
                    PublishPolicy,
                    FrameRateOverride,
                    MaxBitrateOverride,
                    _browserPlayer);

                // A WebGL player publishes the visible Unity canvas when it has no frame source, or is asked for
                // the game view. A source is otherwise started and awaited as on any platform, and published
                // from the canvas of the page it names or from its texture, and from nothing else.
                IVisionPageCanvasSource pageCanvasSource = PageCanvasSourceOf(frameSource);
                if (PublishesUnityCanvas(frameSource))
                {
                    refusedPicture = UnityCanvasPicture;
                    bool webGLPublished = await PublishWebGLAsync(profile, ct);
                    if (webGLPublished) refusedPicture = null;
                    if (webGLPublished && !ct.IsCancellationRequested && publishVersion == _publishVersion)
                        _activePublishesUnityCanvas = true;
                    return;
                }

                if (frameSource == null)
                {
                    _logger.Error("Frame source is null; cannot publish video.",
                        LogCategory.Vision);
                    return;
                }

                var status = frameSource as IVisionFrameSourceStatusProvider;
                if (status?.State == VisionSourceState.Failed)
                    return;

                if (!frameSource.IsCapturing && !ReferenceEquals(_startedFrameSource, frameSource))
                {
                    // AwaitingPermission/Starting may belong to an application-owned preview.
                    if (status?.State != VisionSourceState.AwaitingPermission && status?.State != VisionSourceState.Starting)
                    {
                        _startedFrameSource = frameSource;
                        frameSource.StartCapture();
                    }
                }

                SourceReadinessResult readinessResult = await WaitForFrameSourceReadyAsync(frameSource, ct);
                if (readinessResult != SourceReadinessResult.Ready)
                {
                    LogSourceReadinessFailure(readinessResult, frameSource, _frameReadyTimeout);
                    // A device may still deliver its first frame after this wait (webcam startup allows
                    // 5 s), and that FrameReady schedules the next attempt. Keep an owned startup running.
                    awaitingSource = readinessResult == SourceReadinessResult.TimedOut;
                    return;
                }

                if (ct.IsCancellationRequested || publishVersion != _publishVersion)
                    return;

                if (pageCanvasSource != null)
                {
                    // Read now, not before the source started: a source may only name its canvas once it runs.
                    string pageCanvasElementId = PageCanvasElementIdOf(frameSource);
                    if (pageCanvasElementId == null)
                    {
                        // Named when the wait ended and not any more: its next frame tries again.
                        awaitingSource = true;
                        return;
                    }

                    _publishedPageCanvasElementId = pageCanvasElementId;
                    refusedPicture = pageCanvasElementId;
                    PageCanvasPublishResult pageCanvasResult =
                        await PublishPageCanvasAsync(pageCanvasElementId, profile, ct);
                    if (pageCanvasResult == PageCanvasPublishResult.Published) refusedPicture = null;
                    if (pageCanvasResult == PageCanvasPublishResult.Published && !ct.IsCancellationRequested &&
                        publishVersion == _publishVersion)
                    {
                        published = true;
                        _activePublishesUnityCanvas = false;
                    }

                    // The page may add its canvas after the source is ready, so an owned source keeps running.
                    awaitingSource = pageCanvasResult == PageCanvasPublishResult.CanvasUnavailable;
                    return;
                }

                RenderTexture renderTexture = frameSource.CurrentRenderTexture;
                if (renderTexture == null)
                {
                    _logger.Error("Frame source never produced a RenderTexture.",
                        LogCategory.Vision);
                    return;
                }

                // A picture older than the stall window (after a pause, say) would be sent as live: the source's
                // next frame publishes it, and Tick reports a stall if none comes. Frames are tracked only while
                // subscribed; a publisher that was stopped and is enabled again publishes as before.
                if (_subscribedToFrameSource &&
                    _timestampProvider() - _lastFrameTimestamp > StallTimeoutOf(frameSource))
                {
                    _stalled = true;
                    awaitingSource = true;
                    return;
                }

                refusedPicture = renderTexture;
                EnsureVideoTrackManager();

                VideoPublishOptions options = profile.ApplyTo(VideoPublishOptions.Default
                    .WithTrackName(VideoTrackName)
                    .WithSource(VideoTrackSource.Camera));

                _publishedTexture = renderTexture;
                bool nativePublished = await _videoTrackManager.PublishVideoAsync(renderTexture, options, ct);
                if (nativePublished) refusedPicture = null;

                if (nativePublished && !ct.IsCancellationRequested && publishVersion == _publishVersion)
                {
                    published = true;
                    _activePublishesUnityCanvas = false;
                }
            }
            catch (OperationCanceledException)
            {
                // Expected during teardown or reconfiguration.
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to publish video: {ex.Message}",
                    LogCategory.Vision);
            }
            finally
            {
                try
                {
                    if (publishVersion == _publishVersion)
                    {
                        // A superseded attempt was cancelled, not refused. StatusChanged, a reconnect,
                        // SetFrameSource and EnablePublishing(true) try a failed publication again at once;
                        // frames after the retry interval.
                        _failedPublishPicture = refusedPicture;
                        _publishRetryNotBefore = _timestampProvider() +
                            (long)(_publishRetryInterval.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
                    }

                    if (!published && publishVersion == _publishVersion)
                    {
                        _publishedTexture = null;
                        _publishedPageCanvasElementId = null;
                        if (!awaitingSource && ReferenceEquals(_startedFrameSource, frameSource))
                            StopFrameSourceIfStartedHere();
                    }
                }
                finally
                {
                    lock (_syncRoot)
                    {
                        if (ReferenceEquals(_publishCts, publishCts)) _publishCts = null;
                        publishCts.Dispose();
                    }
                }
            }
        }

        private async Task<bool> PublishWebGLAsync(VisionPublishProfile profile, CancellationToken ct)
        {
            if (_videoSourceFactory == null)
                throw new InvalidOperationException("VideoSourceFactory not available.");

            IBrowserCanvasVideoSourceFactory canvasFactory = BrowserCanvasFactory ??
                throw new InvalidOperationException(
                    $"The transport's video source factory ({_videoSourceFactory.GetType().Name}) cannot capture the Unity canvas.");

            EnsureVideoTrackManager();

            IVideoSource canvasSource = canvasFactory.CreateFromCanvasCapture(VideoTrackName, profile.FrameRate);
            VideoPublishOptions options = profile.ApplyTo(VideoPublishOptions.Default
                .WithTrackName(VideoTrackName)
                .WithSource(VideoTrackSource.ScreenShare));

            return await _videoTrackManager.PublishVideoAsync(canvasSource, options, ct);
        }

        private async Task<PageCanvasPublishResult> PublishPageCanvasAsync(
            string canvasElementId, VisionPublishProfile profile, CancellationToken ct)
        {
            if (_videoSourceFactory == null)
                throw new InvalidOperationException("VideoSourceFactory not available.");

            if (BrowserCanvasFactory is not { } canvasFactory)
            {
                ReportPageCanvasWaitOnce(
                    $"The page canvas '{canvasElementId}' is not published: the transport's video source factory " +
                    $"({_videoSourceFactory.GetType().Name}) cannot capture a canvas element.",
                    LogLevel.Error);
                return PageCanvasPublishResult.NotPublished;
            }

            EnsureVideoTrackManager();

            IVideoSource canvasSource =
                canvasFactory.CreateFromCanvasElement(canvasElementId, VideoTrackName, profile.FrameRate);
            bool published = false;
            try
            {
                // Captured here and not by the track manager, which reports every failure alike: an element
                // that is not in the document yet is a reason to wait for the page, not a failed publication.
                try
                {
                    canvasSource.StartCapture();
                }
                catch (InvalidOperationException exception)
                {
                    ReportPageCanvasWaitOnce(
                        $"The page canvas '{canvasElementId}' is not published: {exception.Message} " +
                        "It is tried again on the frame source's next StatusChanged, and on FrameReady " +
                        $"every {_publishRetryInterval.TotalSeconds:0.##} s.",
                        LogLevel.Error);
                    return PageCanvasPublishResult.CanvasUnavailable;
                }

                // The picture is the frame source's own, as on native platforms: a camera track, not a screen share.
                VideoPublishOptions options = profile.ApplyTo(VideoPublishOptions.Default
                    .WithTrackName(VideoTrackName)
                    .WithSource(VideoTrackSource.Camera));

                published = await _videoTrackManager.PublishVideoAsync(canvasSource, options, ct);
                if (published) _reportedPageCanvasWait = null;
                return published ? PageCanvasPublishResult.Published : PageCanvasPublishResult.NotPublished;
            }
            finally
            {
                // The capture was started here, so every way out that is not a publication ends it here.
                if (!published) canvasSource.Dispose();
            }
        }

        private void ReportPageCanvasWaitOnce(string message, LogLevel level)
        {
            if (_reportedPageCanvasWait == message) return;

            _reportedPageCanvasWait = message;
            if (level == LogLevel.Error)
                _logger.Error(message, LogCategory.Vision);
            else
                _logger.Warning(message, LogCategory.Vision);
        }

        private async Task<SourceReadinessResult> WaitForFrameSourceReadyAsync(
            IVisionFrameSource frameSource,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            if (frameSource == null)
                return SourceReadinessResult.Failed;

            IVisionFrameSourceStatusProvider statusProvider = frameSource as IVisionFrameSourceStatusProvider;
            if (IsSourceReady(frameSource, statusProvider))
                return SourceReadinessResult.Ready;
            if (statusProvider?.State == VisionSourceState.Failed)
                return SourceReadinessResult.Failed;

            var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            void Handler() => signal.TrySetResult(true);

            frameSource.FrameReady += Handler;
            if (statusProvider != null)
                statusProvider.StatusChanged += Handler;

            TimeSpan timeoutElapsed = TimeSpan.Zero;
            DateTimeOffset? timeoutWindowStart = null;
            try
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();

                    if (IsSourceReady(frameSource, statusProvider))
                        return SourceReadinessResult.Ready;

                    if (statusProvider?.State == VisionSourceState.Failed)
                        return SourceReadinessResult.Failed;

                    bool suspendTimeout = statusProvider?.State == VisionSourceState.AwaitingPermission;
                    if (suspendTimeout)
                    {
                        if (timeoutWindowStart.HasValue)
                        {
                            timeoutElapsed += DateTimeOffset.UtcNow - timeoutWindowStart.Value;
                            timeoutWindowStart = null;
                        }

                        using (ct.Register(() => signal.TrySetCanceled(ct)))
                            await signal.Task;
                    }
                    else
                    {
                        timeoutWindowStart ??= DateTimeOffset.UtcNow;
                        TimeSpan activeElapsed = timeoutElapsed + (DateTimeOffset.UtcNow - timeoutWindowStart.Value);
                        TimeSpan remaining = _frameReadyTimeout - activeElapsed;
                        if (remaining <= TimeSpan.Zero)
                            return SourceReadinessResult.TimedOut;

                        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        Task completedTask = await ConvaiTimers.WhenAny(signal.Task, ConvaiTimers.Delay(remaining, timeoutCts.Token));
                        if (completedTask != signal.Task)
                        {
                            ct.ThrowIfCancellationRequested();
                            return SourceReadinessResult.TimedOut;
                        }

                        timeoutCts.Cancel();
                        await signal.Task;
                    }

                    signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
            finally
            {
                frameSource.FrameReady -= Handler;
                if (statusProvider != null)
                    statusProvider.StatusChanged -= Handler;
            }
        }

        private bool IsSourceReady(
            IVisionFrameSource frameSource,
            IVisionFrameSourceStatusProvider statusProvider)
        {
            // A source published from its page canvas needs that canvas named, and no texture.
            bool hasPicture = PageCanvasSourceOf(frameSource) != null
                ? PageCanvasElementIdOf(frameSource) != null
                : frameSource?.CurrentRenderTexture != null;
            if (!hasPicture || !frameSource.IsCapturing ||
                statusProvider?.State == VisionSourceState.Failed || statusProvider?.State == VisionSourceState.Stopped)
                return false;

            return frameSource.IsFrameReady || statusProvider?.HasUsableFrame == true;
        }

        private void LogSourceReadinessFailure(
            SourceReadinessResult readinessResult,
            IVisionFrameSource frameSource,
            TimeSpan timeout)
        {
            IVisionFrameSourceStatusProvider statusProvider = frameSource as IVisionFrameSourceStatusProvider;
            string statusDetail = string.IsNullOrWhiteSpace(statusProvider?.StatusMessage)
                ? string.Empty
                : $" {statusProvider.StatusMessage}";

            switch (readinessResult)
            {
                case SourceReadinessResult.TimedOut
                    when PageCanvasSourceOf(frameSource) != null && PageCanvasElementIdOf(frameSource) == null &&
                         frameSource.IsCapturing:
                    ReportPageCanvasWaitOnce(
                        $"The page canvas source '{frameSource.SourceId}' is capturing but its PageCanvasElementId " +
                        "is empty, so nothing is published. Set the id, then raise FrameReady or StatusChanged.",
                        LogLevel.Warning);
                    return;
                case SourceReadinessResult.TimedOut:
                    _logger.Error(
                        $"Frame source did not become ready within {timeout.TotalSeconds:0.#}s.{statusDetail}",
                        LogCategory.Vision);
                    return;
                case SourceReadinessResult.Failed:
                    _logger.Error(
                        $"Frame source failed before publish. State={statusProvider?.State}, Error={statusProvider?.ErrorKind}.{statusDetail}",
                        LogCategory.Vision);
                    return;
            }
        }

        private void EnsureVideoTrackManager()
        {
            if (_videoTrackManager != null)
                return;

            if (_connectionService == null)
                throw new InvalidOperationException("Room connection service not available.");

            if (_videoSourceFactory == null)
                throw new InvalidOperationException("VideoSourceFactory not available.");

            IRoomFacade room = _connectionService.CurrentRoom;
            _videoTrackManager = new VideoTrackManager(
                () => room,
                _logger,
                _videoSourceFactory);
        }

        private void CancelPendingPublish()
        {
            lock (_syncRoot)
            {
                _publishVersion++;
                _publishCts?.Cancel();
            }
        }

        // Only a transport that runs in a browser can capture a canvas.
        private IBrowserCanvasVideoSourceFactory BrowserCanvasFactory =>
            _videoSourceFactory as IBrowserCanvasVideoSourceFactory;

        private static VisionSourceState? StateOf(IVisionFrameSource frameSource) =>
            (frameSource as IVisionFrameSourceStatusProvider)?.State;

        // max(3 s, 3 frame intervals), in Stopwatch ticks.
        private static long StallTimeoutOf(IVisionFrameSource frameSource)
        {
            float frameRate = frameSource?.TargetFrameRate ?? 0f;
            double seconds = frameRate > 0f ? Math.Max(MinimumStallSeconds, 3.0 / frameRate) : MinimumStallSeconds;
            return (long)(seconds * System.Diagnostics.Stopwatch.Frequency);
        }

        private void ReportStall(IVisionFrameSource frameSource, long stallTimeout)
        {
            _stallReported = true;
            double seconds = (double)stallTimeout / System.Diagnostics.Stopwatch.Frequency;
            _logger.Warning(
                $"Vision frame source '{frameSource?.SourceId}' delivered no frame for {seconds:0.#} s, so its " +
                "picture is not published. It is published again with the source's next frame.",
                LogCategory.Vision);
        }

        // Whether a WebGL player publishes the visible Unity canvas for this source: it has none, or the game
        // view is asked for and the source has no page canvas of its own. False everywhere else.
        private bool PublishesUnityCanvas(IVisionFrameSource frameSource) =>
            _browserPlayer && frameSource is not IVisionPageCanvasSource &&
            (frameSource == null || WebGLPublishSource == VisionWebGLPublishSource.GameView);

        // A source that is published from a canvas element of the page: only in a WebGL player. Null everywhere else.
        private IVisionPageCanvasSource PageCanvasSourceOf(IVisionFrameSource frameSource) =>
            _browserPlayer ? frameSource as IVisionPageCanvasSource : null;

        // The canvas element such a source names at this moment; null while it names none.
        private string PageCanvasElementIdOf(IVisionFrameSource frameSource)
        {
            string canvasElementId = PageCanvasSourceOf(frameSource)?.PageCanvasElementId;
            return string.IsNullOrWhiteSpace(canvasElementId) ? null : canvasElementId;
        }

        // What a publication of the source would be made from at this moment; null while it has nothing.
        private object PublishPictureOf(IVisionFrameSource frameSource)
        {
            if (PageCanvasSourceOf(frameSource) != null) return PageCanvasElementIdOf(frameSource);
            if (PublishesUnityCanvas(frameSource)) return UnityCanvasPicture;
            return frameSource?.CurrentRenderTexture;
        }

        private static bool IsSamePicture(object first, object second) =>
            first is string canvasElementId ? canvasElementId == second as string : ReferenceEquals(first, second);

        private async Task RestartPublishingAsync()
        {
            CancelPendingPublish();
            Task cleanup = UnpublishCurrentAsync();
            SchedulePublish();
            await cleanup;
        }

        internal async Task ObserveBackgroundOperationAsync(
            Task operation,
            string operationName)
        {
            try
            {
                await operation;
            }
            catch (OperationCanceledException)
            {
                // Internal lifecycle cancellation is expected during teardown or supersession.
            }
            catch (Exception exception)
            {
                _backgroundFailureReporter(
                    $"Vision background {operationName} failed ({exception.GetType().Name}).");
            }
        }

        private void ReportBackgroundFailure(string message) =>
            _logger.Error(message, LogCategory.Vision);

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(VisionPublishCoordinator));
        }
    }
}
