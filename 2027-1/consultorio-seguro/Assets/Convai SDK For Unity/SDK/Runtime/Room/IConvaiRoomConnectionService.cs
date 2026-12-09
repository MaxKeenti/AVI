using System;
using System.Collections.Generic;
using System.Threading;
using Convai.Domain.DomainEvents.Session;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Vision.Context;
using Convai.Domain.Types;
using Convai.Runtime.Behaviors;
using RtviSceneMetadata = Convai.Runtime.Protocol.Messages.SceneMetadata;

namespace Convai.Runtime.Room
{
    /// <summary>
    ///     Provides Unity-facing access to Convai room connection state, events, and room surfaces.
    ///     Uses platform-agnostic abstractions for cross-platform compatibility.
    /// </summary>
    internal interface IConvaiRoomConnectionService
    {
        /// <summary>
        ///     Gets the connection type configured for this room session.
        ///     Vision publishing is only active when this returns <see cref="ConvaiConnectionType.Video" />.
        /// </summary>
        public ConvaiConnectionType ConnectionType { get; }

        /// <summary>
        ///     Gets the current session state.
        /// </summary>
        public SessionState CurrentState { get; }

        /// <summary>
        ///     Indicates whether the SDK is currently connected to the Convai room.
        /// </summary>
        public bool IsConnected { get; }

        /// <summary>
        ///     Indicates whether the room has valid details (token, session, LiveKit room).
        /// </summary>
        public bool HasRoomDetails { get; }

        /// <summary>
        ///     Indicates whether a room ownership change has been accepted but still requires a disconnect/reconnect
        ///     before it becomes active.
        /// </summary>
        public bool HasPendingOwnershipReconnect { get; }

        /// <summary>
        ///     Gets the effective conversation input mode for the active session.
        ///     While connected, this reflects the live session mode. Otherwise it falls back to the configured defaults.
        /// </summary>
        public ConversationInputMode ActiveConversationInputMode { get; }

        /// <summary>
        ///     Gets the active room facade (null until connected).
        ///     Provides platform-agnostic access to room state and participants.
        /// </summary>
        public IRoomFacade CurrentRoom { get; }

        /// <summary>The canonical multi-character roster for the current room, or null for a single-character room.</summary>
        public MultiCharacterRoomSession CurrentMultiCharacterSession { get; }

        /// <summary>
        ///     Raised whenever the effective active conversation input mode changes.
        /// </summary>
        public event Action<ConversationInputMode> ConversationInputModeChanged;

        /// <summary>
        ///     Initiates a connection workflow using the configured room manager.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Operation resolving with the established room session.</returns>
        public IConvaiOperation<RoomSession> ConnectAsync(CancellationToken cancellationToken = default);

        /// <summary>
        ///     Initiates a connection workflow using per-call session connect options.
        /// </summary>
        /// <param name="options">Per-call connection options that override configured defaults for this connect attempt.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Operation resolving with the established room session.</returns>
        /// <remarks>
        ///     Options describe a new connection, so the room must be disconnected or failed. While it is
        ///     connecting or connected the operation fails with <c>SessionInvalidState</c>; disconnect first.
        /// </remarks>
        public IConvaiOperation<RoomSession> ConnectAsync(
            RoomSessionConnectOptions options,
            CancellationToken cancellationToken = default);

        /// <summary>Adds one local character instance to the current LiveKit room roster.</summary>
        public IConvaiOperation<CharacterRosterUpdateResult> AddCharacterAsync(
            IConvaiCharacterAgent character,
            string characterSessionId = null,
            CancellationToken cancellationToken = default);

        /// <summary>Removes one character membership from the current LiveKit room roster.</summary>
        /// <param name="membershipId">The seat to empty.</param>
        /// <param name="replacementTargetMembershipId">
        ///     Where the conversation goes if this seat holds it. The service reads it only when it
        ///     removes the seat it routes to. Leave it <c>null</c> and the SDK picks one when it sends the edit:
        ///     the current target if it stays, otherwise the first other Ready, enabled member.
        /// </param>
        /// <param name="cancellationToken">Stops waiting for the answer; the removal itself still goes ahead.</param>
        /// <remarks>
        ///     <para>
        ///         Refused with <c>replacement_target_required</c> when the seat holds the conversation and
        ///         no other member is Ready to take it — removing the only Ready character, for example —
        ///         and with <c>replacement_target_unavailable</c> when the named replacement is not Ready.
        ///         Refusals arrive as <see cref="CharacterRosterUpdateException" /> with that
        ///         <see cref="CharacterRosterUpdateException.Code" />.
        ///     </para>
        ///     <para>
        ///         Only removing the seat that holds the conversation pauses player input, for the round
        ///         trip that moves it.
        ///     </para>
        /// </remarks>
        public IConvaiOperation<CharacterRosterUpdateResult> RemoveCharacterAsync(
            string membershipId,
            string replacementTargetMembershipId = null,
            CancellationToken cancellationToken = default);

        /// <summary>Removes the membership bound to a local character instance.</summary>
        /// <remarks>
        ///     Behaves as <see cref="RemoveCharacterAsync(string, string, CancellationToken)" />, including
        ///     the replacement the SDK offers when <paramref name="replacementTargetMembershipId" /> is
        ///     <c>null</c>.
        /// </remarks>
        public IConvaiOperation<CharacterRosterUpdateResult> RemoveCharacterAsync(
            IConvaiCharacterAgent character,
            string replacementTargetMembershipId = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        ///     Ends the session and leaves the Convai room. The room is not kept for a rejoin, so the
        ///     next connect starts a fresh room.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        public IConvaiOperation<Unit> DisconnectAsync(CancellationToken cancellationToken = default);

        /// <summary>
        ///     Switches the active session between hands-free and push-to-talk without reconnecting.
        ///     This is only valid while the room is connected.
        /// </summary>
        public IConvaiOperation<Unit> SetConversationInputModeAsync(
            ConversationInputMode mode,
            CancellationToken cancellationToken = default);

        /// <summary>Sends a narrative trigger to a character.</summary>
        /// <param name="character">The character the trigger is for.</param>
        /// <param name="request">The trigger.</param>
        /// <returns>
        ///     Completes with the server's answer (<see cref="ServerCommandStatus.Succeeded" />,
        ///     <see cref="ServerCommandStatus.Failed" /> or <see cref="ServerCommandStatus.Unanswered" />). It completes
        ///     at once, unsent, when the room is not connected, when in a multi-character room the character is not
        ///     the conversation target or the target is changing, or when the message is over LiveKit's 15,360-byte
        ///     data limit.
        /// </returns>
        public IConvaiOperation<ServerCommandResult> SendNarrativeTrigger(IConvaiCharacterAgent character,
            ConvaiNarrativeTriggerRequest request);

        /// <summary>
        ///     Updates the scene metadata a character can use for contextual grounding. The server replaces the
        ///     character's scene metadata with it.
        /// </summary>
        /// <param name="character">The character to update; <c>null</c> means the conversation target.</param>
        /// <param name="sceneMetadata">Scene metadata entries to send.</param>
        /// <returns>As for <see cref="SendNarrativeTrigger" />.</returns>
        public IConvaiOperation<ServerCommandResult> UpdateSceneMetadata(IConvaiCharacterAgent character,
            IReadOnlyList<RtviSceneMetadata> sceneMetadata);

        /// <summary>
        ///     Updates a character's template keys for narrative design placeholder resolution. Template keys like
        ///     {PlayerName} in objectives are replaced with the corresponding value.
        /// </summary>
        /// <param name="character">The character to update.</param>
        /// <param name="templateKeys">Dictionary of key-value pairs to update.</param>
        /// <returns>As for <see cref="SendNarrativeTrigger" />.</returns>
        public IConvaiOperation<ServerCommandResult> UpdateTemplateKeys(IConvaiCharacterAgent character,
            Dictionary<string, string> templateKeys);

        /// <summary>
        ///     Enables or disables server-side text-to-speech output. The server can answer after the answer
        ///     timeout, so <see cref="ServerCommandStatus.Unanswered" /> does not mean it was not applied.
        /// </summary>
        public IConvaiOperation<ServerCommandResult> SetTtsEnabled(bool ttsEnabled);

        /// <summary>
        ///     Interrupts the bot's current speech output.
        /// </summary>
        public IConvaiOperation<ServerCommandResult> InterruptBot();

        /// <summary>
        ///     Resets server-side idle timeout tracking for the current session.
        /// </summary>
        public IConvaiOperation<ServerCommandResult> ResetIdleTimer();

        /// <summary>
        ///     Queries the backend's dynamic vision buffer for the current session and waits for the matching
        ///     acknowledgement. Use a new id for each fresh query: reusing an id returns Core's cached snapshot.
        ///     Does not retry automatically.
        /// </summary>
        public IConvaiOperation<ServerCommandResult> RequestVisionStatusAsync(string updateId = null);

        /// <summary>
        ///     Asks the backend to attach buffered vision frames to a turn and waits for the matching
        ///     acknowledgement. A request without a respond mode uses the vision lane default, Silent unless
        ///     changed, so the frames are attached without a reply. A successful acknowledgement may still report a
        ///     downgrade or no frames; inspect Extras or VisionContextTriggerReceived.Create. Does not retry
        ///     automatically or follow a new target. Group conversations refuse this command.
        /// </summary>
        public IConvaiOperation<ServerCommandResult> TriggerVisionAsync(ConvaiVisionTriggerRequest request);

        /// <summary>
        ///     Changes one input lane's respond mode for the rest of the session and waits for the backend's
        ///     acknowledgement, whose Extras carry the applied mode and the lane snapshot. Sent once more when no
        ///     answer comes. Group conversations refuse this command.
        /// </summary>
        public IConvaiOperation<ServerCommandResult> UpdateRespondModeAsync(ConvaiRespondModeLane lane,
            ConvaiRespondMode mode, string updateId = null);
    }

    /// <summary>
    ///     The room's session announcements for SDK components that must hear them synchronously and in the
    ///     room's order: <see cref="OnSessionStateChanged" /> after the room's own cleanup, then
    ///     <see cref="Connected" />. Game code uses <c>ConvaiManager.Events</c> instead.
    /// </summary>
    internal interface IRoomSessionEvents : IConvaiRoomConnectionService
    {
        /// <summary>
        ///     Raised whenever the room connection succeeds, after the room itself has connected, so
        ///     <see cref="IConvaiRoomConnectionService.CurrentRoom" /> is set when it is raised.
        /// </summary>
        public event Action Connected;

        /// <summary>Raised whenever the session state changes.</summary>
        public event Action<SessionStateChanged> OnSessionStateChanged;
    }

    internal interface IConvaiDynamicContextTransport
    {
        public IConvaiOperation<ServerCommandResult> SendDynamicContext(IConvaiCharacterAgent character,
            ConvaiDynamicContextUpdate update);
    }
}
