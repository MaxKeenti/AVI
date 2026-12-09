using System;

namespace Convai.Runtime.Networking.Connection
{
    /// <summary>
    ///     Optional capability of an <see cref="IRoomFacade" /> whose transport reports the local
    ///     participant's connection quality.
    /// </summary>
    /// <remarks>
    ///     Internal and separate from <see cref="IRoomFacade" />, which is public: adding a member there
    ///     would break every implementation outside the SDK.
    /// </remarks>
    internal interface ILocalConnectionQualitySource
    {
        /// <summary>
        ///     The last quality reported for the local participant, or <see cref="ConnectionQuality.Unknown" />
        ///     until the first report.
        /// </summary>
        ConnectionQuality LocalConnectionQuality { get; }

        /// <summary>Raised on the main thread when the local participant's quality changes.</summary>
        event Action<ConnectionQuality> LocalConnectionQualityChanged;
    }
}
