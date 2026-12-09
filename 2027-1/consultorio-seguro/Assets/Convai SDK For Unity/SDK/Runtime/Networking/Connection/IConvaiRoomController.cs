using System;
using Convai.Runtime.Networking.Audio;
using Convai.Runtime.Networking.Transport;

namespace Convai.Runtime.Networking.Connection
{
    /// <summary>
    ///     Platform-agnostic interface for room connection and management.
    /// </summary>
    public interface IConvaiRoomController
        : IRoomConnectionState,
            IRoomConnectionInitializer,
            IRoomAudioControl,
            IRoomControllerEvents,
            IDisposable
    {
        /// <summary>The realtime transport this controller drives.</summary>
        public IRealtimeTransport Transport { get; }
    }
}
