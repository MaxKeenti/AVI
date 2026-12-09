using Convai.Domain.Abstractions;
using Convai.Domain.Logging;

namespace Convai.Runtime.Core.DependencyInjection
{
    /// <summary>Hands the player's typed text to the room, or says why it cannot.</summary>
    internal delegate bool PlayerTextSender(string text, out string refusal);

    /// <summary>
    ///     Concrete implementation of <see cref="IConvaiPlayerDependencies" />.
    ///     Created from the manager-owned service graph during runtime binding.
    /// </summary>
    internal sealed class ConvaiPlayerDependencies : IConvaiPlayerDependencies
    {
        /// <summary>
        ///     Creates a new dependency bundle with all optional dependencies.
        /// </summary>
        /// <param name="runtimeSettingsService">Optional: Runtime settings service.</param>
        /// <param name="logger">Optional: Logger for diagnostics.</param>
        /// <param name="sendText">Optional: the room's typed-text send; without it the player cannot send text.</param>
        public ConvaiPlayerDependencies(
            IConvaiRuntimeSettingsService runtimeSettingsService = null,
            ILogger logger = null,
            PlayerTextSender sendText = null)
        {
            RuntimeSettingsService = runtimeSettingsService;
            Logger = logger.WithSource("ConvaiPlayer", LogCategory.Player);
            SendText = sendText;
        }

        /// <inheritdoc />
        public IConvaiRuntimeSettingsService RuntimeSettingsService { get; }

        /// <inheritdoc />
        public ILogger Logger { get; }

        internal PlayerTextSender SendText { get; }
    }
}
