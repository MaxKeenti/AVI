/// <summary>
///     ConvaiManager partial: Unity lifecycle callbacks and core initialization.
/// </summary>

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Composition;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Logging;
using Convai.Runtime.Room;
using Convai.Runtime.Utilities;

namespace Convai.Runtime.Components
{
    public partial class ConvaiManager
    {
        private readonly HashSet<RuntimePauseReason> _applicationPauseReasons = new();
        private bool _hasReportedApplicationBackground;
        private bool _hasStarted;
        private bool _isTearingDown;
        private IConvaiSceneServices _sceneServices;

        private void Awake()
        {
            if (ActiveManager != null && ActiveManager != this)
            {
                // In scene-specific mode, promote the newly loaded scene manager and retire the previous one.
                if (!ActiveManager.ShouldPersistAcrossScenes && !ShouldPersistAcrossScenes)
                {
                    ConvaiManager previousManager = ActiveManager;
                    ActiveManager = this;
                    if (previousManager != null)
                        DestroyImmediate(previousManager.gameObject);
                }
                else
                {
                    ConvaiLogger.Debug("Duplicate manager detected, destroying copy.", LogCategory.SDK);
                    DestroyImmediate(gameObject);
                    return;
                }
            }

            ActiveManager = this;

            if (ShouldPersistAcrossScenes)
            {
                if (transform.parent != null) transform.SetParent(null);
                if (UnityEngine.Application.isPlaying) DontDestroyOnLoad(gameObject);
            }

            EnsureRequiredCoreComponents();
        }

        private void Start()
        {
            // Refresh ownership again on Start so scene-discovered player/character components added or
            // finalized during other Awake callbacks are available before ConvaiRoomManager.Start auto-connects.
            RefreshOwnedAgentState();

            // Re-run injection after the Start-time ownership refresh so newly discovered scene characters/player
            // are registered with the agent registry before room startup and remote track events arrive.
            if (_autoInject)
            {
                _host?.InjectOwnedAgents();
            }

            // Startup is deferred to Start() because modules self-register in their Awake(),
            // which runs AFTER ConvaiManager.Awake() (execution order -1100 vs default 0).
            if (ConvaiRuntime?.State == RuntimeState.Created)
            {
                ConvaiLogger.Debug("Starting runtime in Start()", LogCategory.Bootstrap);

                StartRuntimeAsync().Forget("Starting the Convai runtime");
            }

            _hasStarted = true;
            _host?.EnsureFacades(_roomManager);
            SubscribeToFacadeEvents();
            EnsureConversationModeComponents();

            if (ActiveManager == this) RaiseActiveManagerChanged(this);
        }

        private void Update()
        {
            TryConsumeWebGLVoiceStartGesture();
            HandleConversationModeInput();
            TickIdleDeadline();
            SubscribeConversationTargetingEvents();
            TickConversationTargeting();
            TickConversationAvailability();

            if (_isApplicationBackgrounded &&
                _effectiveBackgroundPolicy == RuntimeBackgroundPolicy.MuteButCatchUp)
                ApplyBackgroundCharacterMute();

            if (_timelinePauseReasons.Count > 0)
                PauseCharacterAudioSources();
        }

        private void OnEnable()
        {
            // Dependencies can already be ready before the first Update. Subscribe immediately so
            // an acknowledgement delivered in this enable frame is not lost; Update keeps the
            // existing dependency-tolerant retry for later initialization.
            SubscribeConversationTargetingEvents();

            if (_hasStarted && !_isTearingDown)
                _ = SetSceneTransitionPauseAsync(false);
        }

        private void OnDisable()
        {
            ReleaseManagedPushToTalkIfNeeded();
            UnsubscribeConversationTargetingEvents();

            if (_hasStarted && !_isTearingDown)
                _ = SetSceneTransitionPauseAsync(true);
        }

        private void OnDestroy()
        {
            _isTearingDown = true;

            if (ActiveManager == this)
            {
                ActiveManager = null;
                RaiseActiveManagerChanged(null);
            }

            ConvaiSceneComponents.Detach(_sceneServices);
            _sceneServices = null;
            RestoreSessionLifecycleState();
            _host?.Dispose();
            _host = null;
        }

        private void OnApplicationQuit()
        {
            _isTearingDown = true;
            _host?.Dispose();
        }

        private void OnApplicationPause(bool pauseStatus) =>
            ReportApplicationLifecycleState(pauseStatus, RuntimePauseReason.ApplicationBackground);

        private void OnApplicationFocus(bool hasFocus)
        {
#if !UNITY_EDITOR
            ReportApplicationLifecycleState(!hasFocus, RuntimePauseReason.ApplicationFocusLost);
#endif
        }

        // Pause and focus loss are tracked separately; the app counts as backgrounded while either holds.
        private void ReportApplicationLifecycleState(bool isPaused, RuntimePauseReason reason)
        {
            if (_host == null)
                return;

            if (isPaused)
                _applicationPauseReasons.Add(reason);
            else
                _applicationPauseReasons.Remove(reason);

            bool isBackgrounded = _applicationPauseReasons.Count > 0;
            if (isBackgrounded == _hasReportedApplicationBackground)
                return;

            _hasReportedApplicationBackground = isBackgrounded;
            ApplyApplicationBackgroundStateAsync(isBackgrounded, reason, CancellationToken.None)
                .Forget("Applying the application background policy");
        }

        private async Task SetSceneTransitionPauseAsync(bool paused)
        {
            try
            {
                await SetTimelinePauseAsync(RuntimePauseReason.SceneTransition, paused, CancellationToken.None);
            }
            catch (Exception ex)
            {
                ConvaiLogger.Error($"Failed to apply the scene transition pause: {ex.Message}", LogCategory.SDK);
            }
        }

        private static void RaiseActiveManagerChanged(ConvaiManager manager) =>
            SafeEventInvoker.Invoke(
                ActiveManagerChanged,
                manager,
                null,
                "ConvaiManager.ActiveManagerChanged",
                LogCategory.SDK);

        /// <summary>
        ///     Creates the host, ensures room manager, and binds components.
        /// </summary>
        private void EnsureRequiredCoreComponents()
        {
            // Phase 1: Create the composition root host, which builds the module runtime
            if (_host == null)
            {
                _host = new ConvaiRuntimeHost(
                    _strictMode,
                    _registerDefaultNotificationService,
                    _endUserIdentityProvider,
                    _endUserMetadataProvider,
                    ResolvePlatformTransportProvider(),
                    manager: this);
                _backgroundPolicy = ConvaiSettings.Instance?.BackgroundPolicy ?? RuntimeBackgroundPolicy.PauseTimeline;
                _effectiveBackgroundPolicy = _backgroundPolicy;

                ConvaiLogger.Debug("ConvaiRuntimeHost created", LogCategory.Bootstrap);
            }

            // Phase 2: Ensure room manager
            _roomManager = gameObject.GetComponent<ConvaiRoomManager>()
                           ?? gameObject.AddComponent<ConvaiRoomManager>();
            EnsureConversationModeComponents();

            // Phase 3: Bind room manager to host and inject
            _host?.BindRoomManager(_roomManager);
            RefreshOwnedAgentState();

            if (_autoInject)
            {
                _host?.InjectRuntimeComponents();
            }

            // Phase 4: Inject scene components that enabled before this manager, and those that enable later.
            _sceneServices = _host.CreateSceneServices(this);
            ConvaiSceneComponents.Attach(_sceneServices);

            ConvaiLogger.Debug("Core components initialized", LogCategory.Bootstrap);
        }

        /// <summary>
        ///     Attempts to get the room manager reference.
        /// </summary>
        internal bool TryGetRoomManager(out ConvaiRoomManager roomManager)
        {
            if (_roomManager == null)
                _roomManager = gameObject.GetComponent<ConvaiRoomManager>();

            roomManager = _roomManager;
            if (roomManager != null) return true;

            InvokeError("ConvaiRoomManager is not available.");
            return false;
        }
    }
}
