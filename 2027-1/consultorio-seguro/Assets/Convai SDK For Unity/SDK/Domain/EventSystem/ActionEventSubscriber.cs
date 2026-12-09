using System;

namespace Convai.Domain.EventSystem
{
    /// <summary>
    ///     Adapter that wraps an Action delegate as an IEventSubscriber.
    ///     EventHub stores every subscription as one of these.
    /// </summary>
    /// <typeparam name="TEvent">Type of event this subscriber handles</typeparam>
    internal sealed class ActionEventSubscriber<TEvent> : IEventSubscriber<TEvent>
    {
        /// <param name="handler">Action to invoke when event is received</param>
        /// <exception cref="ArgumentNullException">Thrown if handler is null</exception>
        public ActionEventSubscriber(Action<TEvent> handler)
        {
            Handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        public Action<TEvent> Handler { get; }

        /// <summary>
        ///     Called when an event is published. Invokes the wrapped action.
        /// </summary>
        /// <param name="event">Event instance to pass to the action</param>
        public void OnEvent(TEvent @event) => Handler(@event);
    }
}
