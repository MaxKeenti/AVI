using System;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Logging;
using Convai.Runtime.Room;
using UnityEngine;

namespace Convai.Runtime.Conversation
{
    /// <summary>
    ///     Optional component that sends reset-idle-timer only after an idle warning and only on UI-only activity.
    /// </summary>
    [AddComponentMenu("Convai/Convai Idle Reset Driver")]
    public sealed class ConvaiIdleResetDriver : MonoBehaviour, IInjectable<IConvaiSceneServices>
    {
        [SerializeField]
        [Min(0f)]
        [Tooltip("Minimum seconds between reset-idle-timer retries when the send path is unavailable.")]
        private float _retryCooldownSeconds = 3f;

        [SerializeField] [Tooltip("Whether keyboard input should count as UI-only activity.")]
        private bool _monitorKeyboardInput = true;

        [SerializeField] [Tooltip("Whether mouse clicks should count as UI-only activity.")]
        private bool _monitorMouseInput = true;

        [SerializeField] [Tooltip("Whether touch taps should count as UI-only activity.")]
        private bool _monitorTouchInput = true;

        private IEventHub _eventHub;
        private bool _isSubscribed;
        private ConvaiManager _manager;
        private SubscriptionToken _playerSpeakingToken;
        private IdleResetPolicy _policy;
        private SubscriptionToken _rtviOutboundToken;
        private SubscriptionToken _sessionStateToken;
        private SubscriptionToken _userIdleWarningToken;

        private void Awake() => RebuildPolicy();

        private void Update()
        {
            if (!_isSubscribed || _policy == null || !_policy.ShouldMonitorUi)
                return;

            if (WasUiActivityDetected())
                TryHandleUiActivity("unity-input");
        }

        private void OnEnable() => ConvaiSceneComponents.Register(this);

        private void OnDisable()
        {
            ConvaiSceneComponents.Unregister(this);
            UnsubscribeFromEvents();
        }

        private void OnDestroy() => UnsubscribeFromEvents();

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (!UnityEngine.Application.isPlaying)
                return;

            RebuildPolicy();
        }
#endif

        /// <summary>
        ///     Manually reports UI activity, useful for wiring explicit UI callbacks.
        /// </summary>
        public void ReportUiActivity() => TryHandleUiActivity("manual");

        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services)
        {
            if (!ReferenceEquals(_eventHub, services.EventHub) ||
                !ReferenceEquals(_manager, services.Manager))
            {
                UnsubscribeFromEvents();
                _eventHub = services.EventHub;
                _manager = services.Manager;
                RebuildPolicy();
            }

            SubscribeToEvents();
        }

        private void RebuildPolicy()
        {
            _policy = new IdleResetPolicy(TimeSpan.FromSeconds(Mathf.Max(0f, _retryCooldownSeconds)));
            if (_manager != null)
                _policy.HandleSessionStateChanged(CurrentSessionState());
        }

        private SessionState CurrentSessionState()
        {
            ConvaiRoomManager room = _manager.RoomManager;
            return room != null ? room.CurrentState : SessionState.Disconnected;
        }

        private void SubscribeToEvents()
        {
            if (_isSubscribed || _eventHub == null || _manager == null)
                return;

            _userIdleWarningToken = _eventHub.Subscribe<UserIdleWarningReceived>(HandleUserIdleWarningReceived);
            _playerSpeakingToken = _eventHub.Subscribe<PlayerSpeakingStateChanged>(HandlePlayerSpeakingStateChanged);
            _rtviOutboundToken = _eventHub.Subscribe<OutboundRtviMessageSent>(HandleOutboundRtviMessageSent);
            _sessionStateToken = _eventHub.Subscribe<SessionStateChanged>(HandleSessionStateChanged);
            _policy.HandleSessionStateChanged(CurrentSessionState());
            _isSubscribed = true;
        }

        private void UnsubscribeFromEvents()
        {
            if (!_isSubscribed || _eventHub == null)
                return;

            _eventHub.Unsubscribe(_userIdleWarningToken);
            _eventHub.Unsubscribe(_playerSpeakingToken);
            _eventHub.Unsubscribe(_rtviOutboundToken);
            _eventHub.Unsubscribe(_sessionStateToken);
            _userIdleWarningToken = default;
            _playerSpeakingToken = default;
            _rtviOutboundToken = default;
            _sessionStateToken = default;
            _isSubscribed = false;
        }

        private void HandleUserIdleWarningReceived(UserIdleWarningReceived e)
        {
            _policy?.HandleIdleWarning();

            ConvaiLogger.Debug(
                $"Armed after user-idle-warning. remainingSeconds={e.RemainingSeconds}",
                LogCategory.SDK);
        }

        private void HandlePlayerSpeakingStateChanged(PlayerSpeakingStateChanged e)
        {
            _policy?.HandlePlayerSpeakingStateChanged(e.IsSpeaking);

            ConvaiLogger.Debug(
                $"Player speaking state changed. isSpeaking={e.IsSpeaking}, warningActive={_policy?.IsWarningActive}",
                LogCategory.SDK);
        }

        private void HandleOutboundRtviMessageSent(OutboundRtviMessageSent e)
        {
            _policy?.HandleOutboundRtviMessage(e.MessageType);

            if (IdleResetPolicy.IsServerVisibleActivity(e.MessageType))
            {
                ConvaiLogger.Debug(
                    $"Cleared armed warning because outbound RTVI activity was observed. type={e.MessageType}",
                    LogCategory.SDK);
            }
        }

        private void HandleSessionStateChanged(SessionStateChanged e)
        {
            _policy?.HandleSessionStateChanged(e.NewState);

            ConvaiLogger.Debug(
                $"Session state changed. newState={e.NewState}, warningActive={_policy?.IsWarningActive}",
                LogCategory.SDK);
        }

        private void TryHandleUiActivity(string source)
        {
            if (_policy == null || _manager == null)
                return;

            if (!_policy.TryBeginResetAttempt(DateTime.UtcNow))
                return;

            bool sent = ServerCommandResult.UnsentStatus(_manager.ResetIdleTimer()) == null;
            _policy.HandleResetResult(sent);

            ConvaiLogger.Debug(
                $"UI activity handled. source={source}, sentReset={sent}, warningActive={_policy.IsWarningActive}",
                LogCategory.SDK);
        }

        /// <summary>
        ///     Only the activity kinds this driver was told to watch count. The shared input helper
        ///     caches its Input System lookups, so this frame poll allocates nothing.
        /// </summary>
        private bool WasUiActivityDetected()
        {
            if (_monitorMouseInput &&
                (ConvaiInputSystem.WasMouseButtonPressedThisFrame(0) ||
                 ConvaiInputSystem.WasMouseButtonPressedThisFrame(1) ||
                 ConvaiInputSystem.WasMouseButtonPressedThisFrame(2)))
                return true;

            if (_monitorTouchInput && ConvaiInputSystem.WasTouchStartedThisFrame())
                return true;

            return _monitorKeyboardInput && ConvaiInputSystem.WasAnyKeyPressedThisFrame();
        }

    }
}
