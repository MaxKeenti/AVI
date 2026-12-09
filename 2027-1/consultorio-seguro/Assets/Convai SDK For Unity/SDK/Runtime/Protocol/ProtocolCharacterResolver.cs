using Convai.Runtime.Behaviors;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Room;

namespace Convai.Runtime.Protocol
{
    /// <summary>Resolves protocol senders against the active roster before registry bindings.</summary>
    internal static class ProtocolCharacterResolver
    {
        /// <summary>
        ///     Attributes a sender to a character: through <see cref="TryResolve" />, or, in a room without a roster, to
        ///     the one character the room connected. The client transports can deliver a packet with no participant,
        ///     and a rosterless room runs only the character its connect request named.
        /// </summary>
        internal static bool TryAttribute(IAgentRegistry registry, string connectedCharacterId, string participantId,
            out IConvaiCharacterAgent agent) =>
            TryResolve(registry, participantId, out agent) ||
            TryGetConnectedCharacter(registry, connectedCharacterId, out agent);

        /// <summary>The character a rosterless room connected; false in a roster room.</summary>
        internal static bool TryGetConnectedCharacter(IAgentRegistry registry, string connectedCharacterId,
            out IConvaiCharacterAgent agent)
        {
            agent = null;
            if (registry == null || string.IsNullOrWhiteSpace(connectedCharacterId)) return false;
            if ((registry as IMultiCharacterSessionRegistry)?.CurrentMultiCharacterSession != null) return false;

            return registry.TryGetCharacter(connectedCharacterId, out agent) && agent != null &&
                   !string.IsNullOrWhiteSpace(agent.CharacterId);
        }

        internal static bool TryResolve(
            IAgentRegistry registry, string participantId, out IConvaiCharacterAgent agent)
        {
            agent = null;
            if (registry == null || string.IsNullOrWhiteSpace(participantId)) return false;

            if (registry is IMultiCharacterSessionRegistry multiRegistry &&
                multiRegistry.CurrentMultiCharacterSession is { } multiSession)
            {
                CharacterRoomMembership membership = multiSession.Resolve(null, participantId, participantId);
                if (membership?.Character != null)
                {
                    agent = membership.Character;
                    return true;
                }

                CharacterRoomMembership uniqueCharacter = multiSession.FindUniqueByCharacterId(participantId);
                if (uniqueCharacter?.Character != null)
                {
                    agent = uniqueCharacter.Character;
                    return true;
                }

                // A roster miss must not fall back to a stale or scene-only registry binding.
                return false;
            }

            if (registry.TryGetCharacterByParticipantId(participantId, out agent)) return agent != null;

            // Some transports surface identity/characterId instead of participant SID.
            return registry.TryGetCharacter(participantId, out agent) && agent != null;
        }
    }
}
