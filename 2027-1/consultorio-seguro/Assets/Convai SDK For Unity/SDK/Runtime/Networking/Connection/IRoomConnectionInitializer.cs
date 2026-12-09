using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;

namespace Convai.Runtime.Networking.Connection
{
    /// <summary>
    ///     Focused interface for room connection lifecycle (connect/disconnect).
    ///     Extracted from <see cref="IConvaiRoomController" /> so orchestration code can
    ///     depend only on connection logic.
    /// </summary>
    public interface IRoomConnectionInitializer
    {
        /// <summary>
        ///     Initializes the room connection process with one resolved request.
        /// </summary>
        /// <param name="request">The immutable resolved connect request.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The structured result of the initialization attempt.</returns>
        public Task<RoomConnectionAttemptResult> InitializeAsync(
            RoomConnectRequest request,
            CancellationToken cancellationToken = default);

        /// <summary>
        ///     Disconnects from the current room asynchronously.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token.</param>
        public Task DisconnectFromRoomAsync(CancellationToken cancellationToken = default);
    }
}
