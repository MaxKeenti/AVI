namespace Convai.Runtime.Permissions
{
    /// <summary>Facts about the running platform that switch SDK behaviour.</summary>
    internal static class ConvaiPlatform
    {
        /// <summary>
        ///     Whether this is a WebGL player running in a browser. Always false in the Editor, even with the
        ///     WebGL build target active.
        /// </summary>
        internal static bool IsBrowserPlayer =>
#if UNITY_WEBGL && !UNITY_EDITOR
            true;
#else
            false;
#endif
    }
}
