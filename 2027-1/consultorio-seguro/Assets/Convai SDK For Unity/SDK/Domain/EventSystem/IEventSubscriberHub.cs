using System;

namespace Convai.Domain.EventSystem
{
    /// <summary>
    ///     Subscribe-only view of the event hub, exposed to games as <c>ConvaiManager.Events.Raw</c>.
    /// </summary>
    /// <remarks>
    ///     Only the SDK publishes events. Use this view for typed events that <c>ConvaiManager.Events</c> does not
    ///     mirror. Keep each <see cref="SubscriptionToken" /> and pass it to <see cref="Unsubscribe" /> when done.
    /// </remarks>
    public interface IEventSubscriberHub
    {
        /// <summary>
        ///     Subscribe to events of type TEvent with an action callback.
        /// </summary>
        /// <typeparam name="TEvent">Type of event to subscribe to (must be non-null)</typeparam>
        /// <param name="handler">Action to invoke when event is published</param>
        /// <param name="deliveryPolicy">How events should be delivered (main thread or immediate)</param>
        /// <returns>Subscription token for unsubscribing later</returns>
        /// <exception cref="ArgumentNullException">Thrown if handler is null</exception>
        /// <remarks>
        ///     <para>
        ///         <b>CRITICAL:</b> You must keep the returned <see cref="SubscriptionToken" /> and call
        ///         <see cref="Unsubscribe" /> when done.
        ///         Losing the token prevents cleanup and will lead to memory leaks, as the EventHub holds the handler.
        ///     </para>
        /// </remarks>
        public SubscriptionToken Subscribe<TEvent>(
            Action<TEvent> handler,
            EventDeliveryPolicy deliveryPolicy = EventDeliveryPolicy.MainThread)
            where TEvent : notnull;

        /// <summary>
        ///     Unsubscribe from events using the subscription token.
        /// </summary>
        /// <param name="token">Token returned from Subscribe</param>
        /// <remarks>
        ///     After unsubscribing, the subscriber will no longer receive events.
        ///     It is safe to call this multiple times with the same token.
        ///     It is safe to call this with an invalid or already-unsubscribed token (no-op).
        /// </remarks>
        public void Unsubscribe(SubscriptionToken token);
    }
}
