using Convai.Domain.Abstractions;
using Convai.Domain.Logging;

namespace Convai.Runtime.Core.DependencyInjection
{
    /// <summary>
    ///     Typed dependency bundle for <see cref="Convai.Runtime.Components.ConvaiPlayer" /> components.
    ///     Provides compile-time safety for dependency injection.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Components implement <c>IInjectable&lt;IConvaiPlayerDependencies&gt;</c>
    ///         for typed dependency injection.
    ///     </para>
    ///     <para>
    ///         All dependencies in this bundle are optional (may be null).
    ///         The player component can function with minimal configuration.
    ///     </para>
    /// </remarks>
    public interface IConvaiPlayerDependencies
    {
        /// <summary>
        ///     Runtime settings service for player display name and preferences.
        /// </summary>
        /// <remarks>
        ///     Optional dependency. May be null if runtime settings are not available.
        ///     When present, player display name is updated from settings.
        /// </remarks>
        public IConvaiRuntimeSettingsService RuntimeSettingsService { get; }

        /// <summary>
        ///     Logger for diagnostic output.
        /// </summary>
        /// <remarks>Optional dependency. May be null.</remarks>
        public ILogger Logger { get; }
    }
}
