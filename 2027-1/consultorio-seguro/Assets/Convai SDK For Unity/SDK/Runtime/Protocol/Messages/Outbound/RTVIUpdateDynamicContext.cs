using Convai.Runtime.DynamicContext;

namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>
    ///     Message to update the bot's temporary runtime (ephemeral) context in a unified way.
    /// </summary>
    internal sealed class RTVIUpdateDynamicContext : RTVISendMessageBase
    {
        public RTVIUpdateDynamicContext(ConvaiDynamicContextUpdate update)
        {
            Type = "context-update";
            Data = new DynamicContext(update);
        }
    }
}
