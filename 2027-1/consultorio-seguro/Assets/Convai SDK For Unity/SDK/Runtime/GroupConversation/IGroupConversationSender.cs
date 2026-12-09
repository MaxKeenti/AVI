using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Protocol.Messages;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>
    ///     Sends a group conversation command to the room. The live room broadcasts it; tests and the simulator
    ///     capture it.
    /// </summary>
    internal interface IGroupConversationSender
    {
        Task SendAsync(RTVISendMessageBase message, CancellationToken ct = default);
    }
}
