using System;
using System.Collections.Generic;
using Convai.Domain.Logging;

namespace Convai.Domain.EventSystem
{
    /// <summary>
    ///     Low-allocation implementation of IEventHub for event-driven communication.
    ///     Uses copy-on-write pattern to keep Publish() allocation-light and dictionary for O(1) event type lookup.
    /// </summary>
    /// <remarks>
    ///     Provides publish-subscribe event delivery with thread-safe subscription management
    ///     and main-thread or immediate delivery.
    ///     Usage:
    ///     <code>
    /// IUnityScheduler scheduler = UnityScheduler.Instance;
    /// ConvaiLogger logger = ConvaiLogger.Instance;
    /// EventHub eventHub = new EventHub(scheduler, logger);
    /// 
    /// 
    /// SubscriptionToken token = eventHub.Subscribe&lt;MyEvent&gt;(OnMyEvent, EventDeliveryPolicy.MainThread);
    /// 
    /// 
    /// eventHub.Publish(new MyEvent());
    /// 
    /// 
    /// eventHub.Unsubscribe(token);
    /// </code>
    /// </remarks>
    public class EventHub : IEventHub
    {
        private readonly ILogger _logger;
        private readonly IUnityScheduler _scheduler;

        /// <summary>
        ///     Maps subscription tokens to their event types for O(1) unsubscribe lookup.
        ///     Modified only under _writeLock.
        /// </summary>
        private readonly Dictionary<SubscriptionToken, Type> _tokenToType = new();

        /// <summary>
        ///     Lock for write operations (Subscribe, Unsubscribe).
        ///     Not used during Publish() for allocation-free reads.
        /// </summary>
        private readonly object _writeLock = new();

        /// <summary>
        ///     Copy-on-write subscription dictionary. Volatile ensures visibility across threads.
        ///     Key = event type, Value = array of subscriptions for that type.
        ///     Only modified under _writeLock, but read without locking in Publish().
        /// </summary>
        private volatile Dictionary<Type, Subscription[]> _subscriptionsByType = new();

        /// <summary>
        ///     Creates a new EventHub instance.
        /// </summary>
        /// <param name="scheduler">Scheduler for thread marshaling</param>
        /// <param name="logger">Logger for diagnostics (optional)</param>
        /// <exception cref="ArgumentNullException">Thrown if scheduler is null</exception>
        public EventHub(
            IUnityScheduler scheduler,
            ILogger logger = null)
        {
            _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
            _logger = logger.WithSource(nameof(EventHub), LogCategory.Events);

            _logger?.Debug("Initialized (low-allocation mode)", LogCategory.Events);
        }

        /// <summary>
        ///     Subscribes to events of type TEvent with an action callback.
        ///     Uses copy-on-write: creates a new dictionary with updated type-specific array.
        /// </summary>
        /// <typeparam name="TEvent">Type of event to subscribe to</typeparam>
        /// <param name="handler">Action that will receive events</param>
        /// <param name="deliveryPolicy">How events should be delivered</param>
        /// <returns>Subscription token for unsubscribing later</returns>
        /// <exception cref="ArgumentNullException">Thrown if handler is null</exception>
        public SubscriptionToken Subscribe<TEvent>(
            Action<TEvent> handler,
            EventDeliveryPolicy deliveryPolicy = EventDeliveryPolicy.MainThread) where TEvent : notnull
        {
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));

            return Subscribe(new ActionEventSubscriber<TEvent>(handler), deliveryPolicy);
        }

        private SubscriptionToken Subscribe<TEvent>(
            ActionEventSubscriber<TEvent> subscriber,
            EventDeliveryPolicy deliveryPolicy) where TEvent : notnull
        {
            Type eventType = typeof(TEvent);
            var token = SubscriptionToken.Create();
            var subscription = new Subscription(token, subscriber, deliveryPolicy, eventType);

            lock (_writeLock)
            {
                Dictionary<Type, Subscription[]> oldDict = _subscriptionsByType;
                var newDict = new Dictionary<Type, Subscription[]>(oldDict);

                if (newDict.TryGetValue(eventType, out Subscription[] existing))
                {
                    var newArray = new Subscription[existing.Length + 1];
                    Array.Copy(existing, newArray, existing.Length);
                    newArray[existing.Length] = subscription;
                    newDict[eventType] = newArray;
                }
                else
                    newDict[eventType] = new[] { subscription };

                _tokenToType[token] = eventType;

                _subscriptionsByType = newDict;
            }

            return token;
        }

        /// <summary>
        ///     Unsubscribes using a subscription token.
        ///     Uses O(1) token lookup and copy-on-write for type-specific array.
        /// </summary>
        /// <param name="token">Token returned from Subscribe</param>
        public void Unsubscribe(SubscriptionToken token)
        {
            lock (_writeLock)
            {
                if (!_tokenToType.TryGetValue(token, out Type eventType))
                {
                    if (_logger?.IsEnabled(LogLevel.Warning, LogCategory.Events) == true)
                        _logger?.Warning($"Unsubscribe called with unknown token: {token}", LogCategory.Events);
                    return;
                }

                Dictionary<Type, Subscription[]> oldDict = _subscriptionsByType;

                if (!oldDict.TryGetValue(eventType, out Subscription[] oldArray))
                {
                    if (_logger?.IsEnabled(LogLevel.Warning, LogCategory.Events) == true)
                        _logger?.Warning($"No subscriptions found for type {eventType.Name}",
                        LogCategory.Events);
                    _tokenToType.Remove(token);
                    return;
                }

                int indexToRemove = -1;
                for (int i = 0; i < oldArray.Length; i++)
                {
                    if (oldArray[i].Token.Equals(token))
                    {
                        indexToRemove = i;
                        break;
                    }
                }

                if (indexToRemove < 0)
                {
                    if (_logger?.IsEnabled(LogLevel.Warning, LogCategory.Events) == true)
                        _logger?.Warning($"Token not found in {eventType.Name} subscriptions",
                        LogCategory.Events);
                    _tokenToType.Remove(token);
                    return;
                }

                var newDict = new Dictionary<Type, Subscription[]>(oldDict);

                if (oldArray.Length == 1)
                    newDict.Remove(eventType);
                else
                {
                    var newArray = new Subscription[oldArray.Length - 1];
                    if (indexToRemove > 0) Array.Copy(oldArray, 0, newArray, 0, indexToRemove);
                    if (indexToRemove < oldArray.Length - 1)
                    {
                        Array.Copy(oldArray, indexToRemove + 1, newArray, indexToRemove,
                            oldArray.Length - indexToRemove - 1);
                    }

                    newDict[eventType] = newArray;
                }

                _tokenToType.Remove(token);
                _subscriptionsByType = newDict;

                if (_logger?.IsEnabled(LogLevel.Debug, LogCategory.Events) == true)
                    _logger?.Debug(
                    $"Unsubscribed from {eventType.Name} (Remaining for type: {(newDict.TryGetValue(eventType, out Subscription[] remaining) ? remaining.Length : 0)})",
                    LogCategory.Events);
            }
        }

        /// <summary>
        ///     Publishes an event to all subscribers.
        ///     Allocation-free type lookup: uses volatile dictionary read with O(1) type lookup.
        /// </summary>
        /// <typeparam name="TEvent">Type of event to publish</typeparam>
        /// <param name="event">Event instance to publish</param>
        /// <remarks>
        ///     Thread-safe: Can be called from any thread.
        ///     Allocation-free lookup/iteration: no heap allocations during publish unless
        ///     delivery is scheduled.
        ///     O(1) type lookup: Dictionary provides constant-time event type resolution.
        ///     Delivery:
        ///     - MainThread: Queued to Unity main thread via scheduler
        ///     - Immediate: Executed synchronously on calling thread
        ///     Exception Handling:
        ///     - Exceptions in subscribers are caught and logged
        ///     - One subscriber's exception doesn't affect others
        ///     - Publishing continues even if a subscriber throws
        /// </remarks>
        public void Publish<TEvent>(TEvent @event) where TEvent : notnull
        {
            if (@event == null)
                throw new ArgumentNullException(nameof(@event));

            Dictionary<Type, Subscription[]> subscriptionsByType = _subscriptionsByType;
            Type eventType = typeof(TEvent);

            if (!subscriptionsByType.TryGetValue(eventType, out Subscription[] subscriptions)) return;

            for (int i = 0; i < subscriptions.Length; i++)
            {
                Subscription subscription = subscriptions[i];
                if (subscription.Subscriber is ActionEventSubscriber<TEvent> subscriber)
                    DeliverEvent(subscriber, @event, subscription.Policy);
            }
        }

        /// <summary>
        ///     Delivers an event to a subscriber based on delivery policy.
        /// </summary>
        private void DeliverEvent<TEvent>(ActionEventSubscriber<TEvent> subscriber, TEvent @event,
            EventDeliveryPolicy policy) where TEvent : notnull
        {
            switch (policy)
            {
                case EventDeliveryPolicy.MainThread:
                    _scheduler.ScheduleOnMainThread(() => InvokeSubscriber(subscriber, @event));
                    break;

                case EventDeliveryPolicy.Immediate:
                    InvokeSubscriber(subscriber, @event);
                    break;

                default:
                    if (_logger?.IsEnabled(LogLevel.Warning, LogCategory.Events) == true)
                        _logger?.Warning($"Unknown delivery policy: {policy}", LogCategory.Events);
                    break;
            }
        }

        /// <summary>
        ///     Invokes a subscriber with exception handling.
        /// </summary>
        private void InvokeSubscriber<TEvent>(ActionEventSubscriber<TEvent> subscriber, TEvent @event) where TEvent : notnull
        {
            try
            {
                subscriber.OnEvent(@event);
            }
            catch (Exception ex)
            {
                string subscriberDescription = DescribeHandler(subscriber.Handler);
                if (_logger?.IsEnabled(LogLevel.Error, LogCategory.Events) == true)
                    _logger?.Error(
                    $"Exception in subscriber '{subscriberDescription}' for {typeof(TEvent).Name}: {ex.Message}",
                    LogCategory.Events);

                if (!_scheduler.IsMainThread())
                {
                    _scheduler.ScheduleOnMainThread(() =>
                    {
                        if (_logger?.IsEnabled(LogLevel.Error, LogCategory.Events) == true)
                            _logger?.Error(
                            $"Background thread exception details for subscriber '{subscriberDescription}': {ex}",
                            LogCategory.Events);
                    });
                }
            }
        }

        #region Helper Methods

        private static string DescribeHandler(Delegate handler)
        {
            string declaringType = handler.Target?.GetType().FullName ??
                                   handler.Method.DeclaringType?.FullName ??
                                   "<static>";
            return $"{declaringType}.{handler.Method.Name}";
        }

        /// <summary>
        ///     Gets the total number of subscriptions.
        ///     Note: O(m) where m = number of event types.
        /// </summary>
        public int GetTotalSubscriptionCount()
        {
            Dictionary<Type, Subscription[]> subscriptionsByType = _subscriptionsByType;
            int total = 0;
            foreach (KeyValuePair<Type, Subscription[]> kvp in subscriptionsByType) total += kvp.Value.Length;
            return total;
        }

        /// <summary>
        ///     Gets the number of subscriptions for a specific event type.
        ///     O(1) lookup via dictionary.
        /// </summary>
        public int GetSubscriptionCount<TEvent>() where TEvent : notnull
        {
            Dictionary<Type, Subscription[]> subscriptionsByType = _subscriptionsByType;
            Type eventType = typeof(TEvent);

            if (subscriptionsByType.TryGetValue(eventType, out Subscription[] subscriptions))
                return subscriptions.Length;

            return 0;
        }

        /// <summary>
        ///     Gets all event types that have active subscriptions.
        ///     O(1) via dictionary keys (returns new list for safety).
        /// </summary>
        public IReadOnlyList<Type> GetSubscribedEventTypes()
        {
            Dictionary<Type, Subscription[]> subscriptionsByType = _subscriptionsByType;
            return new List<Type>(subscriptionsByType.Keys);
        }

        #endregion
    }
}
