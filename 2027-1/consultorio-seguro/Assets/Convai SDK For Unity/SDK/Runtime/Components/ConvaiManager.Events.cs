/// <summary>
///     ConvaiManager partial: the manager's own subscriptions to the ConvaiEvents facade.
///     Events are managed by the ConvaiEvents facade (created by ConvaiRuntimeHost).
/// </summary>

using System;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Runtime.Conversation;
using Convai.Runtime.Facades;

namespace Convai.Runtime.Components
{
    public partial class ConvaiManager
    {
        private bool _facadeEventsSubscribed;
        private readonly IdleDeadlineTracker _idleDeadlineTracker = new();
        private SubscriptionToken _idleOutboundMessageToken;

        /// <summary>
        ///     Subscribes the manager's own handlers to the ConvaiEvents facade.
        /// </summary>
        internal void SubscribeToFacadeEvents()
        {
            if (_facadeEventsSubscribed) return;

            ConvaiEvents events = _host?.Events;
            if (events == null) return;

            events.OnConnected += HandleRoomConnected;
            events.OnSessionStateChanged += HandleIdleSessionStateChanged;
            events.OnUserIdleWarningReceived += HandleUserIdleWarningReceived;
            events.OnPlayerSpeakingStateChanged += HandleIdlePlayerSpeakingStateChanged;
            _idleOutboundMessageToken = events.Raw.Subscribe<OutboundRtviMessageSent>(HandleIdleOutboundMessageSent);

            _facadeEventsSubscribed = true;
        }

        internal void UnsubscribeFromFacadeEvents()
        {
            if (!_facadeEventsSubscribed) return;

            ConvaiEvents events = _host?.Events;
            if (events == null) return;

            events.OnConnected -= HandleRoomConnected;
            events.OnSessionStateChanged -= HandleIdleSessionStateChanged;
            events.OnUserIdleWarningReceived -= HandleUserIdleWarningReceived;
            events.OnPlayerSpeakingStateChanged -= HandleIdlePlayerSpeakingStateChanged;
            if (_idleOutboundMessageToken != default)
                events.Raw.Unsubscribe(_idleOutboundMessageToken);
            _idleOutboundMessageToken = default;
            _idleDeadlineTracker.Clear();

            _facadeEventsSubscribed = false;
        }

        private void HandleRoomConnected()
        {
            RefreshOwnedAgentState();

            // Characters that appeared or disappeared while the connection was in flight were
            // declined as a transition-state change; reconcile the roster once the session is ready.
            _roomManager?.ScheduleLiveRosterReconcile();
        }

        private void HandleUserIdleWarningReceived(UserIdleWarningReceived warning) =>
            _idleDeadlineTracker.Arm(warning);

        private void HandleIdlePlayerSpeakingStateChanged(PlayerSpeakingStateChanged stateChanged)
        {
            if (stateChanged.IsSpeaking)
                ClearIdleDeadline();
        }

        private void HandleIdleSessionStateChanged(SessionStateChanged stateChanged)
        {
            if (stateChanged.NewState != SessionState.Connected)
                ClearIdleDeadline();
        }

        private void HandleIdleOutboundMessageSent(OutboundRtviMessageSent message)
        {
            if (message.MessageType == "reset-idle-timer" ||
                IdleResetPolicy.IsServerVisibleActivity(message.MessageType))
                ClearIdleDeadline();
        }

        private void TickIdleDeadline()
        {
            if (!_idleDeadlineTracker.TryConsume(DateTime.UtcNow, out UserIdleTimeoutElapsed elapsed))
                return;

            _host?.Events?.Hub.Publish(elapsed);
        }

        private void ClearIdleDeadline() => _idleDeadlineTracker.Clear();
    }
}
