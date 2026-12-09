using System;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Core.Coordinators;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Runtime.Networking.Media;
using Convai.Domain.Abstractions;
using Convai.Runtime.Permissions;
using UnityEngine;
using ILogger = Convai.Domain.Logging.ILogger;
using Convai.Runtime.Core.Async;

namespace Convai.Runtime.Room
{
    internal sealed class RoomAudioRuntimeAdapter : IRoomAudioRuntimeAdapter, IRoomPttCapture
    {
        private readonly IAgentRegistry _agentRegistry;
        private readonly Func<AudioTrackManager> _audioTrackManagerProvider;
        private readonly Func<IEventHub> _eventHubProvider;
        private readonly Func<GameObject> _gameObjectProvider;
        private readonly Func<bool> _replyPausedProvider;
        private readonly ILogger _logger;
        private readonly IConvaiPermissionService _permissionService;
        private readonly Func<ResolvedTurnTakingOptions> _currentResolvedTurnTakingOptionsProvider;
        private readonly Func<IMicrophoneDeviceService> _microphoneDeviceServiceProvider;
        private readonly Func<IMicrophoneSourceFactory> _microphoneSourceFactoryProvider;
        private readonly Func<string> _preferredMicrophoneDeviceIdProvider;
        private readonly Func<IConvaiRoomController> _roomControllerProvider;
        private readonly Action<IMicrophoneSourceFactory> _setMicrophoneSourceFactory;
        private readonly Func<ITransportProvider> _transportProviderProvider;
        private readonly SemaphoreSlim _microphoneRefreshGate = new(1, 1);
        private readonly object _trackedMicrophoneSourceLock = new();
        private IClientVoiceActivityDetector _clientVoiceActivityDetector;
        // Read on the audio thread, written on the main thread. Volatile rather than lock-guarded:
        // the audio callback must never wait on a lock the main thread can be holding.
        private volatile MicrophoneLevelGate _microphoneLevelGate;
        private volatile IMicrophonePcmSource _levelGateSource;
        private readonly MicrophoneLevelMeter _microphoneLevelMeter = new();
        private IMicrophoneSource _trackedMicrophoneSource;
        // The tracked source's own level, for one whose samples the SDK never sees. Written where the
        // source is tracked, which can be the publish continuation off the main thread, and read by the
        // main thread; volatile for the same reason as _levelGateSource.
        private volatile IMicrophoneLevelProbe _levelProbe;
        private volatile bool _speakerPlaybackActive;

        public CaptureDrainMode CaptureDrain
        {
            get
            {
                lock (_trackedMicrophoneSourceLock)
                {
                    if (_trackedMicrophoneSource == null) return CaptureDrainMode.Untracked;
                    bool supportsDrain = _trackedMicrophoneSource is IMicrophoneAudioProcessing processing
                        ? processing.SupportsCaptureDrain
                        : _trackedMicrophoneSource is IMicrophoneCaptureDrain;
                    return supportsDrain ? CaptureDrainMode.SenderDrain : CaptureDrainMode.ReleaseTail;
                }
            }
        }

        public IMicrophoneAudioProcessing MicrophoneProcessing
        {
            get
            {
                lock (_trackedMicrophoneSourceLock)
                    return _trackedMicrophoneSource as IMicrophoneAudioProcessing;
            }
        }

        public RoomAudioRuntimeAdapter(
            Func<AudioTrackManager> audioTrackManagerProvider,
            Func<IConvaiRoomController> roomControllerProvider,
            Func<IMicrophoneSourceFactory> microphoneSourceFactoryProvider,
            Action<IMicrophoneSourceFactory> setMicrophoneSourceFactory,
            Func<ITransportProvider> transportProviderProvider,
            Func<ResolvedTurnTakingOptions> currentResolvedTurnTakingOptionsProvider,
            Func<string> preferredMicrophoneDeviceIdProvider,
            Func<IMicrophoneDeviceService> microphoneDeviceServiceProvider,
            Func<IEventHub> eventHubProvider,
            Func<GameObject> gameObjectProvider,
            Func<bool> replyPausedProvider,
            ILogger logger = null,
            IConvaiPermissionService permissionService = null,
            IAgentRegistry agentRegistry = null)
        {
            _agentRegistry = agentRegistry;
            _audioTrackManagerProvider = audioTrackManagerProvider ??
                                         throw new ArgumentNullException(nameof(audioTrackManagerProvider));
            _roomControllerProvider =
                roomControllerProvider ?? throw new ArgumentNullException(nameof(roomControllerProvider));
            _microphoneSourceFactoryProvider = microphoneSourceFactoryProvider ??
                                               throw new ArgumentNullException(nameof(microphoneSourceFactoryProvider));
            _setMicrophoneSourceFactory = setMicrophoneSourceFactory ??
                                          throw new ArgumentNullException(nameof(setMicrophoneSourceFactory));
            _transportProviderProvider = transportProviderProvider ??
                                         throw new ArgumentNullException(nameof(transportProviderProvider));
            _currentResolvedTurnTakingOptionsProvider = currentResolvedTurnTakingOptionsProvider ??
                                                        throw new ArgumentNullException(
                                                            nameof(currentResolvedTurnTakingOptionsProvider));
            _preferredMicrophoneDeviceIdProvider = preferredMicrophoneDeviceIdProvider ??
                                                   throw new ArgumentNullException(nameof(preferredMicrophoneDeviceIdProvider));
            _microphoneDeviceServiceProvider = microphoneDeviceServiceProvider ??
                                              throw new ArgumentNullException(nameof(microphoneDeviceServiceProvider));
            _eventHubProvider = eventHubProvider ?? throw new ArgumentNullException(nameof(eventHubProvider));
            _gameObjectProvider = gameObjectProvider ?? throw new ArgumentNullException(nameof(gameObjectProvider));
            _replyPausedProvider = replyPausedProvider ?? throw new ArgumentNullException(nameof(replyPausedProvider));
            _logger = logger.WithSource(nameof(RoomAudioRuntimeAdapter), LogCategory.Audio);
            _permissionService = permissionService ?? new ConvaiPermissionService();
        }

        public bool IsMicMuted => _audioTrackManagerProvider()?.IsMicMuted ?? false;

        // With no track manager there is nothing to mute; the player's intent lives in
        // ConversationRoutingMicrophoneGate and is reapplied when listening starts.
        public void SetMicMuted(bool muted) => _audioTrackManagerProvider()?.SetMicMuted(muted);

        public async Task StartListeningAsync(CancellationToken ct)
        {
            await ConvaiTimers.WaitAsync(_microphoneRefreshGate, ct);
            try
            {
                // An explicit request is answered rather than skipped: the caller asked for a microphone
                // this session may not open, and must not be left believing it is listening. Checked
                // inside the gate, so a request that was waiting when the microphone was forbidden is
                // refused too.
                if (!IsMicrophoneAllowed)
                    throw new ConvaiOperationException(
                        SessionErrorCodes.AudioMicNotAllowed,
                        "The microphone is not allowed in this text-only session. " +
                        "Call ConvaiManager.Audio.SetMicrophoneAllowed(true) before starting to listen.");

                await PublishMicrophoneAsync(null, publishSessionErrors: true, ct).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            }
            finally
            {
                _microphoneRefreshGate.Release();
            }
        }

        /// <summary>
        ///     Whether the session may open the microphone. The resolved options carry both the session's
        ///     policy and a runtime choice made through the room manager.
        /// </summary>
        private bool IsMicrophoneAllowed =>
            (_currentResolvedTurnTakingOptionsProvider() ?? ResolvedTurnTakingOptions.DefaultHandsFree)
            .MicrophoneAllowed;

        public async Task StopAndDrainCaptureAsync(CancellationToken ct)
        {
            await ConvaiTimers.WaitAsync(_microphoneRefreshGate, ct);
            try
            {
                IMicrophoneSource source;
                lock (_trackedMicrophoneSourceLock) source = _trackedMicrophoneSource;
                if (source is not IMicrophoneCaptureDrain drain)
                    throw new NotSupportedException("This audio source does not expose a media sender drain boundary.");
                await drain.StopAndDrainCaptureAsync(ct);
                try
                {
                    _audioTrackManagerProvider()?.SetMicMuted(true);
                    UntrackCurrentMicrophoneSource();
                    if (_audioTrackManagerProvider() is AudioTrackManager manager)
                        await manager.UnpublishMicrophoneAsync();
                }
                finally
                {
                    // The manager borrows the source; this adapter owns its Unity/native resources.
                    await UnityScheduler.PostAsync(source.Dispose);
                }
            }
            finally { _microphoneRefreshGate.Release(); }
        }

        public async Task StopListeningAsync(CancellationToken ct)
        {
            await ConvaiTimers.WaitAsync(_microphoneRefreshGate, ct);
            try
            {
                IMicrophoneSource source;
                lock (_trackedMicrophoneSourceLock) source = _trackedMicrophoneSource;
                UntrackCurrentMicrophoneSource();
                try
                {
                    AudioTrackManager audioTrackManager = _audioTrackManagerProvider();
                    if (audioTrackManager != null)
                        await audioTrackManager.UnpublishMicrophoneAsync();
                }
                finally
                {
                    // The track manager only borrows the source. Release the Unity/native object
                    // after unpublication so repeated validation turns cannot leak hidden hosts.
                    if (source != null)
                        await UnityScheduler.PostAsync(source.Dispose);
                }
            }
            finally
            {
                _microphoneRefreshGate.Release();
            }
        }

        internal async Task EnsurePublishedMicrophoneAsync(bool republishIfAlreadyPublished, CancellationToken ct)
        {
            await ConvaiTimers.WaitAsync(_microphoneRefreshGate, ct);
            try
            {
                AudioTrackManager audioTrackManager = _audioTrackManagerProvider();
                if (audioTrackManager == null || !(_roomControllerProvider()?.IsConnectedToRoom ?? false))
                    return;

                // An input mode switch in a text-only session has no microphone to ensure, and must not
                // enumerate devices to find that out.
                if (!IsMicrophoneAllowed)
                    return;

                IMicrophoneSource trackedSource;
                lock (_trackedMicrophoneSourceLock)
                {
                    trackedSource = _trackedMicrophoneSource;
                }

                if (trackedSource != null && !republishIfAlreadyPublished)
                    return;

                IMicrophoneSourceFactory microphoneFactory = ResolveMicrophoneFactory();
                if (microphoneFactory == null)
                    return;

                int? microphoneIndex = trackedSource != null
                    ? (int?)ResolveRecoveryMicrophoneIndex(
                        trackedSource,
                        MicrophoneSessionInvalidationReason.RouteChanged,
                        microphoneFactory)
                    : null;

                await PublishMicrophoneAsync(microphoneIndex, publishSessionErrors: true, ct).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            }
            finally
            {
                _microphoneRefreshGate.Release();
            }
        }

        // A null index opens the player's preferred device.
        private async Task PublishMicrophoneAsync(int? microphoneIndex, bool publishSessionErrors, CancellationToken ct)
        {
            // A contended native lifecycle wait resumes on the thread pool. Device discovery and
            // source construction use Unity microphone/component APIs and must start on main.
            if (!UnityScheduler.Instance.IsMainThread())
            {
                await UnityScheduler.PostAsync<Task>(() => PublishMicrophoneAsync(microphoneIndex, publishSessionErrors, ct))
                    .Unwrap().ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
                return;
            }

            // Every path that opens the microphone ends here: listening, an input mode switch, a device
            // change, a route recovery. A text-only session stops them all in one place, before a device
            // is looked for or a source created, which on some platforms is what asks for permission.
            if (!IsMicrophoneAllowed)
            {
                _logger?.Debug("Microphone publish skipped: the session is text-only (microphone not allowed).");
                return;
            }

            AudioTrackManager audioTrackManager = _audioTrackManagerProvider();
            if (audioTrackManager == null || !(_roomControllerProvider()?.IsConnectedToRoom ?? false))
            {
                _logger?.Warning(
                    "Microphone publish aborted because the room audio path is not initialized.");
                return;
            }

            IMicrophoneSourceFactory microphoneFactory = ResolveMicrophoneFactory();
            if (microphoneFactory == null)
            {
                _logger?.Error(
                    "Microphone publish failed: IMicrophoneSourceFactory not registered.");
                return;
            }

            // Keep the calling Unity context: source creation below allocates GameObjects.
            if (!await EnsureMicrophonePermissionAsync(ct))
            {
                const string message = "Microphone access was denied. Allow microphone access in system privacy settings " +
                                       "and try again. On macOS, open System Settings > Privacy & Security > Microphone.";
                _logger?.Warning(message);
                if (publishSessionErrors)
                    _eventHubProvider()?.Publish(SessionError.Create(SessionErrorCodes.AudioMicPermissionDenied,
                        message, null, true));
                return;
            }

            // A permission dialog can outlive the room that initiated capture.
            ct.ThrowIfCancellationRequested();
            if (!IsMicrophoneAllowed || !(_roomControllerProvider()?.IsConnectedToRoom ?? false))
                return;

            ResolvedMicrophoneTarget target = ResolveRequestedTarget(microphoneFactory,
                microphoneIndex ?? ResolvePreferredMicrophoneIndex(microphoneFactory));
            if (target.UsingPlatformDefaultFallback)
                _logger?.Debug(
                    "Microphone enumeration returned no devices; attempting platform default fallback.");

            IMicrophoneSource microphoneSource = null;
            try
            {
                microphoneSource = microphoneFactory.Create(target.DeviceName, target.DeviceIndex, _gameObjectProvider());
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Error) == true)
                    _logger?.Error($"Microphone publish failed while creating microphone source: {ex}");
                if (publishSessionErrors)
                    PublishMicrophonePublishFailure(target.UsingPlatformDefaultFallback);
                return;
            }

            ConfigureMicrophoneProcessing(microphoneSource,
                _currentResolvedTurnTakingOptionsProvider() ?? ResolvedTurnTakingOptions.DefaultHandsFree);
            if (microphoneSource is IMicrophoneAudioProcessing processing)
                processing.SetSpeakerPlaybackActive(_speakerPlaybackActive);
            UntrackCurrentMicrophoneSource();
            MicrophonePublishResult result = await audioTrackManager.PublishMicrophoneAsync(microphoneSource,
                AudioPublishOptions.DefaultMicrophone).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);

            if (!result.Succeeded)
            {
                UnityScheduler.Instance.ScheduleOnMainThread(() => microphoneSource.Dispose());
                if (publishSessionErrors)
                    PublishMicrophonePublishFailure(target.UsingPlatformDefaultFallback, result);
                return;
            }

            TrackMicrophoneSource(microphoneSource);
        }

        private async Task<bool> EnsureMicrophonePermissionAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var completion = new TaskCompletionSource<bool>();
            using (ct.Register(() => completion.TrySetCanceled(ct)))
            {
                UnityScheduler.Instance.ScheduleOnMainThread(() =>
                {
                    if (completion.Task.IsCompleted)
                        return;

                    try
                    {
                        // Unknown, NotRequested and Denied are requested, not refused: a browser settles
                        // Unknown only when asked, and Android asks again after a refusal.
                        if (MicrophoneAccessRules.AllowsCapture(_permissionService.GetMicrophoneAccess()))
                            completion.TrySetResult(true);
                        else
                            _permissionService.RequestMicrophoneAccess(access =>
                                completion.TrySetResult(MicrophoneAccessRules.AllowsCapture(access)));
                    }
                    catch (Exception ex)
                    {
                        completion.TrySetException(ex);
                    }
                });
                bool granted = await completion.Task.ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
                ct.ThrowIfCancellationRequested();
                return granted;
            }
        }

        internal static void ConfigureMicrophoneProcessing(IMicrophoneSource microphoneSource,
            ResolvedTurnTakingOptions options)
        {
            microphoneSource.EnableAcousticEchoCancellation = options.EnableAcousticEchoCancellation;
            if (microphoneSource is IMicrophoneAudioProcessing processing)
            {
                processing.EnableNoiseSuppression = options.EnableNoiseSuppression;
                processing.EnableAutomaticGainControl = options.EnableAutomaticGainControl;
            }
        }

        private void PublishMicrophonePublishFailure(bool usingPlatformDefaultFallback,
            MicrophonePublishResult result = default)
        {
            // A platform that explains the failure (for example a browser that denied permission) knows
            // more than the device enumeration does, so its reason wins.
            if (result.FailureCode is SessionErrorCodes.AudioMicPermissionDenied
                or SessionErrorCodes.AudioMicUnavailable)
            {
                _eventHubProvider()?.Publish(SessionError.Create(result.FailureCode, result.FailureMessage,
                    null, true));
                return;
            }

            if (usingPlatformDefaultFallback)
            {
                _logger?.Warning(
                    "Microphone enumeration returned no devices and platform default fallback failed.");
                _eventHubProvider()?.Publish(SessionError.Create(SessionErrorCodes.AudioMicUnavailable,
                    "No microphone devices detected", null, true));
                return;
            }

            _logger?.Error(string.IsNullOrEmpty(result.FailureMessage)
                ? "Failed to publish microphone."
                : $"Failed to publish microphone: {result.FailureMessage}");
            _eventHubProvider()?.Publish(SessionError.Create(SessionErrorCodes.AudioMicPublishFailed,
                result.FailureMessage ?? "Failed to publish microphone audio", null, true));
        }

        private IMicrophoneSourceFactory ResolveMicrophoneFactory()
        {
            IMicrophoneSourceFactory microphoneFactory = _microphoneSourceFactoryProvider();
            if (microphoneFactory != null)
                return microphoneFactory;

            ITransportProvider transportProvider = _transportProviderProvider();
            if (transportProvider == null)
                return null;

            microphoneFactory = transportProvider.CreateMicrophoneFactory();
            _setMicrophoneSourceFactory(microphoneFactory);
            return microphoneFactory;
        }

        private ResolvedMicrophoneTarget ResolveRequestedTarget(IMicrophoneSourceFactory microphoneFactory,
            int microphoneIndex)
        {
            string[] devices = microphoneFactory.GetAvailableDevices() ?? Array.Empty<string>();
            if (devices.Length == 0)
                return new ResolvedMicrophoneTarget(null, 0, true);

            int deviceIndex = Mathf.Clamp(microphoneIndex, 0, devices.Length - 1);
            return new ResolvedMicrophoneTarget(devices[deviceIndex], deviceIndex, false);
        }

        private int ResolvePreferredMicrophoneIndex(IMicrophoneSourceFactory microphoneFactory)
        {
            string[] devices = microphoneFactory.GetAvailableDevices() ?? Array.Empty<string>();
            if (devices.Length == 0)
                return 0;

            IMicrophoneDeviceService microphoneDeviceService = _microphoneDeviceServiceProvider();
            if (microphoneDeviceService == null)
                return 0;

            int preferredIndex =
                microphoneDeviceService.ResolvePreferredDeviceIndex(_preferredMicrophoneDeviceIdProvider());
            if (preferredIndex < 0 || preferredIndex >= devices.Length)
                return 0;

            return preferredIndex;
        }

        private int ResolveRecoveryMicrophoneIndex(IMicrophoneSource source, MicrophoneSessionInvalidationReason reason,
            IMicrophoneSourceFactory microphoneFactory)
        {
            string[] devices = microphoneFactory.GetAvailableDevices() ?? Array.Empty<string>();
            if (devices.Length == 0)
                return 0;

            if (reason == MicrophoneSessionInvalidationReason.DeviceChanged)
            {
                IMicrophoneDeviceService microphoneDeviceService = _microphoneDeviceServiceProvider();
                if (microphoneDeviceService != null)
                {
                    int preferredIndex =
                        microphoneDeviceService.ResolvePreferredDeviceIndex(_preferredMicrophoneDeviceIdProvider());
                    if (preferredIndex >= 0 && preferredIndex < devices.Length)
                        return preferredIndex;
                }

                return 0;
            }

            int matchedIndex = FindDeviceIndex(devices, source?.DeviceName);
            if (matchedIndex >= 0)
                return matchedIndex;

            return Mathf.Clamp(source?.DeviceIndex ?? 0, 0, devices.Length - 1);
        }

        private static int FindDeviceIndex(string[] devices, string deviceName)
        {
            if (devices == null || devices.Length == 0 || string.IsNullOrWhiteSpace(deviceName))
                return -1;

            for (int i = 0; i < devices.Length; i++)
            {
                if (string.Equals(devices[i], deviceName, StringComparison.Ordinal) ||
                    string.Equals(devices[i], deviceName, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            return -1;
        }

        private void TrackMicrophoneSource(IMicrophoneSource microphoneSource)
        {
            IMicrophoneSource previousSource;
            lock (_trackedMicrophoneSourceLock)
            {
                previousSource = _trackedMicrophoneSource;
                _trackedMicrophoneSource = microphoneSource;
            }

            if (previousSource != null)
                previousSource.SessionInvalidated -= HandleTrackedMicrophoneInvalidated;

            if (microphoneSource != null)
            {
                microphoneSource.SessionInvalidated += HandleTrackedMicrophoneInvalidated;
                _levelProbe = microphoneSource as IMicrophoneLevelProbe;
                StartMicrophoneLevelGate(microphoneSource);
                StartClientVoiceActivityDetection(microphoneSource);
            }
        }

        private void UntrackCurrentMicrophoneSource()
        {
            IClientVoiceActivityDetector detector;
            IMicrophoneSource previousSource;
            lock (_trackedMicrophoneSourceLock)
            {
                detector = _clientVoiceActivityDetector;
                _clientVoiceActivityDetector = null;
                previousSource = _trackedMicrophoneSource;
                _trackedMicrophoneSource = null;
            }

            if (previousSource != null)
                previousSource.SessionInvalidated -= HandleTrackedMicrophoneInvalidated;

            _levelProbe = null;
            StopMicrophoneLevelGate();

            if (detector != null)
                UnityScheduler.Instance.ScheduleOnMainThread(detector.Dispose);
        }

        /// <summary>
        ///     Starts noticing, from the microphone's own loudness, when the player begins talking.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Unconditional, unlike the Silero detector below: this costs an add and a multiply
        ///         per sample, runs on every platform, and answers a question every project has — a
        ///         character that only reacts once the service's verdict returns looks like it
        ///         noticed you late. A transport whose microphone does not expose PCM simply does
        ///         not get it, and everything else behaves exactly as before.
        ///     </para>
        /// </remarks>
        private void StartMicrophoneLevelGate(IMicrophoneSource microphoneSource)
        {
            if (microphoneSource is not IMicrophonePcmSource pcmSource)
                return;

            // The gate names itself in its own callback, so the main thread can tell a word from
            // the live gate apart from one queued by a gate that has since been stopped.
            MicrophoneLevelGate gate = null;
            gate = new MicrophoneLevelGate((isActive, level) =>
            {
                MicrophoneLevelGate speaker = gate;
                UnityScheduler.Instance.ScheduleOnMainThread(() =>
                {
                    // Stop publishes its closing word inline when it runs on the main thread, while
                    // an edge raised on the audio thread a moment earlier is still queued behind
                    // it. Ungated, that queued word arrives last and leaves every listener holding
                    // "the player is talking" for a microphone that no longer exists — and nothing
                    // can clear it, because the source that would have is gone.
                    if (!ReferenceEquals(_microphoneLevelGate, speaker)) return;

                    _eventHubProvider()?.Publish(LocalPlayerActivityChanged.Create(
                        isActive, LocalPlayerActivitySource.Microphone, level));
                });
            });

            lock (_trackedMicrophoneSourceLock)
            {
                if (!ReferenceEquals(_trackedMicrophoneSource, microphoneSource) ||
                    _microphoneLevelGate != null)
                {
                    return;
                }

                _levelGateSource = pcmSource;
                _microphoneLevelGate = gate;
                // Subscribed while the fields are still guarded. Outside the lock a stop running
                // concurrently would unsubscribe a handler that had not been attached yet and then
                // this line would attach it to a source nothing will ever detach it from.
                pcmSource.PcmFrame += HandleLevelGatePcmFrame;
            }
        }

        /// <summary>
        ///     Loudness of the published microphone for a level meter, 0 to 1. See
        ///     <see cref="Convai.Runtime.Facades.ConvaiAudio.MicrophoneLevel" />.
        /// </summary>
        internal float MicrophoneLevel
        {
            get
            {
                if (_levelGateSource != null) return _microphoneLevelMeter.Level;

                IMicrophoneLevelProbe probe = _levelProbe;
                if (probe == null || !probe.IsLevelAvailable) return 0f;

                float level = probe.ReadLevel();
                return float.IsNaN(level) || level < 0f ? 0f : level > 1f ? 1f : level;
            }
        }

        /// <summary>Whether the published microphone exposes the samples its level is measured from.</summary>
        internal bool IsMicrophoneLevelAvailable =>
            _levelGateSource != null || _levelProbe?.IsLevelAvailable == true;

        private void StopMicrophoneLevelGate()
        {
            MicrophoneLevelGate gate;
            IMicrophonePcmSource source;
            lock (_trackedMicrophoneSourceLock)
            {
                gate = _microphoneLevelGate;
                source = _levelGateSource;
                // Cleared before unsubscribing, so a frame already in flight on the audio thread
                // finds nothing to feed rather than a gate that is being torn down.
                _microphoneLevelGate = null;
                _levelGateSource = null;
            }

            if (source != null) source.PcmFrame -= HandleLevelGatePcmFrame;

            // The adapter has the last word, rather than the gate's own reset. A frame already in
            // flight on the audio thread can still be inside Observe while this runs, and if its
            // rising edge reached the main thread after the gate's falling one, a consumer would be
            // left holding "the player is talking" for a microphone that no longer exists — and
            // nothing would ever arrive to clear it. Saying it here, after the unsubscribe, means
            // the closing word is always the last one published.
            gate?.Reset();
            _microphoneLevelMeter.Reset();
            UnityScheduler.Instance.ScheduleOnMainThread(() => _eventHubProvider()?.Publish(
                LocalPlayerActivityChanged.Create(false, LocalPlayerActivitySource.Microphone)));
        }

        /// <summary>
        ///     Main thread. Keeps the level gate from hearing the character through the player's
        ///     speakers, using the room-wide answer the SDK already keeps.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Room-wide is the point. Any character's audio comes out of the same speakers, so
        ///         asking whether <i>this</i> character is talking would leave a character that is
        ///         silent turning to the player every time the one beside it answered.
        ///         <c>IsAnyCharacterAudioPlaying</c> is that answer and the SDK maintains it
        ///         already; this only asks it on the thread it is safe to ask on. It counts only
        ///         audio that is playing: a track ducked in a pause between sentences is silent, so
        ///         it leaves the gate listening while the player talks over the pause.
        ///     </para>
        ///     <para>
        ///         Echo cancellation, where it is genuinely running, removes the sound before it is
        ///         ever measured — so a project that has it keeps hearing the player through its own
        ///         character. A configured preference is not proof it initialized, so the source's
        ///         live answer is what is asked.
        ///     </para>
        /// </remarks>
        public void RefreshMicrophoneEchoSuppression()
        {
            // Update even without a PCM gate: unsupported processing still needs speaker protection,
            // and publishing can consume this state before the native source is constructed.
            bool characterAudible = _audioTrackManagerProvider()?.IsAnyCharacterAudioPlaying ?? false;
            _speakerPlaybackActive = characterAudible;
            MicrophoneProcessing?.SetSpeakerPlaybackActive(characterAudible);
            MicrophoneLevelGate gate = _microphoneLevelGate;
            if (gate == null) return;

            // A muted microphone stops delivering frames at all — the transport returns from its
            // audio callback before raising the processed-audio event — so a gate that was open
            // when the mute landed can never observe the silence that would close it, and whatever
            // it last said stands until the player speaks and stops again. Mute yourself mid
            // sentence and the character goes on treating you as talking.
            //
            // Read as state rather than intercepted as a call, because several paths mute through
            // the track manager directly and never pass through this adapter's own SetMicMuted.
            // Reset says the closing word once and is silent on every tick after it.
            if (IsMicMuted)
            {
                gate.Reset();
                return;
            }

            bool echoCancelled = _levelGateSource?.IsAcousticEchoCancellationActive == true;
            gate.SetSuppressed(characterAudible && !echoCancelled);
        }

        /// <summary>
        ///     Audio thread. Measures loudness and nothing else.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Deliberately free of every other question. Whether a character is audible is asked
        ///         in <see cref="RefreshMicrophoneEchoSuppression" /> on the main thread instead, because
        ///         that answer walks a collection the main thread mutates as characters join and leave —
        ///         reading it from the audio callback could throw mid-frame, and the lock it would need
        ///         is one the audio thread must never wait on.
        ///     </para>
        /// </remarks>
        private void HandleLevelGatePcmFrame(float[] samples, int channels, int sampleRate)
        {
            // The meter is never suppressed. Only the gate decides whether a sound is the player, so
            // only the gate goes deaf while a character is audible.
            _microphoneLevelMeter.Observe(samples, channels, sampleRate);
            _microphoneLevelGate?.Observe(samples, channels, sampleRate);
        }

        /// <summary>
        ///     Whether echo cancellation is live on the microphone the client barge-in detector
        ///     listens to, or null while no detector is running (WebGL, detection off, not started).
        /// </summary>
        internal bool? ClientBargeInAecActive
        {
            get
            {
                lock (_trackedMicrophoneSourceLock)
                {
                    if (_clientVoiceActivityDetector == null) return null;
                    return _levelGateSource?.IsAcousticEchoCancellationActive == true;
                }
            }
        }

        private void StartClientVoiceActivityDetection(IMicrophoneSource microphoneSource)
        {
            ResolvedTurnTakingOptions options =
                _currentResolvedTurnTakingOptionsProvider() ?? ResolvedTurnTakingOptions.DefaultHandsFree;
            if (options.ClientBargeInMode != Room.ClientBargeInMode.Silero)
                return;

            if (microphoneSource is not IMicrophonePcmSource pcmSource)
            {
                _logger?.Warning(
                    "Client-side Silero VAD is enabled but the active microphone transport does not expose PCM. Server interruption remains active.");
                return;
            }

            IClientVoiceActivityDetectorFactory factory = ClientVoiceActivityDetectorFactoryRegistry.Factory;
            if (factory == null)
            {
                _logger?.Warning(
                    "Client-side Silero VAD is enabled but its module is unavailable (it is excluded on WebGL and needs com.unity.ai.inference 2.2.1 or a later 2.x version). Server interruption remains active.");
                return;
            }

            UnityScheduler.Instance.ScheduleOnMainThread(() =>
            {
                lock (_trackedMicrophoneSourceLock)
                {
                    if (!ReferenceEquals(_trackedMicrophoneSource, microphoneSource) ||
                        _clientVoiceActivityDetector != null)
                        return;
                }

                IClientVoiceActivityDetector detector;
                // One holdoff per detector: the detector polls this on the main thread every frame.
                var holdoff = new CharacterAudibleHoldoff();
                try
                {
                    detector = factory.Create(
                        pcmSource,
                        _gameObjectProvider(),
                        () => holdoff.ShouldProcess(
                            _audioTrackManagerProvider()?.HasActiveCharacterAudioPlayback ?? false,
                            _replyPausedProvider(),
                            Time.unscaledTimeAsDouble),
                        state => _eventHubProvider()?.Publish(state),
                        _logger);
                }
                catch (Exception ex)
                {
                    if (_logger?.IsEnabled(LogLevel.Warning) == true)
                        _logger?.Warning(
                        $"Client-side Silero VAD could not start ({ex.Message}). Server interruption remains active.");
                    return;
                }

                lock (_trackedMicrophoneSourceLock)
                {
                    if (ReferenceEquals(_trackedMicrophoneSource, microphoneSource) &&
                        _clientVoiceActivityDetector == null)
                    {
                        _clientVoiceActivityDetector = detector;
                        return;
                    }
                }

                detector?.Dispose();
            });
        }

        private void HandleTrackedMicrophoneInvalidated(IMicrophoneSource microphoneSource,
            MicrophoneSessionInvalidationReason reason)
        {
            HandleTrackedMicrophoneInvalidatedAsync(microphoneSource, reason).Forget("Microphone recovery");
        }

        private async Task HandleTrackedMicrophoneInvalidatedAsync(IMicrophoneSource microphoneSource,
            MicrophoneSessionInvalidationReason reason)
        {
            if (microphoneSource == null)
                return;

            lock (_trackedMicrophoneSourceLock)
            {
                if (!ReferenceEquals(_trackedMicrophoneSource, microphoneSource))
                    return;
            }

            // A format change can land while publication or drain still owns the gate. Queue it
            // rather than dropping the source's one invalidation signal; recheck its identity below.
            await ConvaiTimers.WaitAsync(_microphoneRefreshGate).ConfigureAwait(ApiAwait.ResumeOnCapturedContext);

            try
            {
                lock (_trackedMicrophoneSourceLock)
                {
                    if (!ReferenceEquals(_trackedMicrophoneSource, microphoneSource))
                        return;
                }

                AudioTrackManager audioTrackManager = _audioTrackManagerProvider();
                if (audioTrackManager == null || !audioTrackManager.IsCurrentMicrophoneSource(microphoneSource))
                    return;

                IMicrophoneSourceFactory microphoneFactory = ResolveMicrophoneFactory();
                if (microphoneFactory == null)
                    return;

                int recoveryIndex = await UnityScheduler.PostAsync(() =>
                        ResolveRecoveryMicrophoneIndex(microphoneSource, reason, microphoneFactory))
                    .ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
                if (_logger?.IsEnabled(LogLevel.Info) == true)
                    _logger?.Info(
                    $"Recovering live microphone after {reason} (deviceIndex={recoveryIndex}).");
                await PublishMicrophoneAsync(recoveryIndex, publishSessionErrors: true, CancellationToken.None)
                    .ConfigureAwait(ApiAwait.ResumeOnCapturedContext);
            }
            finally
            {
                _microphoneRefreshGate.Release();
            }
        }

        public bool SetCharacterMuted(string characterId, bool muted)
        {
            if (string.IsNullOrEmpty(characterId))
                return false;

            AudioTrackManager audioTrackManager = _audioTrackManagerProvider();
            if (audioTrackManager != null)
                return audioTrackManager.SetCharacterAudioMuted(characterId, muted);

            // Before a room exists the registry holds the mute; the track manager applies it when
            // the character's audio registers.
            if (_agentRegistry == null || !_agentRegistry.TryGetCharacter(characterId, out _))
                return false;
            _agentRegistry.SetCharacterMuted(characterId, muted);
            return true;
        }

        public bool IsCharacterMuted(string characterId)
        {
            if (string.IsNullOrEmpty(characterId))
                return false;

            AudioTrackManager audioTrackManager = _audioTrackManagerProvider();
            if (audioTrackManager != null)
                return audioTrackManager.IsCharacterAudioMuted(characterId);

            return _agentRegistry != null && _agentRegistry.TryGetCharacter(characterId, out _) &&
                   _agentRegistry.IsCharacterMuted(characterId);
        }

        private readonly struct ResolvedMicrophoneTarget
        {
            internal ResolvedMicrophoneTarget(string deviceName, int deviceIndex, bool usingPlatformDefaultFallback)
            {
                DeviceName = deviceName;
                DeviceIndex = deviceIndex;
                UsingPlatformDefaultFallback = usingPlatformDefaultFallback;
            }

            internal string DeviceName { get; }
            internal int DeviceIndex { get; }
            internal bool UsingPlatformDefaultFallback { get; }
        }
    }
}
