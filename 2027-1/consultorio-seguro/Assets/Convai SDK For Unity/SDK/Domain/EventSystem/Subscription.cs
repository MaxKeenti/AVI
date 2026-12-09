using System;

namespace Convai.Domain.EventSystem
{
    /// <summary>
    ///     Internal data structure representing a single event subscription.
    ///     Used by EventHub to track subscribers and their delivery preferences.
    /// </summary>
    /// <remarks>
    ///     Tracks the subscriber, delivery policy and event type used by EventHub.
    /// </remarks>
    internal sealed class Subscription
    {
        /// <summary>
        ///     Creates a new subscription.
        /// </summary>
        /// <param name="token">Unique subscription token</param>
        /// <param name="subscriber">Subscriber object, held until unsubscribed</param>
        /// <param name="policy">Delivery policy</param>
        /// <param name="eventType">Type of event being subscribed to</param>
        /// <exception cref="ArgumentNullException">Thrown if subscriber or eventType is null</exception>
        public Subscription(
            SubscriptionToken token,
            object subscriber,
            EventDeliveryPolicy policy,
            Type eventType)
        {
            if (subscriber == null)
                throw new ArgumentNullException(nameof(subscriber));
            if (eventType == null)
                throw new ArgumentNullException(nameof(eventType));

            Token = token;
            Subscriber = subscriber;
            Policy = policy;
            EventType = eventType;
        }

        /// <summary>
        ///     Unique token identifying this subscription.
        /// </summary>
        public SubscriptionToken Token { get; }

        public object Subscriber { get; }

        /// <summary>
        ///     How events should be delivered to this subscriber.
        /// </summary>
        public EventDeliveryPolicy Policy { get; }

        /// <summary>
        ///     The type of event this subscription is for.
        /// </summary>
        /// <remarks>
        ///     Stored for diagnostics and metrics.
        ///     EventHub uses Dictionary&lt;Type, List&lt;Subscription&gt;&gt; for O(1) lookup.
        /// </remarks>
        public Type EventType { get; }

        /// <summary>
        ///     Returns a string representation for debugging.
        /// </summary>
        public override string ToString() =>
            $"Subscription[Token={Token}, EventType={EventType.Name}, Policy={Policy}]";

        /// <summary>
        ///     Checks equality based on token.
        /// </summary>
        public override bool Equals(object obj) => obj is Subscription other && Token.Equals(other.Token);

        /// <summary>
        ///     Gets hash code based on token.
        /// </summary>
        public override int GetHashCode() => Token.GetHashCode();
    }
}
