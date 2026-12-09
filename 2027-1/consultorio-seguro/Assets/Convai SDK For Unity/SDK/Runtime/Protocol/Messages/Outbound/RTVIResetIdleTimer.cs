namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>Outbound reset idle timer message.</summary>
    internal sealed class RTVIResetIdleTimer : RTVISendMessageBase
    {
        /// <summary>
        ///     Initializes a new instance of the <see cref="RTVIResetIdleTimer" /> class.
        /// </summary>
        public RTVIResetIdleTimer()
        {
            Type = "reset-idle-timer";
            Data = new EmptyData();
        }
    }
}
