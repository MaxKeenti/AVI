using System;

namespace Convai.Runtime
{
    /// <summary>
    ///     Public static SDK metadata API.
    /// </summary>
    public static class ConvaiSDK
    {
        /// <summary>
        ///     The current version of the Convai SDK: the package.json version without its pre-release suffix.
        /// </summary>
        public static readonly Version Version = new(5, 0, 0);
    }
}
