using System;
using System.Collections.Generic;
using Convai.Domain.Types;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Transport;

namespace Convai.Runtime.Room
{
    internal enum RoomStartupFailureReason
    {
        None = 0,
        MissingOwnershipProvider,
        MissingPlayer,
        MissingCharacters,
        MissingConversationTarget,
        MissingRuntimeCredentials,
        MissingControllerFactory,
        ControllerCreationFailed
    }

    internal sealed class ActiveConversationTarget
    {
        /// <param name="character">The character that takes the first turn. Never <c>null</c>.</param>
        /// <param name="isExplicit">
        ///     Whether <paramref name="character" /> is the project's assigned Initial Character
        ///     rather than the derived first-in-scene-order fallback.
        /// </param>
        /// <exception cref="ArgumentNullException">
        ///     <paramref name="character" /> is <c>null</c>. A room with nobody to open on is a
        ///     composition failure, and failing here names it where it happened rather than letting
        ///     a null reach the connect request.
        /// </exception>
        public ActiveConversationTarget(IConvaiCharacterAgent character, bool isExplicit = false)
        {
            Character = character ?? throw new ArgumentNullException(nameof(character));
            IsExplicit = isExplicit;
        }

        /// <summary>The character the room opens on.</summary>
        public IConvaiCharacterAgent Character { get; }

        /// <summary>
        ///     Whether this is the project's assigned Initial Character rather than a derived one.
        /// </summary>
        /// <remarks>
        ///     The distinction decides whether a change here is worth a reconnect. An assigned
        ///     Initial Character is a decision about how the room is created and must be honoured.
        ///     The derived fallback — the first connectable character in scene order — is not a
        ///     decision at all: it moves whenever the roster moves, so treating it as one made every
        ///     roster edit after the first one impossible.
        /// </remarks>
        public bool IsExplicit { get; }
    }

    internal sealed class RoomOwnershipSnapshot
    {
        public RoomOwnershipSnapshot(
            IConvaiPlayerAgent player,
            IReadOnlyList<IConvaiCharacterAgent> characters,
            ActiveConversationTarget conversationTarget = null,
            IReadOnlyList<IConvaiCharacterAgent> retainedCharacters = null)
        {
            Player = player;
            Characters = characters ?? Array.Empty<IConvaiCharacterAgent>();
            ConversationTarget = conversationTarget;
            RetainedCharacters = retainedCharacters ?? Characters;
        }

        /// <summary>The player the room is opened for.</summary>
        public IConvaiPlayerAgent Player { get; }

        /// <summary>
        ///     The characters that could join a room being opened now: owned, selected, and active.
        /// </summary>
        public IReadOnlyList<IConvaiCharacterAgent> Characters { get; }

        /// <summary>
        ///     The characters a live room should keep a seat for: owned and selected, whether or not
        ///     they are active right now.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Separate from <see cref="Characters" /> because joining and staying are different
        ///         questions. A disabled character cannot join a room — there is nothing in the scene
        ///         to route audio to — but it has not left one either. It is behind a wall, pooled,
        ///         or hidden for a beat, and <c>SetActive(false)</c> is how Unity says all three.
        ///     </para>
        ///     <para>
        ///         Reading them as one list turned every component toggle into a membership
        ///         mutation: a new bot actor, a new participant identity, and a round trip that could
        ///         time out. Leaving instead means being destroyed, dropped from ownership, or taken
        ///         out of the room selection — decisions about the roster rather than about
        ///         visibility.
        ///     </para>
        /// </remarks>
        public IReadOnlyList<IConvaiCharacterAgent> RetainedCharacters { get; }
        public ActiveConversationTarget ConversationTarget { get; }
    }

    internal interface IRoomOwnershipProvider
    {
        public RoomOwnershipSnapshot CaptureOwnership();
    }

    internal sealed class RoomStartupCompositionResult
    {
        private RoomStartupCompositionResult(RoomStartupFailureReason failureReason)
        {
            FailureReason = failureReason;
        }

        public RoomStartupFailureReason FailureReason { get; }
        public bool IsSuccess => FailureReason == RoomStartupFailureReason.None;
        public IConvaiPlayerAgent Player { get; private set; }
        public List<IConvaiCharacterAgent> Characters { get; private set; }
        public IConvaiCharacterAgent ActiveCharacter { get; private set; }
        public IAgentRegistry AgentRegistry { get; private set; }
        public PlayerSessionAdapter PlayerSession { get; private set; }
        public IConvaiRoomController RoomController { get; private set; }

        public static RoomStartupCompositionResult Failure(RoomStartupFailureReason failureReason) =>
            new(failureReason);

        public static RoomStartupCompositionResult Success(
            IConvaiPlayerAgent player,
            List<IConvaiCharacterAgent> characters,
            IConvaiCharacterAgent activeCharacter,
            IAgentRegistry agentRegistry,
            PlayerSessionAdapter playerSession,
            IConvaiRoomController roomController)
        {
            return new RoomStartupCompositionResult(RoomStartupFailureReason.None)
            {
                Player = player,
                Characters = characters,
                ActiveCharacter = activeCharacter,
                AgentRegistry = agentRegistry,
                PlayerSession = playerSession,
                RoomController = roomController
            };
        }
    }

    internal sealed class RoomStartupComposer
    {
        /// <remarks>
        ///     Credentials are checked by <see cref="RoomCompositionService" /> before this runs.
        /// </remarks>
        public RoomStartupCompositionResult Compose(RoomCompositionContext context)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (context.AgentRegistry == null) throw new ArgumentNullException(nameof(context.AgentRegistry));
            if (context.Scheduler == null) throw new ArgumentNullException(nameof(context.Scheduler));
            if (context.OwnershipProvider == null)
                return RoomStartupCompositionResult.Failure(RoomStartupFailureReason.MissingOwnershipProvider);

            RoomOwnershipSnapshot ownership = context.OwnershipProvider.CaptureOwnership();

            IConvaiPlayerAgent player = ownership?.Player;
            if (player == null)
                return RoomStartupCompositionResult.Failure(RoomStartupFailureReason.MissingPlayer);

            IAgentRegistry registry = context.AgentRegistry;

            // Characters should already be registered in the registry
            IReadOnlyList<IConvaiCharacterAgent> ownedCharacters =
                ownership?.Characters ?? Array.Empty<IConvaiCharacterAgent>();
            var characters = new List<IConvaiCharacterAgent>(ownedCharacters);
            if (characters.Count == 0)
                return RoomStartupCompositionResult.Failure(RoomStartupFailureReason.MissingCharacters);

            IConvaiCharacterAgent activeCharacter = ownership?.ConversationTarget?.Character;
            if (activeCharacter == null || !ContainsReference(characters, activeCharacter))
                return RoomStartupCompositionResult.Failure(RoomStartupFailureReason.MissingConversationTarget);

            if (context.ControllerFactory == null)
                return RoomStartupCompositionResult.Failure(RoomStartupFailureReason.MissingControllerFactory);

            var playerSession = new PlayerSessionAdapter(player, context.EventHub);
            ITransportConfiguration configProvider = new TransportConfigurationBuilder()
                .WithCredentialProvider(context.CredentialProvider)
                .WithConnectionType(context.ConnectionType)
                .WithVideoTrackName(context.VideoTrackName)
                .WithServerEndpoint(context.ServerEndpoint)
                .WithLipSyncTransportOptions(
                    context.ResolveLipSyncTransportOptions?.Invoke(characters) ?? LipSyncTransportOptions.Disabled)
                .WithDebug(context.Debug)
                .Build();

            IConvaiRoomController roomController = context.ControllerFactory.Create(
                registry,
                playerSession,
                configProvider,
                context.Scheduler,
                context.Logger,
                context.EventHub);

            if (roomController == null)
                return RoomStartupCompositionResult.Failure(RoomStartupFailureReason.ControllerCreationFailed);

            return RoomStartupCompositionResult.Success(
                player,
                characters,
                activeCharacter,
                registry,
                playerSession,
                roomController);
        }

        private static bool ContainsReference(IReadOnlyList<IConvaiCharacterAgent> characters,
            IConvaiCharacterAgent candidate)
        {
            for (int i = 0; i < characters.Count; i++)
            {
                if (ReferenceEquals(characters[i], candidate))
                    return true;
            }

            return false;
        }
    }
}
