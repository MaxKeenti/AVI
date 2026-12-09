namespace Convai.Runtime.Configuration
{
    /// <summary>
    ///     Convai service environment preset. Each preset sets the REST, Character API and realtime server URLs
    ///     together; <see cref="Custom" /> unlocks the raw URL fields.
    /// </summary>
    /// <remarks>
    ///     The numeric values are serialized in project settings. Preview keeps 1 (the old Beta preset, whose REST
    ///     host was a Preview alias) and Custom keeps 2, so saved projects keep their choice.
    /// </remarks>
    public enum ConvaiApiEnvironment
    {
        /// <summary>Production: api.convai.com, api2.convai.com and live.convai.com.</summary>
        Production = 0,

        /// <summary>
        ///     Preview: release candidates on the production cluster and database (api-preview.convai.com,
        ///     api2-preview.convai.com and realtime-api-preview.convai.com).
        /// </summary>
        Preview = 1,

        /// <summary>
        ///     Staging: the separate staging cluster and data (api-stg.convai.com, api2-stg.convai.com and
        ///     realtime-api-stg.convai.com).
        /// </summary>
        Staging = 3,

        /// <summary>Custom endpoints. Unlocks the raw REST, Character API and realtime server URL fields.</summary>
        Custom = 2
    }
}
