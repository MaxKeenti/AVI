namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>Outbound interrupt bot message.</summary>
    internal sealed class RTVIInterruptBot : RTVISendMessageBase
    {
        public RTVIInterruptBot()
        {
            Type = "interrupt-bot";
            Data = new EmptyData();
        }
    }
}
