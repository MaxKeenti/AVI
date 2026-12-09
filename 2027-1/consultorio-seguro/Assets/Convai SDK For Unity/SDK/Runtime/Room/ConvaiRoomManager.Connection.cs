using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.Logging;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Utilities;
using UnityEngine;

namespace Convai.Runtime.Room
{
    public partial class ConvaiRoomManager
    {
        private readonly SemaphoreSlim _rosterMutationGate = new(1, 1);
        private readonly SemaphoreSlim _interactionTargetMutationGate = new(1, 1);
        private const int CanonicalRoutingRecoveryTimeoutSeconds = 30;

        /// <summary>
        ///     How long a target change waits for its answer before the room is asked again. A round trip
        ///     was measured at over a second; player input stays closed while it waits.
        /// </summary>
        private const int TargetCommandProbeDelaySeconds = 3;

        internal Func<int, CancellationToken, Task> CanonicalRoutingDelay { get; set; } = ConvaiTimers.Delay;

        /// <summary>
        ///     The seat a game last asked for directly, through <c>ConvaiManager.TalkTo</c> or
        ///     <c>ConvaiManager.ClearConversationTargetAsync</c>: empty for a clear, and <c>null</c> once
        ///     automatic targeting has seen the route land there.
        /// </summary>
        /// <remarks>
        ///     Automatic targeting yields to it, so the choice holds until the player looks or moves
        ///     elsewhere rather than being undone on the next evaluation.
        /// </remarks>
        internal string ExplicitConversationTargetMembershipId { get; set; }

        internal ResolvedTurnTakingOptions CurrentResolvedTurnTakingOptions =>
            _roomConnectionRuntimeAdapter?.CurrentResolvedTurnTakingOptions ?? ResolvedTurnTakingOptions.DefaultHandsFree;

        internal bool IsConversationInputModeTransitionInProgress => _conversationInputModeTransitionInProgress;

        IConvaiOperation<RoomSession> IConvaiRoomConnectionService.ConnectAsync(CancellationToken cancellationToken) =>
            ConnectAsync(cancellationToken);

        IConvaiOperation<RoomSession> IConvaiRoomConnectionService.ConnectAsync(
            RoomSessionConnectOptions options,
            CancellationToken cancellationToken) =>
            ConnectAsync(options, cancellationToken);

        internal IConvaiOperation<RoomSession> ConnectAsync(CancellationToken cancellationToken = default) =>
            ConnectAsync(null, cancellationToken);

        internal IConvaiOperation<RoomSession> ConnectAsync(
            RoomSessionConnectOptions options,
            CancellationToken cancellationToken = default)
        {
            _connectWhenCharactersArrive = false;
            RoomSessionConnectOptions connectOptions = options?.Clone();
            // The clone carries the auth token for this connect; the caller's copy must not keep it.
            options?.ClearExplicitAuthToken();
            if (ConnectionCoordinator == null)
            {
                connectOptions?.ClearExplicitAuthToken();
                return ConvaiOperation<RoomSession>.Failed(
                    new ConvaiOperationException(SessionErrorCodes.ConnectionFailed,
                        "[ConvaiRoomManager] ConnectAsync called before room coordinators were initialized."));
            }

            IConvaiOperation<RoomSession> operation = ConnectionCoordinator.ConnectAsync(connectOptions, cancellationToken);
            return connectOptions == null
                ? operation
                : ConvaiOperation<RoomSession>.FromTask(ClearAuthTokenAfterConnectAsync(operation, connectOptions));
        }

        // A connect refused or failed before it read the token must not leave it in the options either.
        private static async Task<RoomSession> ClearAuthTokenAfterConnectAsync(
            IConvaiOperation<RoomSession> operation,
            RoomSessionConnectOptions connectOptions)
        {
            try
            {
                return await operation.AsTask();
            }
            finally
            {
                connectOptions.ClearExplicitAuthToken();
            }
        }

        IConvaiOperation<CharacterRosterUpdateResult> IConvaiRoomConnectionService.AddCharacterAsync(
            IConvaiCharacterAgent character,
            string characterSessionId,
            CancellationToken cancellationToken) =>
            AddCharacterAsync(character, characterSessionId, cancellationToken);

        internal IConvaiOperation<CharacterRosterUpdateResult> AddCharacterAsync(
            IConvaiCharacterAgent character,
            string characterSessionId = null,
            CancellationToken cancellationToken = default) =>
            ConvaiOperation<CharacterRosterUpdateResult>.FromTask(
                AddCharacterCoreAsync(character, characterSessionId, cancellationToken));

        internal Task<CharacterRosterUpdateResult> AddCharacterTrackedAsync(
            IConvaiCharacterAgent character,
            Action<MultiCharacterRoomSession, Task<CharacterRosterUpdateResult>> canonicalCommandRegistered,
            string characterSessionId = null,
            CancellationToken cancellationToken = default) =>
            AddCharacterCoreAsync(
                character,
                characterSessionId,
                cancellationToken,
                canonicalCommandRegistered);

        private async Task<CharacterRosterUpdateResult> AddCharacterCoreAsync(
            IConvaiCharacterAgent character,
            string characterSessionId,
            CancellationToken cancellationToken,
            Action<MultiCharacterRoomSession, Task<CharacterRosterUpdateResult>>
                canonicalCommandRegistered = null)
        {
            if (character == null) throw new ArgumentNullException(nameof(character));
            if (string.IsNullOrWhiteSpace(character.CharacterId))
                throw new ArgumentException("The character must have a character ID.", nameof(character));

            RoomConnectionRuntimeAdapter.EnsureUnversionedRosterCharacter(character);

            MultiCharacterRoomSession session = CurrentMultiCharacterSession ??
                throw new InvalidOperationException("No multi-character room session is active.");
            if (session.FindByCharacter(character) != null)
                throw new ArgumentException(
                    "This local character instance is already a member of the current room. " +
                    "Use another instance when adding a clone.",
                    nameof(character));

            // The connect path checks the same ceiling on the whole roster at once. Adding one at a
            // time reaches it just as surely, and reaching it that way is the harder one to see: the
            // room worked for forty-nine characters and the fiftieth is where it stops.
            if (session.Characters.Count >= MultiCharacterRoomLimits.MaxCharacters)
                throw new InvalidOperationException(
                    MultiCharacterRoomLimits.DescribeOverflow(session.Characters.Count + 1));

            // And the same identity rule, for the same reason: the roster this joins is one the
            // connect path already proved clean, so the arriving character is the only one that can
            // break it. Refused here rather than in the room, where the collision would show up as
            // one character answering in another's place.
            if (MultiCharacterRosterIdentity.ConflictsWithRoster(
                    CollectRosterCharacters(session),
                    character,
                    out IConvaiCharacterAgent conflicting))
                throw new ArgumentException(
                    MultiCharacterRosterIdentity.DescribeDuplicate(conflicting, character),
                    nameof(character));

            return await UpdateRosterCoreAsync(
                session,
                character,
                string.IsNullOrWhiteSpace(characterSessionId) ? null : characterSessionId,
                null,
                null,
                cancellationToken,
                canonicalCommandRegistered);
        }

        /// <summary>
        ///     The characters a room's memberships stand for, as a plain list.
        /// </summary>
        /// <remarks>
        ///     Built rather than cached: a roster edit is a rare, deliberate call, and a cache of
        ///     the thing being edited is one more place for the room and the roster to disagree.
        ///     Memberships whose character has been destroyed are dropped — there is no identity
        ///     left to clash with.
        /// </remarks>
        private static List<IConvaiCharacterAgent> CollectRosterCharacters(MultiCharacterRoomSession session)
        {
            IReadOnlyList<CharacterRoomMembership> memberships = session.Characters;
            var characters = new List<IConvaiCharacterAgent>(memberships.Count);
            for (int i = 0; i < memberships.Count; i++)
                if (memberships[i]?.Character is { } member)
                    characters.Add(member);

            return characters;
        }

        IConvaiOperation<CharacterRosterUpdateResult> IConvaiRoomConnectionService.RemoveCharacterAsync(
            IConvaiCharacterAgent character,
            string replacementTargetMembershipId,
            CancellationToken cancellationToken) =>
            RemoveCharacterAsync(character, replacementTargetMembershipId, cancellationToken);

        internal IConvaiOperation<CharacterRosterUpdateResult> RemoveCharacterAsync(
            IConvaiCharacterAgent character,
            string replacementTargetMembershipId = null,
            CancellationToken cancellationToken = default) =>
            ConvaiOperation<CharacterRosterUpdateResult>.FromTask(
                RemoveCharacterCoreAsync(character, replacementTargetMembershipId, cancellationToken));

        private async Task<CharacterRosterUpdateResult> RemoveCharacterCoreAsync(
            IConvaiCharacterAgent character,
            string replacementTargetMembershipId,
            CancellationToken cancellationToken)
        {
            if (character == null) throw new ArgumentNullException(nameof(character));
            MultiCharacterRoomSession session = CurrentMultiCharacterSession ??
                throw new InvalidOperationException("No multi-character room session is active.");
            CharacterRoomMembership membership = session.FindByCharacter(character) ??
                throw new ArgumentException("The character is not a member of the current room.", nameof(character));
            return await RemoveCharacterCoreAsync(
                session,
                membership.MembershipId,
                replacementTargetMembershipId,
                cancellationToken,
                offerDefaultReplacement: true);
        }

        IConvaiOperation<CharacterRosterUpdateResult> IConvaiRoomConnectionService.RemoveCharacterAsync(
            string membershipId,
            string replacementTargetMembershipId,
            CancellationToken cancellationToken) =>
            RemoveCharacterAsync(membershipId, replacementTargetMembershipId, cancellationToken);

        internal IConvaiOperation<CharacterRosterUpdateResult> RemoveCharacterAsync(
            string membershipId,
            string replacementTargetMembershipId = null,
            CancellationToken cancellationToken = default) =>
            ConvaiOperation<CharacterRosterUpdateResult>.FromTask(
                RemoveCharacterByMembershipCoreAsync(
                    membershipId,
                    replacementTargetMembershipId,
                    cancellationToken,
                    offerDefaultReplacement: true));

        internal Task<CharacterRosterUpdateResult> RemoveCharacterTrackedAsync(
            string membershipId,
            string replacementTargetMembershipId,
            Action<MultiCharacterRoomSession, Task<CharacterRosterUpdateResult>> canonicalCommandRegistered,
            CancellationToken cancellationToken = default) =>
            RemoveCharacterByMembershipCoreAsync(
                membershipId,
                replacementTargetMembershipId,
                cancellationToken,
                canonicalCommandRegistered: canonicalCommandRegistered);

        private async Task<CharacterRosterUpdateResult> RemoveCharacterByMembershipCoreAsync(
            string membershipId,
            string replacementTargetMembershipId,
            CancellationToken cancellationToken,
            bool offerDefaultReplacement = false,
            Action<MultiCharacterRoomSession, Task<CharacterRosterUpdateResult>>
                canonicalCommandRegistered = null)
        {
            MultiCharacterRoomSession session = CurrentMultiCharacterSession ??
                throw new InvalidOperationException("No multi-character room session is active.");
            if (session.FindByMembershipId(membershipId) == null)
                throw new ArgumentException("The membership is not part of the current room.", nameof(membershipId));
            return await RemoveCharacterCoreAsync(
                session,
                membershipId,
                replacementTargetMembershipId,
                cancellationToken,
                offerDefaultReplacement,
                canonicalCommandRegistered);
        }

        /// <param name="offerDefaultReplacement">
        ///     Offers a handover when the caller named none. Set by the public calls only: the live roster's
        ///     <c>null</c> means it found no member to hand over to, and must stand.
        /// </param>
        private async Task<CharacterRosterUpdateResult> RemoveCharacterCoreAsync(
            MultiCharacterRoomSession session,
            string membershipId,
            string replacementTargetMembershipId,
            CancellationToken cancellationToken,
            bool offerDefaultReplacement = false,
            Action<MultiCharacterRoomSession, Task<CharacterRosterUpdateResult>>
                canonicalCommandRegistered = null)
        {
            if (!string.IsNullOrWhiteSpace(replacementTargetMembershipId) &&
                session.FindByMembershipId(replacementTargetMembershipId) == null)
                throw new ArgumentException(
                    "The replacement target is not part of the current room.",
                    nameof(replacementTargetMembershipId));
            if (string.Equals(membershipId, replacementTargetMembershipId, StringComparison.Ordinal))
                throw new ArgumentException(
                    "The replacement target cannot be the membership being removed.",
                    nameof(replacementTargetMembershipId));

            return await UpdateRosterCoreAsync(
                session,
                null,
                null,
                membershipId,
                replacementTargetMembershipId,
                cancellationToken,
                canonicalCommandRegistered,
                offerDefaultReplacement);
        }

        private async Task<CharacterRosterUpdateResult> UpdateRosterCoreAsync(
            MultiCharacterRoomSession session,
            IConvaiCharacterAgent addedCharacter,
            string characterSessionId,
            string removedMembershipId,
            string replacementTargetMembershipId,
            CancellationToken cancellationToken,
            Action<MultiCharacterRoomSession, Task<CharacterRosterUpdateResult>>
                canonicalCommandRegistered = null,
            bool offerDefaultReplacement = false)
        {
            await ConvaiTimers.WaitAsync(_rosterMutationGate, cancellationToken);
            ConversationTargetRoutingLease routingLease = null;
            bool releaseRosterMutationGate = true;
            try
            {
                EnsureCurrentMultiCharacterSession(session);
                ObserveConversationTargetSession(session);
                // The service refuses to remove the seat it routes to without somewhere to move the conversation,
                // and its record of that seat can differ from this client's. Offer the same handover the live
                // roster does, chosen from the room as it is now: an earlier edit may have changed it while this
                // one waited.
                if (offerDefaultReplacement && string.IsNullOrWhiteSpace(replacementTargetMembershipId))
                    replacementTargetMembershipId = ResolveHandoverMembershipId(
                        session,
                        session.FindByMembershipId(removedMembershipId),
                        session.Characters,
                        null);
                ValidateRosterMutation(
                    session,
                    addedCharacter,
                    removedMembershipId,
                    replacementTargetMembershipId);

                RTVIHandler handler = RtvHandler ??
                    throw new InvalidOperationException("The room data channel is not ready.");
                CharacterRoomMembership replacement = string.IsNullOrWhiteSpace(replacementTargetMembershipId)
                    ? null
                    : session.FindByMembershipId(replacementTargetMembershipId);
                CharacterRoomMembership removedMembership = string.IsNullOrWhiteSpace(removedMembershipId)
                    ? null
                    : session.FindByMembershipId(removedMembershipId);
                bool removesActiveTarget = !string.IsNullOrWhiteSpace(removedMembershipId) &&
                                           string.Equals(
                                               session.ActiveMembershipId,
                                               removedMembershipId,
                                               StringComparison.Ordinal);
                // Only a removal of the target moves the conversation, so only that one closes player input. The
                // replacement still goes on the wire for every removal; if the service's record of the target
                // differed, its answer reconciles the route.
                if (removesActiveTarget)
                    routingLease = BeginConversationTargetRouting(
                        replacement?.Character as ConvaiCharacter,
                        isTargetCommand: false);
                routingLease ??= new ConversationTargetRoutingLease(() => { });
                string commandId = Guid.NewGuid().ToString("N");
                using var linkedCts = ConvaiTimers.CreateLinkedTimeoutSource(
                    TimeSpan.FromSeconds(15),
                    cancellationToken);
                CharacterRosterCommandRegistration registration = session.RegisterTrackedRosterCommand(
                    commandId,
                    addedCharacter,
                    removedMembershipId,
                    linkedCts.Token,
                    replacementTargetMembershipId);
                Task<CharacterRosterUpdateResult> response = registration.CallerCompletion;
                int commandRosterEpoch = session.RosterEpoch;
                routingLease.MarkCanonicalCommandRegistered();
                Task<CharacterRosterUpdateResult> canonicalOutcome = TrackCanonicalRoutingAsync(
                    session,
                    registration.CanonicalCompletion,
                    commandRosterEpoch,
                    "character-roster update",
                    routingLease,
                    reason => session.ClaimRosterCommandTimeout(commandId, reason));
                // Missing-command-id responses can only be correlated while exactly one roster
                // command is pending. Transfer semaphore ownership to the canonical lifetime so a
                // caller timeout cannot register a second ambiguous command.
                releaseRosterMutationGate = false;
                _ = ReleaseRosterMutationGateAfterCanonicalAsync(canonicalOutcome);
                canonicalOutcome.Forget();
                if (addedCharacter != null)
                    _ = ObserveRosterAddAsync(session, addedCharacter, canonicalOutcome);
                else if (removedMembership != null)
                    _ = ObserveRosterRemoveAsync(session, removedMembership, canonicalOutcome);

                IReadOnlyList<RTVICharacterRosterUpdate.CharacterRosterAddition> additions =
                    addedCharacter == null
                        ? Array.Empty<RTVICharacterRosterUpdate.CharacterRosterAddition>()
                        : new[]
                        {
                            new RTVICharacterRosterUpdate.CharacterRosterAddition(
                                addedCharacter.CharacterId,
                                string.IsNullOrWhiteSpace(characterSessionId) ? null : characterSessionId)
                        };
                IReadOnlyList<string> removals = string.IsNullOrWhiteSpace(removedMembershipId)
                    ? Array.Empty<string>()
                    : new[] { removedMembershipId };
                try
                {
                    try
                    {
                        canonicalCommandRegistered?.Invoke(session, canonicalOutcome);
                        await handler.SendDataAsync(new RTVICharacterRosterUpdate(
                            commandId,
                            session.RoomSessionId,
                            commandRosterEpoch,
                            additions,
                            removals,
                            replacementTargetMembershipId));
                    }
                    catch (Exception exception)
                    {
                        session.FailRosterCommand(commandId, exception);
                        try
                        {
                            await response;
                        }
                        catch
                        {
                            // Observe the caller view before preserving the original send failure.
                        }
                        throw;
                    }
                    return await response;
                }
                catch (OperationCanceledException) when (linkedCts.IsCancellationRequested &&
                                                         !cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        "Timed out waiting for the character-roster-update acknowledgement.");
                }
                finally
                {
                    if (!response.IsCompleted) linkedCts.Cancel();
                    routingLease?.ReleaseAfterCallerCompletion();
                }
            }
            finally
            {
                routingLease?.ReleaseAfterCallerCompletion();
                if (releaseRosterMutationGate)
                    _rosterMutationGate.Release();
            }
        }

        private async Task ReleaseRosterMutationGateAfterCanonicalAsync(Task canonicalOutcome)
        {
            try
            {
                await canonicalOutcome;
            }
            catch
            {
                // The canonical observers own reporting. This continuation owns only serialization.
            }
            finally
            {
                _rosterMutationGate.Release();
            }
        }

        private void ValidateRosterMutation(
            MultiCharacterRoomSession session,
            IConvaiCharacterAgent addedCharacter,
            string removedMembershipId,
            string replacementTargetMembershipId)
        {
            if (addedCharacter != null && session.FindByCharacter(addedCharacter) != null)
                throw new InvalidOperationException(
                    "The local character was added while this roster update was waiting.");
            if (!string.IsNullOrWhiteSpace(removedMembershipId) &&
                session.FindByMembershipId(removedMembershipId) == null)
                throw new InvalidOperationException(
                    "The character membership was removed while this roster update was waiting.");
            if (!string.IsNullOrWhiteSpace(replacementTargetMembershipId) &&
                session.FindByMembershipId(replacementTargetMembershipId) == null)
                throw new InvalidOperationException(
                    "The replacement target was removed while this roster update was waiting.");
            if (!string.IsNullOrWhiteSpace(removedMembershipId) &&
                string.Equals(removedMembershipId, replacementTargetMembershipId, StringComparison.Ordinal))
                throw new ArgumentException(
                    "The replacement target cannot be the membership being removed.",
                    nameof(replacementTargetMembershipId));
        }

        /// <summary>
        ///     Starts a target change while exposing the canonical response separately from the
        ///     caller's bounded wait. Used by the manager to keep input closed across a timeout.
        /// </summary>
        internal Task<InteractionTargetResult> SetInteractionTargetTrackedAsync(
            string membershipId,
            Action<MultiCharacterRoomSession, Task<InteractionTargetResult>> canonicalCommandRegistered,
            CancellationToken cancellationToken = default) =>
            SetInteractionTargetByMembershipCoreAsync(
                membershipId,
                cancellationToken,
                canonicalCommandRegistered);

        /// <summary>
        ///     Fails closed when a registered target command never receives an authoritative
        ///     response. Input is made unavailable before the ambiguous session is retired.
        /// </summary>
        private bool RecoverAmbiguousConversationRouting(
            MultiCharacterRoomSession session,
            int commandEpoch,
            int currentEpoch,
            string commandDescription)
        {
            if (AgentRegistry is not IMultiCharacterSessionRegistry registry ||
                !registry.TryClaimMultiCharacterSessionForRecovery(session))
                return false;

            return ConversationTargetAmbiguityRecovery.RecoverIfCurrent(
                true,
                commandEpoch,
                currentEpoch,
                () => UpdateSessionState(SessionState.Disconnecting),
                session.Retire,
                () =>
                    // A client disconnect: the ambiguous room is abandoned, never rejoined.
                    DisconnectAsync().AsTask().Forget("Ambiguous conversation-routing recovery disconnect"));
        }

        /// <summary>
        ///     Owns a routing lease until the canonical response, a newer authoritative epoch, or
        ///     fail-closed room recovery resolves the ambiguity.
        /// </summary>
        /// <param name="probeUnansweredCommand">
        ///     Asks the room again once the answer is <see cref="TargetCommandProbeDelaySeconds" />
        ///     late. The recovery deadline still runs from the original command.
        /// </param>
        private async Task<T> TrackCanonicalRoutingAsync<T>(
            MultiCharacterRoomSession session,
            Task<T> canonicalCompletion,
            int commandEpoch,
            string commandDescription,
            ConversationTargetRoutingLease routingLease,
            Func<Exception, CanonicalRoutingTimeoutDisposition> claimUnresolvedCommand,
            bool releaseOlderTargetCommandsOnCanonicalResponse = false,
            Func<Task> probeUnansweredCommand = null)
        {
            bool recovered = false;
            bool authoritativeTargetResponse = false;
            try
            {
                Task deadline = CanonicalRoutingDelay(
                    CanonicalRoutingRecoveryTimeoutSeconds * 1000, CancellationToken.None);
                if (probeUnansweredCommand != null)
                {
                    await ConvaiTimers.WhenAny(
                        canonicalCompletion,
                        CanonicalRoutingDelay(TargetCommandProbeDelaySeconds * 1000, CancellationToken.None));
                    if (!canonicalCompletion.IsCompleted)
                    {
                        try
                        {
                            // Sending can itself stall. Keep the original recovery deadline running.
                            probeUnansweredCommand().Forget();
                        }
                        catch (Exception exception)
                        {
                            // The probe only shortens the wait; the deadline below still owns the outcome.
                            ConvaiLogger.Warning(
                                $"Could not ask the room again about an unanswered {commandDescription} " +
                                $"command ({exception.GetType().Name}).",
                                LogCategory.SDK);
                        }
                    }
                }

                Task completed = await ConvaiTimers.WhenAny(canonicalCompletion, deadline);
                // The deadline and acknowledgement can become runnable together. Prefer the
                // authoritative response whenever it has actually completed rather than turning a
                // scheduler tie into an unnecessary disconnect.
                if (ReferenceEquals(completed, canonicalCompletion) || canonicalCompletion.IsCompleted)
                {
                    try
                    {
                        T result = await canonicalCompletion;
                        authoritativeTargetResponse = releaseOlderTargetCommandsOnCanonicalResponse;
                        return result;
                    }
                    catch (InteractionTargetCommandException)
                    {
                        // A rejected target response may still carry a newer authoritative route.
                        authoritativeTargetResponse = releaseOlderTargetCommandsOnCanonicalResponse;
                        throw;
                    }
                }

                var timeout = new TimeoutException(
                    $"No authoritative {commandDescription} response arrived within " +
                    $"{CanonicalRoutingRecoveryTimeoutSeconds} seconds.");
                // Claiming and checking the epoch happen under the session's lock. This closes the
                // deadline race where an acknowledgement applied state between IsCompleted and a
                // separate epoch snapshot, only to have recovery disconnect the reconciled room.
                CanonicalRoutingTimeoutDisposition disposition =
                    claimUnresolvedCommand?.Invoke(timeout) ??
                    CanonicalRoutingTimeoutDisposition.RequiresRecovery;
                if (disposition == CanonicalRoutingTimeoutDisposition.ProvenWithoutAnswer)
                    ConvaiLogger.Warning(
                        $"No {commandDescription} answer arrived within {CanonicalRoutingRecoveryTimeoutSeconds} " +
                        "seconds, but the characters' own join and leave events show the change took effect. " +
                        "The room carries on.",
                        LogCategory.SDK);
                if (disposition is CanonicalRoutingTimeoutDisposition.AlreadyResolved
                    or CanonicalRoutingTimeoutDisposition.ProvenWithoutAnswer)
                {
                    try
                    {
                        T result = await canonicalCompletion;
                        authoritativeTargetResponse = releaseOlderTargetCommandsOnCanonicalResponse;
                        return result;
                    }
                    catch (InteractionTargetCommandException)
                    {
                        authoritativeTargetResponse = releaseOlderTargetCommandsOnCanonicalResponse;
                        throw;
                    }
                }

                if (disposition == CanonicalRoutingTimeoutDisposition.RequiresRecovery)
                    recovered = RecoverAmbiguousConversationRouting(
                        session,
                        commandEpoch,
                        commandEpoch,
                        commandDescription);

                timeout = new TimeoutException(
                    timeout.Message + " " +
                    (recovered
                        ? "The ambiguous room was retired and disconnected before input reopened."
                        : disposition == CanonicalRoutingTimeoutDisposition.Superseded
                            ? "A newer authoritative target response superseded it."
                            : "Its room is no longer current."));
                throw timeout;
            }
            finally
            {
                if (recovered)
                    routingLease.ReleaseAfterAmbiguousRecovery();
                else if (authoritativeTargetResponse)
                    routingLease.ReleaseAfterAuthoritativeTargetResponse();
                else
                    routingLease.ReleaseAfterCanonicalCompletion();
            }
        }

        private async Task<InteractionTargetResult> SetInteractionTargetByMembershipCoreAsync(
            string membershipId,
            CancellationToken cancellationToken,
            Action<MultiCharacterRoomSession, Task<InteractionTargetResult>> canonicalCommandRegistered = null)
        {
            MultiCharacterRoomSession session = CurrentMultiCharacterSession ??
                throw new InvalidOperationException("No multi-character room session is active.");
            CharacterRoomMembership membership = string.IsNullOrEmpty(membershipId)
                ? null
                : session.FindByMembershipId(membershipId) ??
                  throw new ArgumentException("The membership is not part of the current room.", nameof(membershipId));
            return await SetInteractionTargetCoreAsync(
                session,
                membership?.MembershipId,
                membership?.Character as ConvaiCharacter,
                cancellationToken,
                canonicalCommandRegistered);
        }

        private async Task<InteractionTargetResult> SetInteractionTargetCoreAsync(
            MultiCharacterRoomSession session,
            string targetMembershipId,
            ConvaiCharacter pendingTarget,
            CancellationToken cancellationToken,
            Action<MultiCharacterRoomSession, Task<InteractionTargetResult>> canonicalCommandRegistered = null)
        {
            await ConvaiTimers.WaitAsync(_interactionTargetMutationGate, cancellationToken);
            ConversationTargetRoutingLease routingLease = null;
            try
            {
                EnsureCurrentMultiCharacterSession(session);
                if (!string.IsNullOrWhiteSpace(targetMembershipId) &&
                    session.FindByMembershipId(targetMembershipId) == null)
                    throw new InvalidOperationException(
                        "The interaction target was removed while this update was waiting.");

                RTVIHandler handler = RtvHandler ??
                    throw new InvalidOperationException("The room data channel is not ready.");
                routingLease = BeginConversationTargetRouting(
                    pendingTarget,
                    isTargetCommand: true);
                string commandId = Guid.NewGuid().ToString("N");
                using var linkedCts = ConvaiTimers.CreateLinkedTimeoutSource(
                    TimeSpan.FromSeconds(10),
                    cancellationToken);
                InteractionTargetCommandRegistration registration =
                    session.RegisterTrackedTargetCommand(
                        commandId,
                        linkedCts.Token,
                        targetMembershipId ?? string.Empty);
                Task<InteractionTargetResult> response = registration.CallerCompletion;
                int commandRouteEpoch = session.RouteEpoch;
                routingLease.MarkCanonicalCommandRegistered();
                Task<InteractionTargetResult> canonicalOutcome = TrackCanonicalRoutingAsync(
                    session,
                    registration.CanonicalCompletion,
                    commandRouteEpoch,
                    "interaction-target",
                    routingLease,
                    reason => session.ClaimTargetCommandTimeout(
                        commandId,
                        commandRouteEpoch,
                        reason),
                    releaseOlderTargetCommandsOnCanonicalResponse: true,
                    () => ProbeUnansweredTargetCommandAsync(session, commandId, targetMembershipId));
                Task<InteractionTargetResult> publishedCanonicalOutcome =
                    ObserveCanonicalTargetCommandAsync(session, canonicalOutcome);
                publishedCanonicalOutcome.Forget();
                try
                {
                    try
                    {
                        // Manager-level failure observers await the publication wrapper, not the
                        // raw canonical task. A rejected response that also carries a newer route
                        // therefore always publishes that authoritative route before Failed.
                        canonicalCommandRegistered?.Invoke(session, publishedCanonicalOutcome);
                        await handler.SendDataAsync(new RTVIInteractionTarget(
                            commandId,
                            session.RoomSessionId,
                            targetMembershipId,
                            commandRouteEpoch));
                    }
                    catch (Exception exception)
                    {
                        session.FailTargetCommand(commandId, exception);
                        throw;
                    }
                    return await response;
                }
                catch (OperationCanceledException) when (linkedCts.IsCancellationRequested &&
                                                         !cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException("Timed out waiting for the interaction-target acknowledgement.");
                }
                finally
                {
                    if (!response.IsCompleted) linkedCts.Cancel();
                    routingLease.ReleaseAfterCallerCompletion();
                }
            }
            finally
            {
                routingLease?.ReleaseAfterCallerCompletion();
                _interactionTargetMutationGate.Release();
            }
        }

        /// <summary>
        ///     Asks the room again about a target change it has not answered, so that one lost answer
        ///     does not keep player input closed until the room is torn down.
        /// </summary>
        /// <remarks>
        ///     A new command for the same seat: the service answers a repeated command id only once.
        ///     It owns an input lease because it can still move the route after the original is refused.
        ///     If it goes unanswered too, the original's deadline and its own still retire the ambiguous room.
        /// </remarks>
        private async Task ProbeUnansweredTargetCommandAsync(
            MultiCharacterRoomSession session,
            string commandId,
            string targetMembershipId)
        {
            RTVIHandler handler = RtvHandler;
            if (handler == null || !ReferenceEquals(CurrentMultiCharacterSession, session)) return;

            string probeId = Guid.NewGuid().ToString("N");
            if (!session.TryRegisterTargetProbe(
                    commandId,
                    probeId,
                    out Task<InteractionTargetResult> probeCompletion,
                    out int probeRouteEpoch))
                return;

            // A slow answer is routine on a congested link, so this is not a warning.
            ConvaiLogger.Info(
                $"The room has not answered a conversation-target change within {TargetCommandProbeDelaySeconds} " +
                "seconds, so the SDK is asking again. Player input reopens as soon as the room answers.",
                LogCategory.SDK);
            ConversationTargetRoutingLease routingLease = null;
            try
            {
                routingLease = BeginConversationTargetRouting(
                    session.FindByMembershipId(targetMembershipId)?.Character as ConvaiCharacter,
                    isTargetCommand: true);
                routingLease.MarkCanonicalCommandRegistered();
                TrackCanonicalRoutingAsync(
                    session,
                    probeCompletion,
                    probeRouteEpoch,
                    "interaction-target probe",
                    routingLease,
                    reason => session.ClaimTargetCommandTimeout(probeId, probeRouteEpoch, reason)).Forget();
                await handler.SendDataAsync(new RTVIInteractionTarget(
                    probeId,
                    session.RoomSessionId,
                    targetMembershipId,
                    probeRouteEpoch));
            }
            catch (Exception exception)
            {
                session.FailTargetCommand(probeId, exception);
                // Lease setup can fail before the canonical observer is installed.
                probeCompletion.Forget();
            }
            finally
            {
                routingLease?.ReleaseAfterCallerCompletion();
            }
        }

        private void EnsureCurrentMultiCharacterSession(MultiCharacterRoomSession session)
        {
            if (!ReferenceEquals(CurrentMultiCharacterSession, session))
                throw new InvalidOperationException(
                    "The multi-character room changed while this update was waiting.");
        }

        IConvaiOperation<Unit> IConvaiRoomConnectionService.DisconnectAsync(CancellationToken cancellationToken) =>
            DisconnectAsync(cancellationToken);

        internal IConvaiOperation<Unit> DisconnectAsync(CancellationToken cancellationToken = default) =>
            ConvaiOperation<Unit>.FromTask(DisconnectAsyncCore(cancellationToken));

        private async Task<Unit> DisconnectAsyncCore(CancellationToken cancellationToken)
        {
            _connectWhenCharactersArrive = false;
            PushToTalk.PrepareControllersForDisconnect();
            PushToTalk.ResetPttSession();

            if (ConnectionCoordinator == null)
                return Unit.Value;

            return await ConnectionCoordinator.DisconnectAsync(cancellationToken).AsTask();
        }

        private void HandleCoordinatorStateChanged(SessionStateChanged stateChanged)
        {
            OnSessionStateChanged?.Invoke(stateChanged);

            // Nothing said before the session left Connected is owed a reply after it.
            if (stateChanged.NewState != SessionState.Connected)
                _awaitingReplyTracker?.Reset();

            if (stateChanged.NewState == SessionState.Connected &&
                stateChanged.OldState != SessionState.Connected)
            {
                // A reconnect that rejoined may have replaced the room; follow the one now current.
                ConnectionQualityTracker.Bind(CurrentRoom);
                RequestAutoStartMicrophone("session-connected");
                Connected?.Invoke();
                return;
            }

            if (stateChanged.NewState is SessionState.Disconnected or SessionState.Error)
            {
                ConnectionQualityTracker.Bind(null);
            }
        }

        private LocalConnectionQualityTracker ConnectionQualityTracker =>
            _connectionQualityTracker ??= new LocalConnectionQualityTracker(RaiseConnectionQualityChanged);

        private void RaiseConnectionQualityChanged(ConnectionQuality quality) =>
            SafeEventInvoker.Invoke(
                ConnectionQualityChanged,
                quality,
                _logger,
                "ConvaiRoomManager.ConnectionQualityChanged",
                LogCategory.Transport);

        private void HandleRtviMetrics(RtviMetricsReceived metrics)
        {
            if (!Debug) return;

            var parts = new List<string>();
            if (metrics.Ttfb != null && metrics.Ttfb.HasValues) parts.Add($"ttfb={metrics.Ttfb}");
            if (metrics.Processing != null && metrics.Processing.HasValues)
                parts.Add($"processing={metrics.Processing}");
            if (metrics.Custom != null && metrics.Custom.HasValues) parts.Add($"custom={metrics.Custom}");
            if (parts.Count == 0) return;

            ConvaiLogger.Info($"RTVI metrics: {string.Join(" | ", parts)}", LogCategory.Transport);
        }

        /// <summary>
        ///     How long after a <c>session-ending</c> notice a room drop counts as the server closing it.
        /// </summary>
        internal const double ServerSessionEndWindowSeconds = 10d;

        private void HandleUnexpectedRoomDisconnected(DisconnectReason transportReason)
        {
            // The server deleted the room: the transport says so itself, whether or not a session-ending came first.
            DisconnectReason announcedReason = ResolveUnexpectedDisconnectReason();
            DisconnectReason reason = transportReason == DisconnectReason.RoomDeleted
                ? DisconnectReason.RoomDeleted
                : announcedReason;
            // A session-ending notice still says whether the conversation can resume when the room is deleted after it.
            SessionEndingReceived? endedSession =
                announcedReason == DisconnectReason.ServerSessionEnded ? _pendingServerSessionEnd : null;
            bool closedByServer = reason is DisconnectReason.ServerSessionEnded or DisconnectReason.RoomDeleted;
            string completionMessage = closedByServer
                ? "Handled room close after the server ended the session"
                : "Handled unexpected room disconnect";
            ConvaiLogger.Info(
                closedByServer
                    ? "Room closed by the server; clearing runtime media/session state."
                    : "Room disconnected unexpectedly; clearing runtime media/session state.",
                LogCategory.SDK);
            ResetConnectionScopedRuntimeState();
            _roomConnectionRuntimeAdapter?.ClearResolvedCredentials();
            if (_roomDisconnectRuntimeAdapter != null)
            {
                _roomDisconnectRuntimeAdapter.HandleUnexpectedDisconnect(
                    reason,
                    CurrentState != SessionState.Disconnected,
                    completionMessage);
            }
            else
            {
                _bargeInCoordinator?.ResetForConnectionBoundary();
                try
                {
                    _audioTrackManager?.ResetForConnectionBoundary();
                    CompleteDisconnectionTracking(
                        reason,
                        CurrentState != SessionState.Disconnected,
                        completionMessage);
                }
                finally
                {
                    _bargeInCoordinator?.ResetForConnectionBoundary();
                }
            }

            // The server said the conversation cannot be resumed: the next connect starts a new one.
            if (endedSession is { Reconnectable: false } ending) ForgetResumableSession(ending.CharacterId);
        }

        private void ForgetResumableSession(string characterId) => ConnectionRuntime.ForgetResumableSession(characterId);

        private DisconnectReason ResolveUnexpectedDisconnectReason() =>
            _pendingServerSessionEnd is { } ending &&
            (DateTime.UtcNow - ending.Timestamp).TotalSeconds <= ServerSessionEndWindowSeconds
                ? DisconnectReason.ServerSessionEnded
                : DisconnectReason.TransportError;

        private void HandleSessionEnding(SessionEndingReceived ending)
        {
            // In a multi-character room one character's session ends and the room carries on.
            if (CurrentMultiCharacterSession != null) return;
            _pendingServerSessionEnd = ending;
        }

        /// <summary>
        ///     Sends the player's typed text to the conversation target, or says why it cannot.
        /// </summary>
        internal bool TrySendText(string text, out string refusal)
        {
            refusal = null;
            if (string.IsNullOrWhiteSpace(text))
                refusal = "the message is empty.";
            else if (GroupConversationModeFor(GroupConversationCommand.TypedText) == GroupConversationCommandMode.Refuse)
                refusal = "typed text is not available in a group conversation; use push-to-talk.";
            else if (!IsConnected)
                refusal = "the room is not connected. Start a conversation first.";
            else if (RtvHandler == null)
                refusal = "the room is not ready to send messages yet.";
            if (refusal != null) return false;

            if (!TryRouteCommand(CurrentMultiCharacterSession, null, out string[] destinations))
            {
                refusal = "the room has no conversation target, or the target is changing.";
                return false;
            }

            // The message id is the submission id: the server reads it, and the transcript entry keeps it.
            string messageId = Guid.NewGuid().ToString("N");
            var message = new RTVIUserTextMessage(text, messageId);
            // Refused (over LiveKit's data limit): the handler has logged it, and it never joins the transcript.
            if (!RtvHandler.TryPrepare(message, out byte[] bytes))
            {
                refusal = "the message is too large to send.";
                return false;
            }

            // The entry exists before the send starts, so a send that fails at once still marks it failed.
            _playerSession?.PublishTypedText(text, messageId);
            RtvHandler.SendPrepared(message, bytes, destinations);
            AwaitingReply.BeginTypedTurn();
            ConvaiLogger.Debug(DescribeSentUserText(messageId, text), LogCategory.SDK);
            return true;
        }

        /// <summary>Describes a sent text turn for diagnostics without its content.</summary>
        internal static string DescribeSentUserText(string messageId, string text) =>
            $"Sent user text message: id={messageId}, length={text?.Length ?? 0}";

        private void HandleRemoteAudioTrackSubscribed(IRemoteAudioTrack audioTrack, string participantSid,
            string participantIdentity)
        {
            _characterLifecycleCoordinator?.HandleRemoteAudioTrackSubscribed(
                audioTrack,
                participantSid,
                participantIdentity);
            PublishRecoveredCharacterReady(
                _characterLifecycleCoordinator?.TryRecoverCharacterReadyFromAudioTrack(
                    participantIdentity,
                    participantSid),
                "audio-track");
        }

        private void HandleRemoteAudioTrackUnsubscribed(string participantSid, string characterId) =>
            _characterLifecycleCoordinator?.HandleRemoteAudioTrackUnsubscribed(participantSid);

        private void RequestAutoStartMicrophone(string reason)
        {
            if (_suppressAutomaticMicrophoneStartForValidation)
            {
                ConvaiLogger.Debug(
                    $"Skipping auto-start microphone for an explicit validation run ({reason}).",
                    LogCategory.SDK);
                return;
            }

            if (_autoStartMicrophoneCompleted)
            {
                ConvaiLogger.Debug(
                    $"Auto-start microphone already completed for current connection; ignoring trigger ({reason}).",
                    LogCategory.SDK);
                return;
            }

            if (_autoStartMicrophonePending)
            {
                ConvaiLogger.Debug(
                    $"Auto-start microphone already scheduled; ignoring duplicate trigger ({reason}).",
                    LogCategory.SDK);
                return;
            }

            _autoStartMicrophonePending = true;
            _autoStartMicrophoneRequestId++;
            _autoStartMicrophoneCoroutine = StartCoroutine(AutoStartMicrophoneCoroutine(_autoStartMicrophoneRequestId));
            ConvaiLogger.Debug(
                $"Scheduled auto-start microphone request {_autoStartMicrophoneRequestId} ({reason}).",
                LogCategory.SDK);
        }

        private void ResetAutoStartMicrophoneState()
        {
            _autoStartMicrophoneRequestId++;
            _autoStartMicrophoneCompleted = false;
            _autoStartMicrophonePending = false;

            if (_autoStartMicrophoneCoroutine == null)
                return;

            StopCoroutine(_autoStartMicrophoneCoroutine);
            _autoStartMicrophoneCoroutine = null;
        }

        // Ends an automatic microphone start that will not open the microphone. The voice-processing switch begun
        // for it would otherwise hold the device's communication mode for a microphone that is not coming.
        private void AbandonAutoStartMicrophone()
        {
            _autoStartMicrophonePending = false;
            _autoStartMicrophoneCoroutine = null;
            ReleaseVoiceProcessingPreparation();
        }

        private void ReleaseVoiceProcessingPreparation() => _voiceProcessingPreparation?.Release();

        /// <summary>
        ///     How long auto-start waits before warning that the room still has not confirmed its
        ///     first character. The microphone remains closed after the warning.
        /// </summary>
        /// <remarks>
        ///     Generous, because the cost of waiting is a late microphone and the cost of not
        ///     waiting is speech nobody hears. It only ever elapses on a room that is unusually
        ///     slow or failed to announce its character, which the warning then reports once.
        /// </remarks>
        private const float AutoStartMicrophoneReadinessWaitSeconds = 10f;

        private IEnumerator AutoStartMicrophoneCoroutine(int requestId)
        {
            yield return new WaitForSecondsRealtime(ConnectionRuntime.ReconnectPolicy.AutoMicStartDelaySeconds);

            if (requestId != _autoStartMicrophoneRequestId)
                yield break;

            // Blocked browser audio playback does not block the microphone: capture needs no gesture, and in
            // Chrome a granted microphone is itself what lets the character's audio autoplay. A scene click or
            // EnableAudioAndStartListening() starts playback when the browser still refuses it.

            if (!IsConnected)
            {
                AbandonAutoStartMicrophone();
                yield break;
            }

            if (!CurrentResolvedTurnTakingOptions.ShouldAutoStartMicrophoneAfterConnect)
            {
                ConvaiLogger.Debug(
                    CurrentResolvedTurnTakingOptions.MicrophoneAllowed
                        ? "Skipping auto-start microphone because the resolved turn-taking policy " +
                          "uses open-on-first-press push-to-talk startup."
                        : "Skipping auto-start microphone because the session is text-only (microphone not allowed).",
                    LogCategory.SDK);
                AbandonAutoStartMicrophone();
                yield break;
            }

            // The microphone must not open before the character can hear it. A room that is
            // connected has not necessarily had its character announced by the service, and speech
            // captured in that window reaches nobody — the player talks and is answered by silence,
            // with nothing anywhere saying why. A single-character room needs no wait: its session
            // only reaches Connected once the character's own readiness signal arrives.
            float readinessDeadline = Time.realtimeSinceStartup + AutoStartMicrophoneReadinessWaitSeconds;
            bool readinessWarningEmitted = false;
            while (true)
            {
                if (requestId != _autoStartMicrophoneRequestId)
                    yield break;

                MultiCharacterRoomSession session = CurrentMultiCharacterSession;
                AutoStartMicrophoneReadinessAction action = AutoStartMicrophoneReadinessGate.Decide(
                    IsConnected,
                    session != null,
                    session?.IsReady ?? false,
                    Time.realtimeSinceStartup >= readinessDeadline,
                    readinessWarningEmitted);
                if (action == AutoStartMicrophoneReadinessAction.OpenMicrophone)
                    break;
                if (action == AutoStartMicrophoneReadinessAction.Abort)
                {
                    AbandonAutoStartMicrophone();
                    yield break;
                }

                if (action == AutoStartMicrophoneReadinessAction.WarnAndContinueWaiting)
                {
                    readinessWarningEmitted = true;
                    // The wait may now last indefinitely; do not hold the device's communication mode through it.
                    // The microphone enters the session itself when it finally opens.
                    ReleaseVoiceProcessingPreparation();
                    ConvaiLogger.Warning(
                        "Still waiting for the room to confirm its first character after " +
                        $"{AutoStartMicrophoneReadinessWaitSeconds:0.#}s. The microphone remains " +
                        "closed and will open when that character is ready.",
                        LogCategory.SDK);
                }

                yield return null;
            }

            if (requestId != _autoStartMicrophoneRequestId)
                yield break;

            bool startMuted = CurrentResolvedTurnTakingOptions.ShouldStartMutedAfterAutoStart;
            if (startMuted)
            {
                _conversationRoutingMicrophoneGate.AcceptPolicyMuteAfterConnectionBoundary();
                ApplyEffectiveMicMute(true);
            }

            int preparationGeneration = _voiceProcessingPreparation?.Generation ?? 0;
            AutoStartListeningAsync(StartListeningCoreAsync(restoreUserMute: !startMuted).AsTask(),
                preparationGeneration).Forget("StartListeningAsync");

            _autoStartMicrophoneCompleted = true;
            _autoStartMicrophonePending = false;
            _autoStartMicrophoneCoroutine = null;
        }

        private async Task AutoStartListeningAsync(Task listening, int preparationGeneration)
        {
            try
            {
                await IgnoreTextOnlyRefusalAsync(listening);
            }
            finally
            {
                // The published microphone holds the session from here on, or it failed to open; either way the
                // switch begun while connecting has done its job. A later connection's switch is not this one's.
                _voiceProcessingPreparation?.Release(preparationGeneration);
            }
        }

        private void UpdateSessionState(SessionState newState, SessionError? error = null) =>
            ConnectionRuntime.UpdateSessionState(newState, error);

        internal GroupConversationConnectRequest ActiveGroupConversationRequest =>
            _roomConnectionRuntimeAdapter?.ActiveGroupConversationRequest;

        private void RecordConnectionFailure(ConnectionFailure failure) => ConnectionRuntime.RecordConnectionFailure(failure);
        private void CompleteDisconnectionTracking(DisconnectReason reason, bool updateSessionState, string completionMessage) =>
            ConnectionRuntime.CompleteDisconnectionTracking(reason, updateSessionState, completionMessage);

        private void ResetConnectionScopedRuntimeState()
        {
            _roomConnectionRuntimeAdapter?.ClearActiveGroupConversation();
            EndGroupConversationSession();
            PushToTalk.ResetPttSession();
            ResetAutoStartMicrophoneState();
            ResetConversationTargetRoutingState();
            ExplicitConversationTargetMembershipId = null;
            _characterLifecycleCoordinator?.ResetRecoveredReadinessState();
        }

        internal void SetCurrentResolvedTurnTakingOptions(ResolvedTurnTakingOptions options) =>
            ConnectionRuntime.SetCurrentResolvedTurnTakingOptions(options);

        internal void PrepareSessionTurnTakingState(TurnTakingOptions sourceOptions, ResolvedTurnTakingOptions resolvedOptions) =>
            ConnectionRuntime.PrepareSessionTurnTakingState(sourceOptions, resolvedOptions);

        internal void UpdateConnectedSessionTurnTakingState(TurnTakingOptions sourceOptions, ResolvedTurnTakingOptions resolvedOptions) =>
            ConnectionRuntime.UpdateConnectedSessionTurnTakingState(sourceOptions, resolvedOptions);

        private void HandleCharacterReadyEvent(CharacterReady readyEvent)
        {
            // The service said it itself, so any recovery armed for this character has served its
            // purpose and must not fire behind the real signal.
            _characterLifecycleCoordinator?.DisarmRecovery(readyEvent.MembershipId);
            _characterLifecycleCoordinator?.HandleCharacterReady(readyEvent);
        }

        /// <summary>
        ///     Wakes an armed character-ready recovery after its grace, so a readiness signal that
        ///     never arrives still resolves. See <see cref="CharacterReadyRecoveryPolicy" />.
        /// </summary>
        private void ScheduleCharacterReadyRecoveryRecheck(string membershipId)
        {
            if (string.IsNullOrEmpty(membershipId) || !isActiveAndEnabled) return;
            StartCoroutine(CompleteCharacterReadyRecoveryAfterGrace(membershipId));
        }

        private IEnumerator CompleteCharacterReadyRecoveryAfterGrace(string membershipId)
        {
            // Realtime, because a paused or slowed game does not slow the service down. Waited out
            // against Time.realtimeSinceStartupAsDouble rather than WaitForSecondsRealtime's float
            // clock, because that is the clock the coordinator measures the grace against; a float
            // wait can round down and fire a few ms early, leaving the recheck unable to recover and
            // no later recheck scheduled.
            double deadline = Time.realtimeSinceStartupAsDouble + CharacterReadyRecoveryPolicy.DefaultGraceSeconds;
            while (Time.realtimeSinceStartupAsDouble < deadline)
                yield return null;

            CharacterReady? recovered = _characterLifecycleCoordinator?.TryCompleteArmedRecovery(membershipId);
            if (recovered.HasValue)
            {
                // Worth saying plainly: on a healthy connection this never fires, so seeing it means
                // the service's own readiness signal did not arrive and the grace is what unblocked
                // the character.
                {
                    if (_logger?.IsEnabled(LogLevel.Warning, LogCategory.SDK) == true)
                        _logger?.Warning(
                        $"'{recovered.Value.CharacterId}' was marked ready without a readiness signal " +
                        $"from the service, after waiting {CharacterReadyRecoveryPolicy.DefaultGraceSeconds:0.#}s. " +
                        "The conversation continues; if this repeats, the room is starting characters " +
                        "without announcing them.",
                        LogCategory.SDK);
                }
                PublishRecoveredCharacterReady(recovered, "grace-expired");
            }
        }

        private void HandleCharacterSpeechEvidence(CharacterSpeechStateChanged speechEvent)
        {
            _bargeInCoordinator?.ObserveCharacterSpeech(speechEvent);

            if (!speechEvent.IsSpeaking)
                return;

            PublishRecoveredCharacterReady(
                _characterLifecycleCoordinator?.TryRecoverCharacterReadyFromSpeech(speechEvent),
                "speech");
        }

        private void HandleServerCommandResult(ServerCommandResultReceived result) =>
            _bargeInCoordinator?.ObserveInterruptResult(result);

        private void HandlePlayerSpeakingEvidence(PlayerSpeakingStateChanged speakingEvent)
        {
            // In a group conversation the press mute gate owns character audio; barge-in restores what it ducked,
            // which would let a member be heard behind the gate.
            if (!speakingEvent.IsSpeaking || IsGroupConversationRoom)
                return;

            _clientLatencyMetricsCollector?.RecordBargeInMarker(
                BargeInMarker.Create(
                    BargeInMarkerStage.ServerSpeechStarted,
                    BargeInTrigger.ServerVoiceActivity));
            _bargeInCoordinator?.Commit(BargeInTrigger.ServerVoiceActivity);
        }

        private void HandleClientVoiceActivity(ClientVoiceActivityStateChanged stateChanged)
        {
            // Neither duck nor restore in a group conversation: the press mute gate owns character audio.
            if (IsGroupConversationRoom) return;

            switch (stateChanged.Stage)
            {
                case ClientVoiceActivityStage.Candidate:
                    _clientLatencyMetricsCollector?.RecordBargeInMarker(
                        BargeInMarker.Create(
                            BargeInMarkerStage.ClientSpeechCandidate,
                            BargeInTrigger.ClientVoiceActivity,
                            aecActive: stateChanged.IsAcousticEchoCancellationActive));

                    // A project that asked for echo cancellation waits until it is genuinely
                    // running before a candidate may duck. Until then the candidate is most
                    // likely the character's own residual echo, and ducking on it produces an
                    // audible duck-restore flutter over the first words. Projects without AEC
                    // keep the early duck; there the server owns the interruption anyway.
                    if (!CurrentResolvedTurnTakingOptions.EnableAcousticEchoCancellation ||
                        stateChanged.IsAcousticEchoCancellationActive)
                    {
                        _bargeInCoordinator?.Duck(BargeInTrigger.ClientVoiceActivity);
                    }

                    break;

                case ClientVoiceActivityStage.Confirmed:
                    _clientLatencyMetricsCollector?.RecordBargeInMarker(
                        BargeInMarker.Create(
                            BargeInMarkerStage.ClientSpeechConfirmed,
                            BargeInTrigger.ClientVoiceActivity,
                            aecActive: stateChanged.IsAcousticEchoCancellationActive));

                    // Only commit locally when the detector is consuming PCM from an AEC pipeline
                    // with a live rendered-audio reference. A configured preference alone does not
                    // prove that echo cancellation initialized successfully.
                    if (stateChanged.IsAcousticEchoCancellationActive)
                    {
                        SendInterruption(
                            BargeInTrigger.ClientVoiceActivity,
                            requireActivePlayback: true);
                    }

                    break;

                case ClientVoiceActivityStage.Cancelled:
                case ClientVoiceActivityStage.Ended:
                    _bargeInCoordinator?.CancelDuck();
                    break;
            }
        }

        private void HandleCharacterSpokenLineEvidence(CharacterSpokenLine line) =>
            PublishRecoveredCharacterReady(
                _characterLifecycleCoordinator?.TryRecoverCharacterReadyFromSpokenLine(line),
                "spoken-line");

        private void HandleLipSyncEvidence(LipSyncPackedDataReceived lipSyncEvent) =>
            PublishRecoveredCharacterReady(
                _characterLifecycleCoordinator?.TryRecoverCharacterReadyFromLipSync(lipSyncEvent),
                "lip-sync");

        private void PublishRecoveredCharacterReady(CharacterReady? recoveredReady, string source)
        {
            if (!recoveredReady.HasValue || _eventHub == null || _characterLifecycleCoordinator == null)
                return;

            CharacterReady readyEvent = recoveredReady.Value;
            // bot-ready may already have announced it; CharacterReady is raised once per character.
            if (!_characterLifecycleCoordinator.TryAnnounce(readyEvent, RtvHandler))
                return;

            ConvaiLogger.Info(
                $"Recovering missing CharacterReady from {source}: characterId={readyEvent.CharacterId}, participantId={readyEvent.ParticipantId}",
                LogCategory.SDK);
        }

        private void OnRemoteAudioPreferenceChanged(string characterId, bool enabled) =>
            RemoteAudioEnabledChanged?.Invoke(characterId, enabled);
    }
}
