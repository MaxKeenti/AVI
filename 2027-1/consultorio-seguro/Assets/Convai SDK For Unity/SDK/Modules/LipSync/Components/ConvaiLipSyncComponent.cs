using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Abstractions;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models.LipSync;
using Convai.Domain.Types;
using Convai.Modules.LipSync.Profiles;
using Convai.Runtime.Components;
using Convai.Runtime.Core;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Core.Modules;
using Convai.Runtime.Room;
using Convai.Runtime.Logging;
using Convai.Shared.Compatibility;
using UnityEngine;
using ILogger = Convai.Domain.Logging.ILogger;

namespace Convai.Modules.LipSync
{
    /// <summary>
    ///     Thin MonoBehaviour shell that delegates runtime lip sync behavior to dedicated services.
    /// </summary>
    [AddComponentMenu("Convai/Lip Sync/Convai Lip Sync")]
    public sealed class ConvaiLipSyncComponent : MonoBehaviour, ILipSyncCapabilitySource,
        IConvaiModule, IInjectable<IConvaiCharacterDependencies>
    {
        // Section grouping lives in ConvaiLipSyncComponentEditor's Convai sections; [Header]
        // attributes here would render the same titles a second time inside those sections.
        [SerializeField]
        private string _lockedProfileId = LipSyncProfileId.ARKitValue;

        [SerializeField] private ConvaiLipSyncMapAsset _mapping;
        [SerializeField] private List<SkinnedMeshRenderer> _targetMeshes = new();

        [SerializeField] [Range(0f, 0.9f)]
        private float _smoothingFactor = 0.5f;

        [SerializeField] [Range(0.05f, 2f)] private float _fadeOutDuration = 0.2f;

        [Tooltip("How long the mouth takes to come to rest after the character's last word. The close " +
                 "continues the motion the animation left off with and settles like a jaw relaxing. " +
                 "Fade Out Duration is the quicker cut used when the character is interrupted.")]
        [SerializeField] [Range(0.1f, 1f)] private float _settleDuration = 0.35f;

        [Tooltip("Ramp from the current pose into the first played frames at playback start. 0 disables it.")]
        [SerializeField] [Range(0f, 0.5f)] private float _fadeInDuration = 0.1f;

        [SerializeField] [Range(-0.5f, 0.5f)] private float _timeOffset;

        [SerializeField]
        private LipSyncLatencyMode _latencyMode = LipSyncLatencyMode.Balanced;

        [SerializeField] [Range(1f, 10f)] private float _maxBufferedSeconds = 3f;
        [SerializeField] [Range(0.05f, 0.3f)] private float _minResumeHeadroomSeconds = 0.12f;
        private IEventHub _eventHub;
        private ICharacterIdentitySource _identitySource;
        private bool _isInjected;
        private ILogger _logger;
        private string _lastMappingWarning;
        private LipSyncProfileId _activeProfile;

        // Preserve the lifecycle diagnostics' source tag after folding their owner into this component.
        private const string LifecycleLogSource = "LipSyncLifecycleOrchestrator.cs";
        private IConvaiRoomAudioService _roomAudioService;
        private bool _isRuntimePaused;
        private bool _awake;
        private ConvaiManager _manager;
        private ConvaiManager _registeredManager;

        private LipSyncRuntimeController _runtimeController;
        /// <summary>Currently active profile id used by this component.</summary>
        public LipSyncProfileId ActiveProfile
        {
            get
            {
                if (_activeProfile.IsValid) return _activeProfile;

                return new LipSyncProfileId(LipSyncProfileId.Normalize(_lockedProfileId));
            }
        }

        /// <summary>Inspector-configured profile id normalized into a value object.</summary>
        public LipSyncProfileId LockedProfile => new(_lockedProfileId);

        /// <summary>Whether the playback engine is currently playing or starving.</summary>
        public bool IsPlaying => _runtimeController?.IsPlaying ?? false;

        /// <summary>Whether smooth fade-out is currently in progress.</summary>
        public bool IsFadingOut => _runtimeController?.IsFadingOut ?? false;

        /// <summary>Whether this component currently has remaining talking time.</summary>
        internal bool IsTalking => GetTalkingTimeRemaining() > 0f;

        /// <summary>Current playback engine state.</summary>
        public PlaybackState EngineState => _runtimeController?.EngineState ?? PlaybackState.Idle;

        /// <summary>Whether runtime lifecycle has paused LipSync presentation ticks.</summary>
        public bool IsPresentationPaused => _isRuntimePaused;

        /// <summary>Configured target meshes receiving blendshape output.</summary>
        public IReadOnlyList<SkinnedMeshRenderer> TargetMeshes => _targetMeshes;

        /// <summary>Inspector-assigned mapping asset, if any.</summary>
        public ConvaiLipSyncMapAsset Mapping => _mapping;

        /// <summary>Effective runtime mapping after profile-default fallback resolution.</summary>
        public ConvaiLipSyncMapAsset EffectiveMapping
        {
            get
            {
                LipSyncRuntimeConfig config = BuildRuntimeConfig();
                return LipSyncCapabilityResolver.ResolveEffectiveMapping(config);
            }
        }

        private void Awake()
        {
            EnsureServices();
            InitializeAndBindRuntime(BuildRuntimeConfig(), true);
            _awake = true;
            SyncModuleRegistration();
        }

        // The character can inject before Awake (the manager runs first) or after it (a spawned prefab), so the
        // module registers once both have happened, as it did when it registered from Awake.
        void IInjectable<IConvaiCharacterDependencies>.InjectDependencies(IConvaiCharacterDependencies dependencies)
        {
            _manager = dependencies?.Manager;
            if (_awake) SyncModuleRegistration();
        }

        private void SyncModuleRegistration()
        {
            if (_registeredManager == _manager) return;

            if (_registeredManager != null) _registeredManager.UnregisterModule(this);
            _registeredManager = _manager;
            if (_registeredManager != null) _registeredManager.RegisterModule(this);
        }

        private void LateUpdate()
        {
            if (!_isRuntimePaused)
                _runtimeController?.Tick(Time.deltaTime);
        }

        private void OnEnable()
        {
            EnsureServices();
            bool isPlaying = UnityEngine.Application.isPlaying;
            LipSyncRuntimeConfig config = BuildRuntimeConfig();
            if (isPlaying) InitializeAndBindRuntime(config, true);
        }

        private void OnDisable()
        {
            _runtimeController?.UnbindAndReset();
        }

        private void OnDestroy()
        {
            if (_registeredManager != null) _registeredManager.UnregisterModule(this);
            _registeredManager = null;
            _runtimeController?.Dispose();
        }

        private void OnValidate()
        {
            ApplyLatencyPreset();
            EnsureServices();
            bool isPlaying = UnityEngine.Application.isPlaying;
            LipSyncRuntimeConfig config = BuildRuntimeConfig();
            _activeProfile = config.ProfileId;
            if (isPlaying && _runtimeController.IsInitialized) ConfigureRuntime(this, config, false);
        }

        /// <summary>
        ///     Builds transport options for room negotiation from the active profile and effective source schema.
        /// </summary>
        public bool TryGetLipSyncTransportOptions(out LipSyncTransportOptions options)
        {
            EnsureServices();
            return LipSyncCapabilityResolver.TryGetTransportOptions(BuildRuntimeConfig(), out options);
        }

        /// <summary>
        ///     Injects required runtime services for event-driven lip sync playback.
        /// </summary>
        internal void Inject(IEventHub eventHub, ILogger logger = null)
        {
            EnsureServices();
            LipSyncRuntimeConfig config = BuildRuntimeConfig();
            bool shouldBindNow = enabled && isActiveAndEnabled;
            _eventHub = eventHub ?? throw new ArgumentNullException(nameof(eventHub));
            _logger = logger;
            _isInjected = true;
            InitializeAndBindRuntime(config, shouldBindNow);
        }

        /// <summary>Returns estimated remaining talking time in seconds.</summary>
        internal float GetTalkingTimeRemaining() => _runtimeController?.GetTalkingTimeRemaining() ?? 0f;

        /// <summary>Returns elapsed talking time in seconds from stream playback start.</summary>
        internal float GetTalkingTimeElapsed() => _runtimeController?.GetTalkingTimeElapsed() ?? 0f;

        /// <summary>Total duration currently buffered in the runtime ring buffer.</summary>
        public float GetTotalBufferedDuration() => _runtimeController?.GetTotalBufferedDuration() ?? 0f;

        /// <summary>
        ///     Where the response being shown ends, as far as lip-sync playback can tell. Consumed
        ///     through <c>ISpeechPlaybackWitness</c> by the modules that wind a performance down.
        /// </summary>
        internal Convai.Runtime.Embodiment.Speech.SpeechPlaybackReading GetSpeechPlaybackReading() =>
            _runtimeController?.GetSpeechPlaybackReading() ?? Convai.Runtime.Embodiment.Speech.SpeechPlaybackReading.None;

        /// <summary>Total duration of all frames received since stream start.</summary>
        public float GetTotalStreamDuration() => _runtimeController?.GetTotalStreamDuration() ?? 0f;

        /// <summary>Current headroom between buffer end and playback position. Negative means starving.</summary>
        public float GetHeadroom() => _runtimeController?.GetHeadroom() ?? 0f;

        /// <summary>
        ///     Returns a zero-allocation snapshot of the current blendshape output values.
        /// </summary>
        public BlendshapeSnapshot GetBlendshapeSnapshot() => _runtimeController?.GetBlendshapeSnapshot() ?? default;

        private void EnsureServices() => _runtimeController ??= new LipSyncRuntimeController();

        private void InitializeAndBindRuntime(in LipSyncRuntimeConfig config, bool shouldBindNow)
        {
            ConfigureRuntime(this, config, true);
            if (!EnsureRuntimePrerequisites(this)) return;
            if (shouldBindNow) TryBindRuntimeIfInjected(this);
        }

        private void ConfigureRuntime(Component context, in LipSyncRuntimeConfig config, bool ensureInitialized)
        {
            _activeProfile = config.ProfileId;
            ConvaiLipSyncMapAsset effectiveMapping =
                LipSyncCapabilityResolver.ResolveEffectiveMapping(config, out string mappingWarning);
            WarnMappingFallbackOnce(context, mappingWarning);
            if (ensureInitialized)
            {
                _runtimeController.EnsureInitialized(context, config, effectiveMapping);
                return;
            }

            if (_runtimeController.IsInitialized) _runtimeController.Reconfigure(config, effectiveMapping);
        }

        private void WarnMappingFallbackOnce(Component context, string warning)
        {
            if (warning == null || warning == _lastMappingWarning) return;

            _lastMappingWarning = warning;
            string owner = context != null ? context.name : "(unknown)";
            ConvaiLogger.Warning($"[Convai LipSync] '{owner}': {warning}", LogCategory.LipSync, callerFilePath: LifecycleLogSource);
        }

        private bool EnsureRuntimePrerequisites(Component context)
        {
            if (!LipSyncProfileCatalog.TryGetProfile(_activeProfile, out _))
                return Disable(context,
                    $"[Convai LipSync] Profile '{_activeProfile}' not found. Component disabled.");

            _identitySource ??= context != null ? context.GetComponent<ICharacterIdentitySource>() : null;
            if (_identitySource == null)
                return Disable(context,
                    "[Convai LipSync] No ICharacterIdentitySource found. Component disabled.");

            return !string.IsNullOrWhiteSpace(_identitySource.CharacterId) ||
                   Disable(context,
                       "[Convai LipSync] ICharacterIdentitySource found but CharacterId is empty. Component disabled.");
        }

        private void TryBindRuntimeIfInjected(Component context)
        {
            if (!_isInjected || !EnsureRuntimePrerequisites(context)) return;
            Func<string, bool> matchesCharacter = null;
            if (_identitySource is ConvaiCharacter character) matchesCharacter = character.MatchesCharacterIdentity;
            // Pass the source, not its current value: ConvaiCharacter.Configure can change the ID
            // after this bind, and nothing rebinds lip sync when it does.
            ICharacterIdentitySource identitySource = _identitySource;
            _runtimeController.Bind(_eventHub, () => identitySource.CharacterId, _logger, matchesCharacter);
        }

        private static bool Disable(Component context, string message)
        {
            ConvaiLogger.Error(message, LogCategory.LipSync, callerFilePath: LifecycleLogSource);
            if (context is Behaviour behaviour) behaviour.enabled = false;
            return false;
        }

        private void ApplyLatencyPreset()
        {
            switch (_latencyMode)
            {
                case LipSyncLatencyMode.UltraLowLatency:
                    _maxBufferedSeconds = 1f;
                    _minResumeHeadroomSeconds = 0.05f;
                    break;
                case LipSyncLatencyMode.Balanced:
                    _maxBufferedSeconds = 3f;
                    _minResumeHeadroomSeconds = 0.12f;
                    break;
                case LipSyncLatencyMode.NetworkSafe:
                    _maxBufferedSeconds = 6f;
                    _minResumeHeadroomSeconds = 0.25f;
                    break;
            }
        }

        private LipSyncRuntimeConfig BuildRuntimeConfig() => LipSyncRuntimeConfig.CreateNormalized(
            _lockedProfileId,
            _mapping,
            _targetMeshes,
            _fadeOutDuration,
            _smoothingFactor,
            _timeOffset,
            _maxBufferedSeconds,
            _minResumeHeadroomSeconds,
            _fadeInDuration,
            _settleDuration);

        #region IConvaiModule

        /// <inheritdoc />
        public string ModuleId
        {
            get
            {
                ICharacterIdentitySource identitySource = GetComponent<ICharacterIdentitySource>();
                string characterId = identitySource?.CharacterId?.Trim();
                return string.IsNullOrWhiteSpace(characterId)
                    ? $"convai.lipsync:{ConvaiObjectId.Of(this)}"
                    : $"convai.lipsync:{characterId}:{ConvaiObjectId.Of(this)}";
            }
        }

        /// <inheritdoc />
        public string DisplayName => "Lip Sync";

        /// <inheritdoc />
        public IReadOnlyList<string> RequiredModules => Array.Empty<string>();

        /// <inheritdoc />
        public bool IsActive => enabled && isActiveAndEnabled;

        /// <inheritdoc />
        public ValueTask RegisterAsync(IModuleContext context, CancellationToken ct = default)
        {
            // LipSync module does not register any services.
            return default;
        }

        /// <inheritdoc />
        public ValueTask StartAsync(IModuleContext context, CancellationToken ct = default)
        {
            if (context == null) return default;

            IEventHub eventHub = context.Events;
            ILogger logger = context.Logger;
            _roomAudioService = context.RoomAudio;

            _runtimeController.SetRoomAudioService(_roomAudioService);

            if (eventHub != null)
            {
                Inject(eventHub, logger);
            }

            return default;
        }

        /// <inheritdoc />
        public ValueTask PauseAsync(RuntimePauseReason reason, CancellationToken ct = default)
        {
            _isRuntimePaused = true;
            return default;
        }

        /// <inheritdoc />
        public ValueTask ResumeAsync(CancellationToken ct = default)
        {
            _isRuntimePaused = false;
            return default;
        }

        /// <inheritdoc />
        public ValueTask StopAsync(CancellationToken ct = default)
        {
            _isRuntimePaused = false;
            _runtimeController?.UnbindAndReset();
            return default;
        }

        #endregion
    }
}
