namespace Convai.Domain.EventSystem
{
    /// <summary>
    ///     Receives events from the event hub. EventHub wraps each subscribed delegate in one.
    /// </summary>
    /// <typeparam name="TEvent">Type of event to receive</typeparam>
    internal interface IEventSubscriber<in TEvent>
    {
        /// <summary>
        ///     Called when an event of type TEvent is published.
        /// </summary>
        /// <param name="event">The event instance that was published</param>
        public void OnEvent(TEvent @event);
    }
}
