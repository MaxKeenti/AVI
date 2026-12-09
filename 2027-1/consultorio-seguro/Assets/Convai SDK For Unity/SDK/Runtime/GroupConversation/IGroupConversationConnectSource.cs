using System.Collections.Generic;
using Convai.CoreApi;
using Convai.Runtime.Components;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>
    ///     Supplies the <c>group_conversation</c> part of a multi-character room connect. While a source is
    ///     registered with the room (<c>ConvaiRoomManager.GroupConversationConnectSource</c>), a multi-character
    ///     create becomes a group voice conversation.
    /// </summary>
    internal interface IGroupConversationConnectSource
    {
        /// <summary>
        ///     Builds the request for this roster, in roster order. Returns null with an
        ///     <paramref name="error" /> when the authored data is invalid for this roster, and null with no
        ///     error to stay out of group mode.
        /// </summary>
        GroupConversationConnectRequest BuildConnectRequest(IReadOnlyList<ConvaiCharacter> roster, out string error);

        /// <summary>Words the player may use to address <paramref name="character" />; may be empty.</summary>
        IReadOnlyList<string> GetAliases(ConvaiCharacter character);
    }
}
