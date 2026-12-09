using System;

namespace Convai.Domain.EventSystem
{
    /// <summary>
    ///     Central event bus for decoupled communication between services and components.
    /// </summary>
    /// <remarks>
    ///     The event hub provides a publish-subscribe mechanism for loosely-coupled communication.
    ///     Services and components can publish events without knowing who will receive them,
    ///     and subscribers can listen for events without knowing who published them.
    ///     Thread Safety:
    ///     - All methods are thread-safe and can be called from any thread
    ///     - EventDeliveryPolicy controls which thread the subscriber receives events on
    ///     Lifecycle:
    ///     - Subscribe returns a SubscriptionToken that must be kept to unsubscribe
    ///     - Always unsubscribe when done; the hub holds each handler until then
    ///     Example Usage:
    ///     <code>
    ///
    /// SubscriptionToken token = eventHub.Subscribe&lt;SessionStateChanged&gt;(e => Debug.Log(e.NewState));
    ///
    ///
    /// eventHub.Publish(SessionStateChanged.Create(SessionState.Disconnected, SessionState.Connected, sessionId: null));
    /// 
    /// 
    /// eventHub.Unsubscribe(token);
    /// </code>
    /// </remarks>
    public interface IEventHub : IEventSubscriberHub
    {
        /// <summary>
        ///     Publish an event to all subscribers.
        /// </summary>
        /// <typeparam name="TEvent">Type of event to publish (must be non-null)</typeparam>
        /// <param name="event">Event instance to publish</param>
        /// <exception cref="ArgumentNullException">Thrown if event is null</exception>
        /// <remarks>
        ///     All subscribers of TEvent will receive this event according to their delivery policy.
        ///     This method returns immediately; event delivery happens asynchronously based on policy.
        ///     Delivery guarantees:
        ///     - MainThread: Delivered on next Unity Update (or immediately if already on main thread)
        ///     - Immediate: Delivered synchronously on calling thread
        /// </remarks>
        public void Publish<TEvent>(TEvent @event) where TEvent : notnull;
    }
}
