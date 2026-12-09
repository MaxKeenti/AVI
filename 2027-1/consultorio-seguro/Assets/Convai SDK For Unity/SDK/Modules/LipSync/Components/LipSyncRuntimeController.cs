using System;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Embodiment.Speech;
using Convai.Runtime.Logging;
using Convai.Runtime.Room;
using UnityEngine;
using ILogger = Convai.Domain.Logging.ILogger;

namespace Convai.Modules.LipSync
{
    internal sealed class LipSyncRuntimeController : IDisposable
    {
        // Read on every use so the drift monitor and bridge follow ConvaiCharacter.Configure.
        private Func<string> _characterIdSource;
        private Func<string, bool> _matchesCharacter;
        private ConvaiLipSyncBridge _bridge;

        private LipSyncRuntimeConfig _config;

        private IEventHub _eventHub;
        private ILogger _logger = CreateLogger(null);
        private IConvaiRoomAudioService _roomAudioService;
        private SkinnedMeshBlendshapeSink _sink;

        // Last audio timeline position, held while the timeline has no target (audio paused
        // before a sample or media clock binds) so the mouth holds instead of jumping.
        private double _timelineTarget;
        private float? _appliedTimeOffsetOverride;

        private string BoundCharacterId => _characterIdSource?.Invoke()?.Trim() ?? string.Empty;

        public bool IsInitialized { get; private set; }

        public bool IsPlaying => Engine?.IsPlaying ?? false;
        public bool IsFadingOut => Engine?.IsFadingOut ?? false;
        public PlaybackState EngineState => Engine?.State ?? PlaybackState.Idle;
        public LipSyncPlaybackEngine Engine { get; private set; }

        public void EnsureInitialized(Component context, LipSyncRuntimeConfig config,
            ConvaiLipSyncMapAsset effectiveMapping)
        {
            if (!IsInitialized)
            {
                Engine = new LipSyncPlaybackEngine(config.ToEngineConfig());
                Engine.StateChanged += OnEngineStateChanged;
                _sink = new SkinnedMeshBlendshapeSink(context);
                IsInitialized = true;
                if (CanLogDebug)
                    LogDebug(
                        $"Initialized: profile='{config.ProfileId}', targetMeshes={config.TargetMeshes?.Count ?? 0}.");
            }

            Reconfigure(config, effectiveMapping);
        }

        public void Reconfigure(LipSyncRuntimeConfig config, ConvaiLipSyncMapAsset effectiveMapping)
        {
            if (!IsInitialized) return;

            bool profileChanged = _config.ProfileId != config.ProfileId;
            _config = config;
            Engine.Configure(config.ToEngineConfig());
            _sink?.Initialize(config.TargetMeshes, effectiveMapping);
            if (CanLogDebug)
                LogDebug(
                    $"Reconfigure: profile='{config.ProfileId}', profileChanged={profileChanged}, targetMeshes={config.TargetMeshes?.Count ?? 0}, mapping='{effectiveMapping?.name ?? "null"}'.");

            if (profileChanged) RecreateBridgeForCurrentProfile();
        }

        public void SetRoomAudioService(IConvaiRoomAudioService roomAudioService)
        {
            if (ReferenceEquals(_roomAudioService, roomAudioService)) return;

            _roomAudioService = roomAudioService;
            RecreateBridgeForCurrentProfile();
        }

        public void Bind(IEventHub eventHub, Func<string> characterId, ILogger logger,
            Func<string, bool> matchesCharacter = null)
        {
            _eventHub = eventHub;
            _logger = CreateLogger(logger);
            _characterIdSource = characterId;
            _matchesCharacter = matchesCharacter;
            if (CanLogDebug)
                LogDebug(
                    $"Bind requested: initialized={IsInitialized}, eventHubNull={_eventHub == null}, characterId='{BoundCharacterId}', profile='{_config.ProfileId}'.");

            if (!IsInitialized || _eventHub == null || string.IsNullOrWhiteSpace(BoundCharacterId)) return;

            EnsureBridge();
            _bridge.Bind(_eventHub, _characterIdSource, _matchesCharacter);
        }

        public void UnbindAndReset()
        {
            if (CanLogDebug)
                LogDebug($"UnbindAndReset: characterId='{BoundCharacterId}', state='{Engine?.State.ToString() ?? "null"}'.");
            _bridge?.Unbind();
            Engine?.Stop();
            _timelineTarget = 0d;
        }

        public void Tick(float deltaTime)
        {
            if (!IsInitialized || Engine == null) return;

            float dt = Mathf.Clamp(deltaTime, LipSyncConstants.MinDeltaTime, LipSyncConstants.MaxDeltaTimeForFade);

            _bridge?.Tick(dt);

            // The response's audio timeline is the only playback clock: native source samples,
            // WebGL media time, or the wall clock since audio start until one of those binds.
            double smoothingCompensation = FrameSampler.GetTemporalSmoothingCompensationSeconds(
                _config.SmoothingFactor);
            bool discontinuity = false;
            if (_bridge != null && _bridge.TryGetTimelineTarget(out double target))
            {
                _timelineTarget = target;
                discontinuity = _bridge.ConsumeAuthoritativeClockDiscontinuity();
            }

            double compensatedTarget = _timelineTarget + smoothingCompensation;
            if (discontinuity) Engine.BeginTimelineRebaseBlend(compensatedTarget);

            bool updated = Engine.Tick(compensatedTarget, dt);

            _sink?.SetSpeechActive(Engine.IsPlaying || Engine.IsFadingOut);

            if (updated) _sink.Apply(Engine.OutputValues, Engine.ChannelNames);

            // Runs regardless of the monitor's Enabled flag: an override must be restored even
            // after the monitor is switched off, or the engine keeps the tuning offset forever.
            ApplyTimeOffsetOverrideIfChanged();

            if (LipSyncDriftMonitor.Enabled) RecordDriftDiagnostics();
        }

        /// <summary>Applies or restores the drift-monitor's live A/V offset override.</summary>
        private void ApplyTimeOffsetOverrideIfChanged()
        {
            float? requestedOverride = LipSyncDriftMonitor.TimeOffsetOverrideSeconds;
            if (Nullable.Equals(requestedOverride, _appliedTimeOffsetOverride)) return;

            _appliedTimeOffsetOverride = requestedOverride;
            LipSyncEngineConfig baseConfig = _config.ToEngineConfig();
            Engine.Configure(requestedOverride.HasValue
                ? new LipSyncEngineConfig(
                    baseConfig.FadeOutDuration,
                    baseConfig.SmoothingFactor,
                    requestedOverride.Value,
                    baseConfig.MaxBufferedSeconds,
                    baseConfig.MinResumeHeadroomSeconds,
                    baseConfig.FadeInDuration,
                    baseConfig.SettleDuration)
                : baseConfig);
            if (CanLogDebug)
                LogDebug(
                    $"Drift monitor: TimeOffset override {(requestedOverride.HasValue ? $"{requestedOverride.Value * 1000f:F0}ms" : "cleared")}.");
        }

        /// <summary>Feeds the drift monitor one sample per frame. Only runs while the monitor is enabled.</summary>
        private void RecordDriftDiagnostics()
        {
            LipSyncDriftMonitor.TimeSource ??= () => Time.realtimeSinceStartup;

            if (string.IsNullOrEmpty(BoundCharacterId) || _bridge == null) return;

            bool audioActive = _bridge.TryGetTimelineTarget(out double target);
            if (!audioActive) target = _timelineTarget;
            LipSyncDriftMonitor.RecordSample(BoundCharacterId, new LipSyncDriftSample(
                Time.realtimeSinceStartup,
                target,
                Engine.IsPlaying ? Engine.GetHeadroomSeconds(target) : 0f,
                Engine.BufferedDuration,
                Engine.State,
                _bridge.TimelineClockMode,
                audioActive));
        }

        public float GetTalkingTimeRemaining()
        {
            if (Engine == null || !Engine.IsPlaying) return 0f;

            return Engine.GetRemainingSeconds(GetPlaybackElapsedSeconds());
        }

        public float GetTalkingTimeElapsed()
        {
            if (Engine == null || !Engine.IsPlaying) return 0f;

            return Mathf.Max(0f, (float)GetPlaybackElapsedSeconds());
        }

        public float GetTotalBufferedDuration() => Engine?.BufferedDuration ?? 0f;

        /// <summary>Where the response being shown ends, as far as this playback can tell.</summary>
        internal SpeechPlaybackReading GetSpeechPlaybackReading()
        {
            if (_bridge == null || Engine == null) return SpeechPlaybackReading.None;

            return _bridge.GetSpeechPlaybackReading(GetPlaybackElapsedSeconds());
        }

        public float GetTotalStreamDuration() => Engine?.TotalIngressDuration ?? 0f;

        public float GetHeadroom()
        {
            if (Engine == null || !Engine.IsPlaying) return 0f;

            return Engine.GetHeadroomSeconds(GetPlaybackElapsedSeconds());
        }

        private double GetPlaybackElapsedSeconds()
        {
            return _bridge != null && _bridge.TryGetTimelineTarget(out double target)
                ? target
                : _timelineTarget;
        }

        public BlendshapeSnapshot GetBlendshapeSnapshot()
        {
            if (Engine == null || Engine.OutputValues == null || Engine.ChannelNames == null) return default;

            return new BlendshapeSnapshot(Engine.OutputValues, Engine.ChannelNames);
        }

        public void Dispose()
        {
            if (Engine != null) Engine.StateChanged -= OnEngineStateChanged;

            _bridge?.Dispose();
            _bridge = null;
        }

        private void OnEngineStateChanged(PlaybackState prev, PlaybackState next)
        {
            if (CanLogDebug)
                LogDebug(
                    $"Engine state: {prev} -> {next}, buffered={Engine?.BufferedDuration ?? 0f:F3}s, ingress={Engine?.TotalIngressDuration ?? 0f:F3}s, timeline={_timelineTarget:F3}s.");

            // The next stream starts its own timeline; holding this one's position would sample it
            // seconds ahead until its audio binds.
            if (next == PlaybackState.Idle)
            {
                _timelineTarget = 0d;
                _sink?.ResetToZero();
                LogDebug("Engine idle: timeline position and sink reset to zero.");
            }
        }

        private void RecreateBridgeForCurrentProfile()
        {
            if (_bridge == null) return;

            _bridge.Dispose();
            _bridge = null;
            if (_eventHub != null && !string.IsNullOrWhiteSpace(BoundCharacterId))
            {
                EnsureBridge();
                _bridge.Bind(_eventHub, _characterIdSource, _matchesCharacter);
            }
        }

        private void EnsureBridge()
        {
            if (_bridge != null) return;

            if (Engine == null)
            {
                _logger.Error("Runtime engine is not initialized. Bridge binding skipped.", LogCategory.LipSync);
                return;
            }

            _bridge = new ConvaiLipSyncBridge(
                Engine,
                _config.ProfileId,
                _roomAudioService,
                _logger);
            if (CanLogDebug)
                LogDebug($"Bridge created: profile='{_config.ProfileId}', roomAudioServiceNull={_roomAudioService == null}.");
        }

        private static ILogger CreateLogger(ILogger logger) =>
            (logger ?? ConvaiLogger.Instance).WithSource(nameof(LipSyncRuntimeController), LogCategory.LipSync);

        private bool CanLogDebug => _logger.IsEnabled(LogLevel.Debug, LogCategory.LipSync);

        [System.Diagnostics.Conditional("UNITY_EDITOR")]
        [System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
        [System.Diagnostics.Conditional("CONVAI_DEBUG_LOGGING")]
        private void LogDebug(string message) => _logger.Debug(message, LogCategory.LipSync);

    }
}
