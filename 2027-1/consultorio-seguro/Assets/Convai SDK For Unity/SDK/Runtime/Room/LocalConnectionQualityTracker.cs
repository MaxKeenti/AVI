using System;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Participants;

namespace Convai.Runtime.Room
{
    /// <summary>
    ///     Follows the local participant's connection quality on whichever room is current, and
    ///     reports a change only when the answer the room manager gives actually changes.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Bound to one room at a time. Rebinding unsubscribes from the previous room first, so a
    ///         report still queued for a room that has been replaced lands on nothing rather than
    ///         overwriting the current room's answer.
    ///     </para>
    ///     <para>
    ///         Binding takes the new room's last report, so a judgement that reached the room while the
    ///         session was still connecting is not lost. One the server sent before the room object
    ///         existed is not seen; the next change reports it. Unbinding reads <see cref="ConnectionQuality.Unknown" />:
    ///         a room that has closed has no quality, and its last one must not outlive it. Main thread only.
    ///     </para>
    /// </remarks>
    internal sealed class LocalConnectionQualityTracker
    {
        private readonly Action<ConnectionQuality> _changed;
        private ILocalConnectionQualitySource _source;

        /// <param name="changed">Called with the new quality each time <see cref="Quality" /> changes.</param>
        internal LocalConnectionQualityTracker(Action<ConnectionQuality> changed)
        {
            _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        }

        internal ConnectionQuality Quality { get; private set; }

        /// <summary>
        ///     Follows <paramref name="room" />, or nothing when it is null or its transport reports no
        ///     quality.
        /// </summary>
        internal void Bind(IRoomFacade room)
        {
            var source = room as ILocalConnectionQualitySource;
            if (ReferenceEquals(source, _source)) return;

            if (_source != null) _source.LocalConnectionQualityChanged -= Set;
            _source = source;
            if (_source != null) _source.LocalConnectionQualityChanged += Set;

            Set(_source?.LocalConnectionQuality ?? ConnectionQuality.Unknown);
        }

        private void Set(ConnectionQuality quality)
        {
            if (quality == Quality) return;

            Quality = quality;
            _changed(quality);
        }
    }
}
