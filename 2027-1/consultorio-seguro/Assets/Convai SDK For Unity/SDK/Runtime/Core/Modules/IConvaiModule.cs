using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Room;

namespace Convai.Runtime.Core.Modules
{
    /// <summary>
    ///     Extension point for Convai SDK modules.
    ///     Modules provide optional functionality (vision, lip-sync, narrative) with explicit lifecycle.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Modules are registered with <c>ConvaiManager.RegisterModule</c> and participate
    ///         in the runtime lifecycle.
    ///     </para>
    ///     <para>
    ///         <b>Lifecycle</b>: Modules are started in registration order and stopped in reverse order.
    ///         Each lifecycle method receives an <see cref="IModuleContext" /> with typed dependencies.
    ///     </para>
    /// </remarks>
    public interface IConvaiModule
    {
        /// <summary>
        ///     Unique identifier for this module.
        /// </summary>
        public string ModuleId { get; }

        /// <summary>
        ///     Human-readable name for display purposes.
        /// </summary>
        public string DisplayName { get; }

        /// <summary>
        ///     Module IDs that this module depends on (must be started first).
        /// </summary>
        public IReadOnlyList<string> RequiredModules { get; }

        /// <summary>
        ///     Whether this module is currently active.
        /// </summary>
        public bool IsActive { get; }

        /// <summary>
        ///     Called during runtime build to register module services.
        /// </summary>
        public ValueTask RegisterAsync(IModuleContext context, CancellationToken ct = default);

        /// <summary>
        ///     Called when the runtime starts to activate the module.
        /// </summary>
        public ValueTask StartAsync(IModuleContext context, CancellationToken ct = default);

        /// <summary>
        ///     Called when the runtime pauses.
        /// </summary>
        public ValueTask PauseAsync(RuntimePauseReason reason, CancellationToken ct = default);

        /// <summary>
        ///     Called when the runtime resumes from pause.
        /// </summary>
        public ValueTask ResumeAsync(CancellationToken ct = default);

        /// <summary>
        ///     Called when the runtime stops to deactivate the module.
        /// </summary>
        public ValueTask StopAsync(CancellationToken ct = default);
    }

    /// <summary>
    ///     Context provided to modules during lifecycle operations.
    /// </summary>
    public interface IModuleContext
    {
        #region Typed Properties

        /// <summary>
        ///     Event hub for module and runtime event flow.
        /// </summary>
        /// <remarks>
        ///     Always available. Use for publishing and subscribing to domain events.
        /// </remarks>
        public IEventHub Events { get; }

        /// <summary>
        ///     Agent registry for character and player management.
        /// </summary>
        /// <remarks>
        ///     Always available. Use for querying registered characters and players.
        /// </remarks>
        public IAgentRegistry Agents { get; }

        /// <summary>
        ///     Transport provider for platform-specific communication.
        /// </summary>
        /// <remarks>
        ///     May be null if no transport is configured. Check before use.
        /// </remarks>
        public ITransportProvider Transport { get; }

        /// <summary>
        ///     Logger for module diagnostics.
        /// </summary>
        /// <remarks>
        ///     May be null if no logger is configured. Always null-check before use.
        /// </remarks>
        public ILogger Logger { get; }

        /// <summary>
        ///     Room connection service for connection state and the current room.
        /// </summary>
        /// <remarks>
        ///     May be null if no room manager is configured. Check before use.
        ///     Set by the composition root from the active room manager.
        /// </remarks>
        internal IConvaiRoomConnectionService RoomConnection { get; }

        /// <summary>
        ///     Room audio service for microphone and playback management.
        /// </summary>
        /// <remarks>
        ///     May be null if no room manager is configured. Check before use.
        ///     Set by the composition root from the active room manager.
        /// </remarks>
        internal IConvaiRoomAudioService RoomAudio { get; }

        /// <summary>Runtime credential provider. Null when the runtime host has not composed one.</summary>
        internal ICredentialProvider Credentials { get; }

        #endregion
    }
}
