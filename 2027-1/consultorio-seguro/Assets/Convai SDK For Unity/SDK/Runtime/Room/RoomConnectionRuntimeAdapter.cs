using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.Errors;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Actions;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Identity;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Transport;
using Convai.Shared.Actions;
using Unity.Profiling;
using UnityEngine;
using ILogger = Convai.Domain.Logging.ILogger;
using RtviSceneMetadata = Convai.Runtime.Protocol.Messages.SceneMetadata;

namespace Convai.Runtime.Room
{
    internal sealed partial class RoomConnectionRuntimeAdapter : IRoomConnectionRuntimeAdapter, IDisposable
    {
        private static readonly ProfilerMarker RecordSuccessMarker = new("Convai.RoomConnect.RecordSuccess");

        private const string GroupConversationRefused = "Group conversation refused.";

        // Characters warned of once that a multi-character connect does not send their initial dynamic info.
        private readonly HashSet<string> _undeliveredInitialDynamicInfoWarnings = new(StringComparer.Ordinal);

        private IAgentRegistry _agentRegistry;
        private readonly object _connectionStateLock = new();
        private ILogger _logger;
        private TaskCompletionSource<bool> _startCompletedTcs = new();
        private TaskCompletionSource<bool> _connectionStateTcs;
        private string _lastSuccessfulIdentityScope;
        private readonly Dictionary<string, string> _characterIdentityScopes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _characterSessionReferences = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _sessionIdentityScopes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _sessionCharacterReferences = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _savedSessionKeys = new(StringComparer.Ordinal);

        public event Action<SessionStateChanged> StateChanged;

        public SessionState CurrentState => _sessionStateMachine?.CurrentState ?? SessionState.Disconnected;
        public bool IsConnected => _controller?.IsConnectedToRoom ?? false;
        public string CurrentSessionId => _controller?.SessionID ?? string.Empty;
        public bool CanConnect => _host.CanConnect;
        public bool HasStarted { get; private set; }

        /// <summary>
        ///     The group conversation the last successful connect created, or null when it created none.
        ///     The room manager reads it while recording that success.
        /// </summary>
        internal GroupConversationConnectRequest ConnectedGroupConversation { get; set; }

        /// <summary>
        ///     The group conversation the connect in progress creates, or null. The room is live before that
        ///     connect records its success, and the room manager reports it as audio only from the start.
        /// </summary>
        internal GroupConversationConnectRequest ConnectingGroupConversation { get; set; }

        /// <summary>
        ///     The wait before the next connect attempt after a failed one, or null to stop; see
        ///     <see cref="RoomConnectRetry.NextDelay" />.
        /// </summary>
        internal Func<int, Exception, TimeSpan?> RetryDelay { get; set; } =
            (attempt, exception) => RoomConnectRetry.NextDelay(attempt, exception);

        public async Task<bool> WaitForStartCompletionAsync(CancellationToken ct)
        {
            _logger?.Info("Waiting for room manager startup to complete...");

            try
            {
                await ConvaiTimers.WithTimeout(_startCompletedTcs.Task,
                    TimeSpan.FromMilliseconds(Math.Max(500, (ReconnectPolicy?.StartWaitTimeoutMs ?? ReconnectPolicy.Default.StartWaitTimeoutMs) + 500)), ct);
            }
            catch (TimeoutException)
            {
                // Re-check after timeout in case SignalStartCompleted was called in the same moment
                if (!HasStarted)
                    _logger?.Error("ConnectAsync timed out waiting for startup.");
            }

            return HasStarted;
        }

        public bool PrepareConnection() => _host.PrepareConnection();

        public Task<bool> WaitForConnectionResolutionAsync(CancellationToken ct) =>
            ConvaiTimers.WithCancellation(GetOrCreateConnectionStateTcs().Task, ct);

        public async Task<RoomConnectionAttemptResult> ConnectAsync(
            RoomSessionConnectOptions invocationOptions,
            CancellationToken ct)
        {
            IAgentRegistry agentRegistry = _agentRegistry;
            ReconnectPolicy reconnectPolicy = _settings.ReconnectPolicy;
            SetReconnectPolicy(reconnectPolicy);

            ConnectionContext context = ConnectionContext;
            _host.ResetBargeIn();
            ConnectAttemptCount++;
            ReconnectCount = context.HasValidRoom ? ReconnectCount + 1 : 0;
            UpdateSessionState(SessionState.Connecting, null);

            bool topologyFreeJoin = invocationOptions?.JoinExistingMultiCharacterRoom == true;
            IConvaiCharacterAgent activeCharacter = _activeCharacter;
            if (activeCharacter == null && !topologyFreeJoin)
            {
                _logger?.Error("Cannot connect: no active character.");
                var failure = ConnectionFailure.Create(
                    SessionErrorCodes.ConnectionFailed,
                    "Cannot connect because no active character is available.",
                    SessionErrorStage.Configuration);
                ClearResolvedCredentials();
                RecordConnectionFailure(failure);
                return RoomConnectionAttemptResult.Fail(failure);
            }

            bool connectsWithSuppliedAuthToken = invocationOptions?.HasExplicitAuthToken == true;
            ConnectionFailure? credentialFailure;
            try
            {
                credentialFailure = await EnsureCredentialsAsync(invocationOptions, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                ClearResolvedCredentials();
                UpdateSessionState(SessionState.Disconnected, null);
                throw;
            }

            if (credentialFailure.HasValue)
            {
                _logger?.Error(credentialFailure.Value.Message);
                RecordConnectionFailure(credentialFailure.Value);
                return RoomConnectionAttemptResult.Fail(credentialFailure.Value);
            }

            IReadOnlyList<IConvaiCharacterAgent> groupMembers = null;
            try
            {
                string characterReference = topologyFreeJoin ? null : ResolveCharacterReference(activeCharacter);
                // Taken once: every attempt of this connect sends this identity, whatever the providers, the
                // player's name or the caller's dictionaries say by then.
                if (!ConnectionIdentity.TryCreate(
                        Normalize(invocationOptions?.EndUserId) ?? _endUserIdentityProvider?.GetEndUserId(),
                        invocationOptions?.EndUserMetadata ?? _endUserMetadataProvider?.GetEndUserMetadata(),
                        invocationOptions?.EndUserName,
                        _playerSession?.PlayerName,
                        out ConnectionIdentity identity,
                        out string identityError))
                {
                    var identityFailure = ConnectionFailure.Create(
                        SessionErrorCodes.ConnectionBadRequest,
                        $"Cannot connect. {identityError}",
                        SessionErrorStage.Configuration);
                    _logger?.Error(identityFailure.Message);
                    ClearResolvedCredentials();
                    RecordConnectionFailure(identityFailure);
                    return RoomConnectionAttemptResult.Fail(identityFailure);
                }

                // A supplied token belongs to a signed-in player, so that player must be named.
                if (connectsWithSuppliedAuthToken && (identity.EndUserId == null || !HasEndUserName(identity)))
                {
                    var identityFailure = ConnectionFailure.Create(
                        SessionErrorCodes.ConnectionBadRequest,
                        "Cannot connect. A connect with a supplied auth token needs a non-empty end-user ID and name.",
                        SessionErrorStage.Configuration);
                    _logger?.Error(identityFailure.Message);
                    ClearResolvedCredentials();
                    RecordConnectionFailure(identityFailure);
                    return RoomConnectionAttemptResult.Fail(identityFailure);
                }

                string frozenEndUserId = identity.EndUserId;
                string coreServerUrl = _settings.CoreServerUrl;
                string serviceScope = SessionResumeScope.CreateServiceScope(coreServerUrl,
                    _settings.ResumeEnvironment, _settings.ResumeDeveloperNamespace);
                string identityScope = SessionResumeScope.CreateIdentityScope(frozenEndUserId, serviceScope);
                string previousIdentityScope = context.ResumeIdentityScope ?? _lastSuccessfulIdentityScope;
                bool identityChanged = !string.IsNullOrEmpty(previousIdentityScope) &&
                                       !string.Equals(
                                           previousIdentityScope,
                                           identityScope,
                                           StringComparison.Ordinal);
                bool referenceChanged = !topologyFreeJoin &&
                                        HasCharacterReferenceChanged(activeCharacter, characterReference, context);
                bool characterChanged = !topologyFreeJoin &&
                                        IsRememberedForAnotherCharacter(context, activeCharacter);
                ConnectionContext scopedContext = identityChanged || referenceChanged || characterChanged
                    ? ConnectionContext.Empty
                    : context;
                string explicitCharacterSessionId = topologyFreeJoin ? null : ResolveCharacterSessionId(
                    activeCharacter,
                    invocationOptions?.CharacterSessionId,
                    identityScope,
                    frozenEndUserId,
                    referenceChanged,
                    context.CharacterSessionId,
                    characterReference,
                    context.ResumeIdentityScope);
                RoomJoinOptions joinOptions = ApplyInvocationJoinOverrides(
                    CreateJoinOptions(
                        scopedContext,
                        reconnectPolicy,
                        activeCharacter?.EnableSessionResume == true,
                        explicitCharacterSessionId),
                    invocationOptions,
                    out string sharedSessionKey);
                int? maxNumParticipants = joinOptions.MaxNumParticipants;
                bool joinsExistingMultiCharacterRoom = invocationOptions?.JoinExistingMultiCharacterRoom == true;
                string roomSessionId = null;
                if (joinsExistingMultiCharacterRoom)
                {
                    roomSessionId = Normalize(invocationOptions.RoomSessionId);
                    sharedSessionKey = Normalize(invocationOptions.SharedSessionKey);
                }
                IReadOnlyList<IConvaiCharacterAgent> roster = ApplyMultiCharacterTopology(
                    invocationOptions,
                    activeCharacter,
                    identityScope,
                    frozenEndUserId,
                    out List<RoomConnectionCharacterRequest> characterRoster);
                GroupConversationConnectRequest groupConversation =
                    ResolveGroupConversation(invocationOptions, roster, characterRoster);
                ConnectingGroupConversation = groupConversation;
                if (groupConversation != null)
                    groupMembers = roster;
                TurnTakingOptions turnTakingSourceOptions =
                    TurnTakingOptionsResolver.ResolveSourceOptions(
                        _settings.TurnTakingOptions,
                        invocationOptions);
                ResolvedTurnTakingOptions resolvedTurnTakingOptions =
                    TurnTakingOptionsResolver.ResolveFromSource(turnTakingSourceOptions);
                UserVadSettings resolvedUserVadSettings =
                    _settings.UserVadSettings?.Clone() ?? UserVadSettings.CreateDefault();
                RoomVisionInputConfig resolvedVisionInputConfig = _settings.VisionInputConfig;
                RoomRespondModesConfig resolvedRespondModes = _settings.RespondModes;
                LogUserVadSettings(resolvedUserVadSettings);
                PrepareSessionTurnTakingState(turnTakingSourceOptions, resolvedTurnTakingOptions);
                SetCurrentResolvedTurnTakingOptions(resolvedTurnTakingOptions);
                ConvaiActionConfig resolvedActionConfig = null;
                if (groupConversation == null)
                {
                    ReleaseGroupActionContexts(activeCharacter);
                    resolvedActionConfig = ApplyActionContext(activeCharacter, groupMember: false);
                }
                else
                {
                    EnsureGroupConversationInput(resolvedTurnTakingOptions);
                    // Each member sends its own config and the top-level one stays empty, because the
                    // service hands the top-level config to any member without one, and the active
                    // character's actions are not another member's. A member sent without a config, with
                    // no action source or one with no actions, falls back to the actions on its dashboard.
                    for (int i = 0; i < roster.Count; i++)
                    {
                        IConvaiCharacterAgent member = roster[i];
                        characterRoster[i].ActionConfig =
                            ApplyActionContext(member, groupMember: true)?.Clone();
                    }
                }
                RoomEmotionConfig emotionConfig = ResolveEmotionConfig(activeCharacter);
                if (invocationOptions?.MaxNumParticipants > 0)
                    maxNumParticipants = invocationOptions.MaxNumParticipants;
                if (!string.IsNullOrWhiteSpace(invocationOptions?.SharedSessionKey))
                    sharedSessionKey = invocationOptions.SharedSessionKey.Trim();
                resolvedActionConfig = resolvedActionConfig?.Clone();
                List<ConvaiActionObjectDefinition> sceneDescription = ResolveConnectSceneDescription(
                    activeCharacter, characterRoster != null || !(joinOptions.IsJoinRequest || joinsExistingMultiCharacterRoom),
                    sharedSessionKey, roster);
                // The contract's group room holds exactly one player and is audio only, so it
                // takes no dynamic vision either.
                if (groupConversation != null)
                {
                    maxNumParticipants = 1;
                    resolvedVisionInputConfig = null;
                }

                WarnUndeliveredInitialDynamicInfo(roster, activeCharacter, groupConversation);

                string connectionType = _settings.ConnectionType.ToApiString();
                if (groupConversation != null && connectionType != "audio")
                {
                    _logger?.Warning(
                        "Group conversation rooms are audio only; connecting with audio instead of video, without dynamic vision.");
                    connectionType = "audio";
                }

                string reconnectMode = (joinOptions.IsJoinRequest || joinsExistingMultiCharacterRoom) ? "rejoin" : "create";
                if (_logger?.IsEnabled(LogLevel.Info) == true)
                    _logger?.Info(
                    activeCharacter == null
                    ? $"Attempting topology-free {reconnectMode}."
                    : $"Attempting room {reconnectMode}.");

                var request = new RoomConnectRequest(
                    connectionType, coreServerUrl, activeCharacter?.CharacterId ?? string.Empty,
                    enableSessionResume: activeCharacter?.EnableSessionResume == true,
                    // The service copies top-level dynamic info to every member, so a group connect sends none;
                    // the room sends each member its own once the conversation starts.
                    dynamicInfoText: groupConversation == null ? activeCharacter?.InitialDynamicInfoText ?? string.Empty : string.Empty,
                    keepDynamicInfoInContext: groupConversation == null && activeCharacter?.InitialDynamicInfoKeepInContext == true,
                    joinOptions: joinOptions, identity: identity, turnTakingOptions: resolvedTurnTakingOptions,
                    userVadSettings: resolvedUserVadSettings, emotionConfig: emotionConfig,
                    characterReference: characterReference, resumeServiceScope: serviceScope,
                    sharedSessionKey: sharedSessionKey,
                    roomSessionId: roomSessionId,
                    joinExistingMultiCharacterRoom: joinsExistingMultiCharacterRoom, characterRoster: characterRoster,
                    maxNumParticipants: maxNumParticipants, actionConfig: resolvedActionConfig,
                    sceneDescription: sceneDescription, visionInputConfig: resolvedVisionInputConfig,
                    respondModes: resolvedRespondModes, groupConversation: groupConversation);
                RoomConnectionAttemptResult result = await ConnectWithRetryAsync(
                    request, explicitCharacterSessionId, identityScope, activeCharacter, invocationOptions,
                    agentRegistry, groupConversation, ct);
                if (!result.Succeeded)
                    ClearResolvedCredentials();

                return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // The caller gave up; nothing failed. Recording it as a failure used to leave the
                // session in Error, from which every later connect was refused. Whatever the
                // attempt had joined is closed instead, and the session goes back to Disconnected
                // for the next connect to start from.
                ClearConnectActionContexts(activeCharacter, groupMembers);
                _logger?.Info("Connection cancelled; closing what the attempt had opened.");
                await CloseCancelledAttemptAsync();
                throw;
            }
            catch (Exception ex)
            {
                ClearConnectActionContexts(activeCharacter, groupMembers);
                ClearResolvedCredentials();
                if (_logger?.IsEnabled(LogLevel.Error) == true)
                    _logger?.Error($"ConnectAsync failed ({ex.GetType().Name}).");
                // A group conversation refused before anything was sent is a scene setup fault, not a
                // transient one, so it keeps its code and is not worth retrying.
                bool groupRefused = ex is ConvaiOperationException { Code: SessionErrorCodes.ConnectionBadRequest } &&
                                    ex.Message.StartsWith(GroupConversationRefused, StringComparison.Ordinal);
                ConnectionFailure failure = ConnectionFailure.FromException(
                    ex,
                    groupRefused ? SessionErrorCodes.ConnectionBadRequest : SessionErrorCodes.ConnectionFailed,
                    ex.Message,
                    groupRefused ? SessionErrorStage.Configuration : SessionErrorStage.Runtime,
                    !groupRefused);
                RecordConnectionFailure(failure);
                return RoomConnectionAttemptResult.Fail(failure);
            }
            finally
            {
                ConnectingGroupConversation = null;
            }
        }

        /// <remarks>
        ///     A session still connecting, or one a failed attempt left in Error, was never
        ///     established, so it has nothing to be Disconnecting from: after its resources are released,
        ///     it goes straight to Disconnected, the one state both may move to. Going through
        ///     Disconnecting forced an invalid transition, with a warning, every time.
        /// </remarks>
        public async Task DisconnectAsync(CancellationToken ct)
        {
            try
            {
                await _disconnectRuntimeAdapter.DisconnectAsync(ct, IsEstablished(CurrentState));
            }
            finally
            {
                ClearResolvedCredentials();
            }
        }

        /// <summary>Whether a session in this state was ever established, so closing it passes through Disconnecting.</summary>
        internal static bool IsEstablished(SessionState state) =>
            state is not (SessionState.Connecting or SessionState.Error);

        /// <summary>
        ///     Closes whatever a cancelled attempt had opened. Never throws: the caller is already
        ///     unwinding with the cancellation, which is the outcome it asked for.
        /// </summary>
        private async Task CloseCancelledAttemptAsync()
        {
            try
            {
                await DisconnectAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Warning) == true)
                    _logger?.Warning($"A cancelled connection attempt could not be closed cleanly ({ex.GetType().Name}).");
            }
        }

        /// <summary>Closes a joined room whose first character never became ready. Never throws.</summary>
        private async Task CloseRoomAfterFailedReadinessAsync(IConvaiRoomController controller)
        {
            try
            {
                await controller.DisconnectFromRoomAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Warning) == true)
                    _logger?.Warning($"A room whose character never became ready could not be closed ({ex.GetType().Name}).");
            }
        }

        /// <summary>Deletes the session this adapter last saved for the character, so no connect resumes it.</summary>
        internal void ForgetSavedSession(string characterId)
        {
            if (string.IsNullOrEmpty(characterId) ||
                !_savedSessionKeys.TryGetValue(characterId, out string persistenceKey))
                return;

            _savedSessionKeys.Remove(characterId);
            _sessionPersistence?.ClearSession(persistenceKey);
        }

        internal void ClearResolvedCredentials()
        {
            try
            {
                _credentialProvider?.ClearResolvedCredential();
            }
            catch (Exception ex)
            {
                if (_logger?.IsEnabled(LogLevel.Warning) == true)
                    _logger?.Warning($"Failed to clear resolved credentials ({ex.GetType().Name}).");
            }
        }

        private static bool HasEndUserName(ConnectionIdentity identity) =>
            identity.Metadata != null &&
            identity.Metadata.TryGetValue(RoomSessionConnectOptions.EndUserNameMetadataKey, out object name) &&
            name is string text && !string.IsNullOrEmpty(text);

        private async Task<ConnectionFailure?> EnsureCredentialsAsync(
            RoomSessionConnectOptions invocationOptions,
            CancellationToken ct)
        {
            try
            {
                ICredentialProvider credentialProvider = _credentialProvider;

                string explicitAuthToken = invocationOptions?.ConsumeExplicitAuthToken();
                if (explicitAuthToken != null)
                {
                    if (explicitAuthToken.Length == 0)
                    {
                        return ConnectionFailure.Create(
                            SessionErrorCodes.ConnectionInvalidToken,
                            "A non-empty Convai auth token is required.",
                            SessionErrorStage.Configuration);
                    }

                    if (credentialProvider?.SupportsExplicitAuthToken != true)
                    {
                        return ConnectionFailure.Create(
                            SessionErrorCodes.ConfigAuthTokenModeRequired,
                            "Explicit auth-token connections require Auth Token mode in Convai Project Settings.",
                            SessionErrorStage.Configuration);
                    }

                    credentialProvider.SetAuthTokenForNextConnection(explicitAuthToken);
                }

                if (credentialProvider == null)
                    return null;

                CredentialResolution resolution = await credentialProvider.EnsureCredentialsAsync(ct);
                ct.ThrowIfCancellationRequested();

                return resolution.Succeeded
                    ? null
                    : RoomInitializationFailureSupport.FromAuthTokenFetchFailure(resolution.ErrorMessage);
            }
            catch (Exception ex) when (ct.IsCancellationRequested)
            {
                throw ex as OperationCanceledException ??
                      new OperationCanceledException(
                          "Auth token resolution was cancelled.",
                          ex,
                          ct);
            }
            catch (Exception ex)
            {
                return RoomInitializationFailureSupport.FromAuthTokenFetchFailure(
                    $"Auth token provider failed ({ex.GetType().Name}).",
                    ex);
            }
        }

        /// <returns>The roster in wire order, active character first; null when this connect has none.</returns>
        private IReadOnlyList<IConvaiCharacterAgent> ApplyMultiCharacterTopology(
            RoomSessionConnectOptions invocationOptions,
            IConvaiCharacterAgent activeCharacter,
            string identityScope,
            string endUserId,
            out List<RoomConnectionCharacterRequest> roster)
        {
            roster = null;
            if (invocationOptions?.JoinExistingMultiCharacterRoom == true) return null;

            IReadOnlyList<IConvaiCharacterAgent> characters = _characters;
            if (characters == null || characters.Count <= 1) return null;
            if (characters.Count > MultiCharacterRoomLimits.MaxCharacters)
                throw new ConvaiOperationException(
                    SessionErrorCodes.ConnectionBadRequest,
                    MultiCharacterRoomLimits.DescribeOverflow(characters.Count));

            var ordered = new List<IConvaiCharacterAgent>(characters.Count) { activeCharacter };
            for (int i = 0; i < characters.Count; i++)
            {
                IConvaiCharacterAgent character = characters[i];
                if (character != null && !ContainsReference(ordered, character))
                    ordered.Add(character);
            }

            if (ordered.Count != characters.Count)
                throw new ConvaiOperationException(
                    SessionErrorCodes.ConnectionBadRequest,
                    "Multi-character roster contains null or duplicate character references.");

            // Refused rather than sent. This layer used to pass a duplicated Character ID straight
            // through to the service, and what came back was a room that answered two characters
            // through one of them.
            if (MultiCharacterRosterIdentity.TryFindDuplicate(
                    ordered,
                    out IConvaiCharacterAgent existingCharacter,
                    out IConvaiCharacterAgent duplicateCharacter))
                throw new ConvaiOperationException(
                    SessionErrorCodes.ConnectionBadRequest,
                    MultiCharacterRosterIdentity.DescribeDuplicate(existingCharacter, duplicateCharacter));

            roster = new List<RoomConnectionCharacterRequest>(ordered.Count);
            var sessionIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (IConvaiCharacterAgent character in ordered)
            {
                if (string.IsNullOrWhiteSpace(character.CharacterId))
                    throw new ConvaiOperationException(
                        SessionErrorCodes.ConfigCharacterIdMissing,
                        "Every character in a multi-character room requires a Character ID.");

                EnsureUnversionedRosterCharacter(character);

                string characterSessionId = ResolveCharacterSessionId(
                    character,
                    ReferenceEquals(character, activeCharacter)
                        ? invocationOptions?.CharacterSessionId
                        : FindRosterCharacterSessionId(invocationOptions, character.CharacterId),
                    identityScope,
                    endUserId,
                    characterReference: ResolveCharacterReference(character));
                if (!string.IsNullOrWhiteSpace(characterSessionId) && !sessionIds.Add(characterSessionId))
                    throw new ConvaiOperationException(
                        SessionErrorCodes.ConnectionBadRequest,
                        "Character session IDs must be unique within a multi-character roster.");

                roster.Add(new RoomConnectionCharacterRequest
                {
                    CharacterId = character.CharacterId,
                    CharacterSessionId = characterSessionId
                });
            }

            return ordered;
        }

        /// <summary>
        ///     The group conversation this connect creates: the scene source's request for this roster, or
        ///     null when the scene has no source or the source declines. A scene that asks for one this
        ///     room cannot hold is refused here, naming the field at fault, before anything is sent.
        ///     Copies each member's aliases into its roster entry.
        /// </summary>
        private GroupConversationConnectRequest ResolveGroupConversation(
            RoomSessionConnectOptions invocationOptions,
            IReadOnlyList<IConvaiCharacterAgent> roster,
            IReadOnlyList<RoomConnectionCharacterRequest> characters)
        {
            IGroupConversationConnectSource source = GroupConversationSource;
            // A destroyed component compares equal to null only through UnityEngine.Object.
            if (source == null || source is UnityEngine.Object unitySource && unitySource == null) return null;

            if (invocationOptions?.JoinExistingMultiCharacterRoom == true)
                throw GroupConversationBadRequest(
                    "mode: a group conversation creates its own room and cannot join an existing one.");

            int characterCount = roster?.Count ?? _characters?.Count ?? 0;
            if (roster == null || characterCount < GroupConversationLimits.MinCharacters ||
                characterCount > GroupConversationLimits.MaxCharacters)
                throw GroupConversationBadRequest(
                    $"characters: a group conversation needs {GroupConversationLimits.MinCharacters} to " +
                    $"{GroupConversationLimits.MaxCharacters} characters in the room; this one has {characterCount}.");

            var members = new List<ConvaiCharacter>(roster.Count);
            for (int i = 0; i < roster.Count; i++)
                members.Add(AsConvaiCharacter(roster[i]) ?? throw GroupConversationBadRequest(
                    $"characters[{i}]: every group conversation member must be a Convai Character."));

            GroupConversationConnectRequest request = source.BuildConnectRequest(members, out string error);
            if (request == null)
            {
                if (string.IsNullOrWhiteSpace(error)) return null;
                throw GroupConversationBadRequest(error);
            }

            var characterIds = new string[characters.Count];
            for (int i = 0; i < characters.Count; i++) characterIds[i] = characters[i].CharacterId;
            List<string> problems = GroupConversationRequestValidator.Validate(request, characterIds);
            if (problems.Count > 0) throw GroupConversationBadRequest(problems[0]);

            // Sent as checked: the roster's ids go out trimmed, and the service matches them exactly.
            if (request.Scene.Topics != null)
                foreach (GroupConversationTopic topic in request.Scene.Topics)
                    topic.StarterCharacterId = Normalize(topic.StarterCharacterId);

            for (int i = 0; i < members.Count; i++)
                characters[i].Aliases =
                    ResolveGroupAliases(source.GetAliases(members[i]), i, members[i]);

            return request;
        }

        /// <summary>
        ///     A multi-character connect carries one initial dynamic info, the active character's, and the service
        ///     gives it to every character, so another character's own is never sent. Warned of once per character.
        ///     A group conversation sends each member its own instead.
        /// </summary>
        private void WarnUndeliveredInitialDynamicInfo(IReadOnlyList<IConvaiCharacterAgent> roster,
            IConvaiCharacterAgent activeCharacter, GroupConversationConnectRequest groupConversation)
        {
            if (groupConversation != null || roster == null || roster.Count < 2) return;

            foreach (IConvaiCharacterAgent member in roster)
            {
                if (member == null || ReferenceEquals(member, activeCharacter) ||
                    string.IsNullOrWhiteSpace(member.InitialDynamicInfoText) ||
                    !_undeliveredInitialDynamicInfoWarnings.Add(member.CharacterId ?? string.Empty)) continue;

                _logger?.Warning(
                    $"'{member.CharacterName}': its Initial Dynamic Info is not sent in a multi-character room. Only " +
                    "the active character's is sent, and every character in the room receives it.");
            }
        }

        /// <returns>The trimmed, non-blank aliases, or null when there are none.</returns>
        private static List<string> ResolveGroupAliases(
            IReadOnlyList<string> aliases,
            int index,
            ConvaiCharacter member)
        {
            if (aliases == null || aliases.Count == 0) return null;

            var resolved = new List<string>(aliases.Count);
            foreach (string alias in aliases)
                if (Normalize(alias) is { } trimmed) resolved.Add(trimmed);

            string problem = GroupConversationRequestValidator.DescribeInvalidAliases(
                $"characters[{index}].aliases ({member.CharacterName})", resolved);
            if (problem != null) throw GroupConversationBadRequest(problem);
            return resolved.Count == 0 ? null : resolved;
        }

        /// <summary>
        ///     A group conversation hears the player through push-to-talk only: the service matches each
        ///     transcript to a press by its release id. Runs once this connect's turn-taking options are current.
        /// </summary>
        private void EnsureGroupConversationInput(ResolvedTurnTakingOptions options)
        {
            if (options?.Mode != ConversationInputMode.PushToTalk)
                throw GroupConversationBadRequest(
                    $"conversation input mode: a group conversation needs Push To Talk; this room uses {options?.Mode}.");
        }

        private static ConvaiOperationException GroupConversationBadRequest(string detail) =>
            new(SessionErrorCodes.ConnectionBadRequest, $"{GroupConversationRefused} {detail}");

        private static string ResolveCharacterReference(IConvaiCharacterAgent character) =>
            character is ICharacterVersionSource versionSource ? versionSource.CharacterReference : null;

        internal static void EnsureUnversionedRosterCharacter(IConvaiCharacterAgent character)
        {
            string reference = ResolveCharacterReference(character);
            if (reference != null && !SessionResumeScope.CharacterReferencesMatch(reference, character.CharacterId))
                throw new ConvaiOperationException(
                    SessionErrorCodes.ConnectionBadRequest,
                    "Pinned character versions require a single-character connection. " +
                    "Use Live for multi-character rosters, which accept only bare Character IDs.");
        }

        private bool HasCharacterReferenceChanged(
            IConvaiCharacterAgent character,
            string characterReference,
            ConnectionContext context)
        {
            if (character == null) return false;

            if (_characterSessionReferences.TryGetValue(character.CharacterId, out string previousReference) &&
                !SessionResumeScope.CharacterReferencesMatch(previousReference, characterReference))
                return true;

            // Retain provenance when the adapter is recreated with an existing connection context.
            return (context.HasValidRoom || context.CanResumeSession) &&
                   (characterReference != null || context.CharacterReference != null) &&
                   !SessionResumeScope.CharacterReferencesMatch(context.CharacterReference, characterReference);
        }

        /// <summary>
        ///     Whether the remembered room and character session were made for a different character
        ///     than the one connecting now.
        /// </summary>
        /// <remarks>
        ///     The version reference check above catches this for agents that report a selection. An
        ///     agent that reports none, and whose Character ID is changed between sessions, would
        ///     otherwise rejoin the previous character's room -- where that character's agent may
        ///     still be answering -- and resume its conversation.
        /// </remarks>
        private static bool IsRememberedForAnotherCharacter(
            ConnectionContext context,
            IConvaiCharacterAgent character) =>
            character != null &&
            !string.IsNullOrEmpty(context.CharacterId) &&
            (context.HasValidRoom || context.CanResumeSession) &&
            !SessionResumeScope.CharacterReferencesMatch(context.CharacterId, character.CharacterId);

        private static bool ContainsReference(
            IReadOnlyList<IConvaiCharacterAgent> characters,
            IConvaiCharacterAgent candidate)
        {
            for (int i = 0; i < characters.Count; i++)
                if (ReferenceEquals(characters[i], candidate))
                    return true;
            return false;
        }

        private static string Normalize(string value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        public void SignalStartCompleted()
        {
            HasStarted = true;
            _startCompletedTcs.TrySetResult(true);
        }

        public void SignalConnectionStateWaiters(SessionState newState)
        {
            lock (_connectionStateLock)
            {
                if (_connectionStateTcs == null || _connectionStateTcs.Task.IsCompleted)
                    return;

                switch (newState)
                {
                    case SessionState.Connected:
                        _connectionStateTcs.TrySetResult(true);
                        break;
                    case SessionState.Error:
                    case SessionState.Disconnected:
                        _connectionStateTcs.TrySetResult(false);
                        break;
                }
            }
        }

        private TaskCompletionSource<bool> GetOrCreateConnectionStateTcs()
        {
            lock (_connectionStateLock)
            {
                if (_connectionStateTcs == null || _connectionStateTcs.Task.IsCompleted)
                {
                    // Scheduled, not inline: this signal is completed inside _connectionStateLock,
                    // and a plain source would run the rest of connecting — everything awaiting
                    // WaitForConnectionResolutionAsync — inside that lock, on the thread that
                    // reported the state, with every other caller of the wait queued behind it.
                    _connectionStateTcs =
                        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                return _connectionStateTcs;
            }
        }

        private RoomJoinOptions CreateJoinOptions(
            ConnectionContext connectionContext,
            ReconnectPolicy reconnectPolicy,
            bool enableSessionResume,
            string explicitCharacterSessionId)
        {
            reconnectPolicy ??= ReconnectPolicy.Default;

            ResumePolicy effectiveResumePolicy = enableSessionResume
                ? reconnectPolicy.ResumePolicy
                : ResumePolicy.AlwaysFresh;

            RoomJoinOptions joinOptions = RoomJoinOptions.FromContext(connectionContext, reconnectPolicy);
            if (effectiveResumePolicy == ResumePolicy.AlwaysFresh)
                return joinOptions.IsJoinRequest
                    ? new RoomJoinOptions(joinOptions.RoomName, null, joinOptions.SpawnAgent,
                        joinOptions.MaxNumParticipants)
                    : RoomJoinOptions.CreateNew(null, joinOptions.MaxNumParticipants);

            if (enableSessionResume && !string.IsNullOrEmpty(explicitCharacterSessionId))
                return WithCharacterSessionId(joinOptions, explicitCharacterSessionId);

            return joinOptions;
        }

        private async Task<RoomConnectionAttemptResult> ConnectWithRetryAsync(
            RoomConnectRequest request,
            string explicitCharacterSessionId,
            string identityScope,
            IConvaiCharacterAgent activeCharacter,
            RoomSessionConnectOptions invocationOptions,
            IAgentRegistry agentRegistry,
            GroupConversationConnectRequest groupConversation,
            CancellationToken cancellationToken)
        {
            string characterId = request.CharacterId;
            bool enableSessionResume = request.EnableSessionResume;
            string sessionId = request?.CharacterSessionId;
            string persistenceKey = SessionResumeScope.CreatePersistenceKey(
                characterId,
                request?.EndUserId,
                request?.ResumeServiceScope,
                request);
            bool allowStoredSessionFallback = enableSessionResume && explicitCharacterSessionId == null;
            bool loadedStoredSession = false;
            if (string.IsNullOrEmpty(sessionId) && allowStoredSessionFallback)
            {
                sessionId = _sessionPersistence?.LoadSession(persistenceKey);
                loadedStoredSession = !string.IsNullOrEmpty(sessionId);
            }

            RoomConnectRequest currentRequest = request.WithStoredSessionId(sessionId);
            bool retriedWithoutSdkResumeIds = false;

            ConnectionFailure lastFailure = default;

            Task<RoomConnectionAttemptResult> InitializeRoomAsync(IConvaiRoomController roomController, CancellationToken token)
            {
                _host.JoinAttemptStarting(currentRequest);
                return roomController.InitializeAsync(currentRequest, token);
            }

            try
            {
                return await ConvaiTimers.RetryAsync(async (attempt, ct) =>
                {
                    string mode = currentRequest?.IsJoinRequest == true ? "join" : "create";
                    if (_logger?.IsEnabled(LogLevel.Info) == true)
                        _logger?.Info(
                        $"Room connection attempt {attempt + 1} (mode={mode}).");

                    IConvaiRoomController controller = _controller;
                    if (controller == null)
                    {
                        lastFailure = ConnectionFailure.Create(
                            SessionErrorCodes.ConnectionFailed,
                            "Room controller is not initialized.",
                            SessionErrorStage.Configuration);
                        throw lastFailure.ToException();
                    }

                    RoomConnectionAttemptResult attemptResult = await InitializeRoomAsync(controller, ct);

                    // The service refuses a resume id it will not resume with 403 or 404. When the SDK
                    // supplied that id itself, the connect goes again once, at once, with a new session.
                    // An id the app supplied is the conversation it asked for, so that failure stands.
                    if (!attemptResult.Succeeded && !retriedWithoutSdkResumeIds &&
                        attemptResult.Failure.HttpStatusCode is 403 or 404 &&
                        TryRemoveSdkResumeIds(
                            currentRequest,
                            currentRequest.StoredSessionId,
                            characterId,
                            invocationOptions,
                            out RoomConnectRequest withoutSdkResumeIds))
                    {
                        retriedWithoutSdkResumeIds = true;
                        _logger?.Info("The service refused the session to resume; connecting with a new session.");
                        currentRequest = withoutSdkResumeIds;
                        attemptResult = await InitializeRoomAsync(controller, ct);
                        if (attemptResult.Succeeded && loadedStoredSession)
                            _sessionPersistence?.ClearSession(persistenceKey);
                    }

                    if (attemptResult.Succeeded)
                    {
                        if (agentRegistry is IMultiCharacterSessionRegistry multiCharacterRegistry &&
                            multiCharacterRegistry.CurrentMultiCharacterSession is { } multiCharacterSession)
                        {
                            if (currentRequest?.IsMultiCharacterJoin == true)
                                UpdateSessionState(SessionState.Connected, null);
                            else
                            {
                                try
                                {
                                    await WaitForInitialCharacterAsync(
                                        multiCharacterSession,
                                        activeCharacter,
                                        ct);
                                }
                                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                                {
                                    throw;
                                }
                                catch (Exception readinessException)
                                {
                                    // The room was joined for a character that will not answer. Close it
                                    // now rather than leave it open until the next connect clears the
                                    // failed session; the session itself still reports the failure.
                                    await CloseRoomAfterFailedReadinessAsync(controller);
                                    lastFailure = ConnectionFailure.Create(
                                        SessionErrorCodes.ConnectionFailed,
                                        readinessException.Message,
                                        SessionErrorStage.Runtime);
                                    RecordConnectionFailure(lastFailure);
                                    return RoomConnectionAttemptResult.Fail(lastFailure);
                                }
                            }
                        }

                        string successfulPersistenceKey = SessionResumeScope.CreatePersistenceKey(
                            characterId,
                            currentRequest?.EndUserId,
                            currentRequest?.ResumeServiceScope,
                            currentRequest);
                        PersistSession(
                            characterId,
                            successfulPersistenceKey,
                            identityScope,
                            currentRequest?.CharacterReference,
                            enableSessionResume);
                        ApplyCurrentCharacterSessionId(activeCharacter, controller.CharacterSessionID);
                        ConnectedGroupConversation = groupConversation;
                        if (_logger?.IsEnabled(LogLevel.Info) == true)
                            _logger?.Info(
                            $"Room connection succeeded (mode={mode}).");
                        // Records the session, resets connection-scoped state and requests the automatic microphone
                        // start; subscribers to what it records run inside this marker.
                        using (RecordSuccessMarker.Auto())
                            RecordConnectionSuccess(new ConnectionContext(
                                controller.RoomName,
                                controller.CharacterSessionID,
                                controller.SessionID,
                                characterId,
                                DateTime.UtcNow,
                                null,
                                currentRequest?.CharacterReference,
                                identityScope));
                        return RoomConnectionAttemptResult.Success();
                    }

                    lastFailure = attemptResult.Failure;

                    // A group create inside the rejoin window still reads as a join, but it is sent as a
                    // create already; rebuilding it as a plain create would drop the roster and the group.
                    if (currentRequest?.IsJoinRequest == true &&
                        currentRequest.IsMultiCharacterJoin == false &&
                        currentRequest.GroupConversation == null &&
                        attempt == 0)
                    {
                        _logger?.Info(
                            "Room join failed; falling back to create mode.");
                        // A join omits scene metadata. Creating the replacement agent must supply it.
                        currentRequest = currentRequest.AsCreate(currentRequest.StoredSessionId,
                            ResolveConnectSceneDescription(activeCharacter, true, request.SharedSessionKey, null));
                    }

                    currentRequest = currentRequest.WithStoredSessionId(null);
                    throw lastFailure.ToException();
                }, RetryDelay, cancellationToken);
            }
            catch (ConvaiOperationException)
            {
                _logger?.Error(
                    "Room connection failed after retry exhaustion.");
                if (string.IsNullOrWhiteSpace(lastFailure.Code))
                {
                    lastFailure = ConnectionFailure.Create(
                        SessionErrorCodes.ConnectionFailed,
                        "Failed to connect to Convai room.",
                        SessionErrorStage.Runtime,
                        true);
                }

                RecordConnectionFailure(lastFailure);
                return RoomConnectionAttemptResult.Fail(lastFailure);
            }
        }

        internal static async Task WaitForInitialCharacterAsync(
            MultiCharacterRoomSession session,
            IConvaiCharacterAgent activeCharacter,
            CancellationToken cancellationToken)
        {
            float timeoutSeconds = activeCharacter is ConvaiCharacter character
                ? character.CharacterReadyTimeoutSeconds
                : 30f;
            using var waitCts = ConvaiTimers.CreateLinkedTimeoutSource(
                TimeSpan.FromSeconds(Math.Max(1f, timeoutSeconds)),
                cancellationToken);
            try
            {
                await session.WaitUntilReadyAsync(waitCts.Token);
            }
            catch (OperationCanceledException) when (waitCts.IsCancellationRequested &&
                                                     !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Timed out waiting for initial character '{session.InitialCharacter?.CharacterId}' to become ready.");
            }
        }

        private static string FindRosterCharacterSessionId(
            RoomSessionConnectOptions invocationOptions,
            string characterId) =>
            invocationOptions?.RosterCharacterSessionIds != null &&
            invocationOptions.RosterCharacterSessionIds.TryGetValue(characterId, out string characterSessionId)
                ? characterSessionId
                : null;

        /// <summary>
        ///     The request without the resume ids the SDK supplied itself: the stored id and the runtime ids
        ///     held on the characters. Ids the app passed in <see cref="RoomSessionConnectOptions" /> stay.
        ///     False when the request sent none of the SDK's.
        /// </summary>
        private static bool TryRemoveSdkResumeIds(
            RoomConnectRequest joinOptions,
            string sessionId,
            string activeCharacterId,
            RoomSessionConnectOptions invocationOptions,
            out RoomConnectRequest withoutSdkResumeIds)
        {
            withoutSdkResumeIds = null;
            if (joinOptions == null || joinOptions.IsMultiCharacterJoin)
                return false;

            if (!joinOptions.IsMultiCharacterCreate)
            {
                // A join that fell back to a create carries the id on the options, not in sessionId.
                if ((string.IsNullOrEmpty(sessionId) && string.IsNullOrEmpty(joinOptions.CharacterSessionId)) ||
                    Normalize(invocationOptions?.CharacterSessionId) != null)
                    return false;

                withoutSdkResumeIds = joinOptions.WithResumeIds(null, null);
                return true;
            }

            bool removed = false;
            IReadOnlyList<RoomConnectionCharacterRequest> characters = joinOptions.CharacterRoster;
            var roster = new List<RoomConnectionCharacterRequest>(characters.Count);
            foreach (RoomConnectionCharacterRequest member in characters)
            {
                // The old serializer trimmed its shared roster before an HTTP refusal reached this check.
                // Compare the same wire identity without letting serialization mutate the frozen request.
                string wireCharacterId = Normalize(member.CharacterId) ?? string.Empty;
                string suppliedSessionId = string.Equals(wireCharacterId, activeCharacterId, StringComparison.Ordinal)
                    ? invocationOptions?.CharacterSessionId
                    : FindRosterCharacterSessionId(invocationOptions, wireCharacterId);
                if (string.IsNullOrEmpty(Normalize(member.CharacterSessionId)) || Normalize(suppliedSessionId) != null)
                {
                    roster.Add(member);
                    continue;
                }

                removed = true;
                roster.Add(new RoomConnectionCharacterRequest
                {
                    CharacterId = member.CharacterId,
                    ActionConfig = member.ActionConfig,
                    Aliases = member.Aliases
                });
            }

            if (removed)
                withoutSdkResumeIds = joinOptions.WithResumeIds(joinOptions.CharacterSessionId, roster);
            return removed;
        }

        /// <param name="suppliedSessionId">
        ///     The id the app passed in <see cref="RoomSessionConnectOptions" />. Without one, the id held on the
        ///     <see cref="ConvaiCharacter" /> at runtime is used, which only the SDK writes.
        /// </param>
        private string ResolveCharacterSessionId(
            IConvaiCharacterAgent activeCharacter,
            string suppliedSessionId,
            string identityScope,
            string endUserId,
            bool referenceChanged = false,
            string previousContextSessionId = null,
            string characterReference = null,
            string previousContextIdentityScope = null)
        {
            string explicitInvocationSessionId = Normalize(suppliedSessionId);
            if (explicitInvocationSessionId != null &&
                ((_sessionIdentityScopes.TryGetValue(explicitInvocationSessionId, out string knownIdentity) &&
                  !string.Equals(knownIdentity, identityScope, StringComparison.Ordinal)) ||
                 (explicitInvocationSessionId == previousContextSessionId && previousContextIdentityScope != null &&
                  !string.Equals(previousContextIdentityScope, identityScope, StringComparison.Ordinal))))
                throw DifferentIdentitySession();
            if (explicitInvocationSessionId != null &&
                _sessionCharacterReferences.TryGetValue(explicitInvocationSessionId, out string explicitReference) &&
                !SessionResumeScope.CharacterReferencesMatch(explicitReference, characterReference))
                throw DifferentCharacterVersionSession();

            if (referenceChanged)
            {
                string previousComponentSessionId = (activeCharacter as ConvaiCharacter)?.CharacterSessionId;
                ApplyCurrentCharacterSessionId(activeCharacter, null);
                if (explicitInvocationSessionId != null &&
                    (string.Equals(explicitInvocationSessionId, previousContextSessionId, StringComparison.Ordinal) ||
                     string.Equals(explicitInvocationSessionId, previousComponentSessionId, StringComparison.Ordinal)))
                    throw DifferentCharacterVersionSession();

                // An explicitly supplied session with unknown provenance remains backend-validated.
                return explicitInvocationSessionId;
            }
            if (explicitInvocationSessionId != null)
                return explicitInvocationSessionId;

            if (activeCharacter is not ConvaiCharacter character)
                return null;

            if (!character.EnableSessionResume)
                return null;

            if (_sessionCharacterReferences.TryGetValue(character.CharacterSessionId, out string componentReference) &&
                !SessionResumeScope.CharacterReferencesMatch(componentReference, characterReference))
            {
                character.ClearCurrentCharacterSessionId();
                return null;
            }

            if (_sessionIdentityScopes.TryGetValue(character.CharacterSessionId ?? string.Empty, out string componentIdentity) &&
                !string.Equals(componentIdentity, identityScope, StringComparison.Ordinal))
            {
                character.ClearCurrentCharacterSessionId();
                return null;
            }
            if (string.IsNullOrWhiteSpace(endUserId))
                return character.CharacterSessionId;

            return _characterIdentityScopes.TryGetValue(character.CharacterId, out string knownScope) &&
                   string.Equals(knownScope, identityScope, StringComparison.Ordinal)
                ? character.CharacterSessionId
                : null;
        }

        private static ConvaiOperationException DifferentIdentitySession() =>
            new(SessionErrorCodes.ConnectionBadRequest,
                "This character session belongs to a different identity or API scope. " +
                "Omit CharacterSessionId to start or resume a session in the current scope.");

        private static ConvaiOperationException DifferentCharacterVersionSession() =>
            new(SessionErrorCodes.ConnectionBadRequest,
                "This character session belongs to a different character version selection. " +
                "Omit CharacterSessionId to start or resume a session for the selected version.");

        private static RoomJoinOptions WithCharacterSessionId(
            RoomJoinOptions joinOptions,
            string characterSessionId)
        {
            if (joinOptions == null || !joinOptions.IsJoinRequest)
                return new RoomJoinOptions(null, characterSessionId, maxNumParticipants: joinOptions?.MaxNumParticipants);

            return new RoomJoinOptions(
                joinOptions.RoomName,
                characterSessionId,
                joinOptions.SpawnAgent,
                joinOptions.MaxNumParticipants,
                joinOptions.CharacterId);
        }

        private static RoomJoinOptions ApplyInvocationJoinOverrides(
            RoomJoinOptions joinOptions,
            RoomSessionConnectOptions invocationOptions,
            out string sharedSessionKey)
        {
            sharedSessionKey = null;
            if (invocationOptions == null)
                return joinOptions;

            int? maxNumParticipants = invocationOptions.MaxNumParticipants > 0
                ? invocationOptions.MaxNumParticipants
                : null;
            sharedSessionKey = string.IsNullOrWhiteSpace(invocationOptions.SharedSessionKey)
                ? null
                : invocationOptions.SharedSessionKey.Trim();

            if (!maxNumParticipants.HasValue && string.IsNullOrEmpty(sharedSessionKey))
                return joinOptions;

            return WithMaxNumParticipants(joinOptions, maxNumParticipants);
        }

        private static RoomJoinOptions WithMaxNumParticipants(
            RoomJoinOptions joinOptions,
            int? maxNumParticipants)
        {
            if (!maxNumParticipants.HasValue)
                return joinOptions;

            if (joinOptions == null || !joinOptions.IsJoinRequest)
                return new RoomJoinOptions(null, joinOptions?.CharacterSessionId, maxNumParticipants: maxNumParticipants);

            return new RoomJoinOptions(
                joinOptions.RoomName,
                joinOptions.CharacterSessionId,
                joinOptions.SpawnAgent,
                maxNumParticipants,
                joinOptions.CharacterId);
        }

        private RoomEmotionConfig ResolveEmotionConfig(IConvaiCharacterAgent activeCharacter)
        {
            if (activeCharacter == null) return null;
            RoomEmotionConfig emotionConfig = MapEmotionConfig(activeCharacter.EmotionDetectionMode);
            if (emotionConfig != null)
                {
                    if (_logger?.IsEnabled(LogLevel.Debug) == true)
                        _logger?.Debug(
                        $"Emotion detection '{emotionConfig.Provider}' requested (client-controlled).");
                }
            else
                _logger?.Debug(
                    "Emotion detection disabled (no enabled emotion controller, or mode Off).");

            return emotionConfig;
        }

        /// <summary>
        ///     The <c>emotion_config</c> sent on connect for <paramref name="mode" />, or <c>null</c>
        ///     when detection is off and none is sent.
        /// </summary>
        internal static RoomEmotionConfig MapEmotionConfig(EmotionDetectionMode mode)
        {
            return mode switch
            {
                EmotionDetectionMode.Accurate => RoomEmotionConfig.Create("llm"),
                EmotionDetectionMode.Responsive => RoomEmotionConfig.Create("nrclex"),
                _ => null
            };
        }

        private static void ApplyCurrentCharacterSessionId(
            IConvaiCharacterAgent activeCharacter,
            string characterSessionId)
        {
            if (activeCharacter is ConvaiCharacter character)
                character.SetCurrentCharacterSessionId(characterSessionId);
        }

        /// <summary>
        ///     Resolves the wire-shaped <c>action_config</c> sent at connect. Disabled actions
        ///     (authored <see cref="ConvaiActionDefinition.Enabled" /> off, or a
        ///     <see cref="ConvaiCharacterActions.SetActionAvailable" /> override) are excluded here,
        ///     so the backend never offers them.
        /// </summary>
        private static ConvaiActionConfig ResolveActionConfig(IConvaiCharacterAgent activeCharacter)
        {
            if (activeCharacter is not Component component)
                return null;

            ConvaiActionConfigSource source = component.GetComponent<ConvaiActionConfigSource>();
            return source?.BuildActionConfig((activeCharacter as ConvaiCharacter)?.Actions);
        }

        /// <summary>
        ///     Resolves the session config stored on the character for local resolution and
        ///     mid-session wire snapshots. Unlike the connect payload
        ///     (<see cref="ResolveActionConfig" />) it keeps disabled actions: the dispatcher must
        ///     still identify a stale command for a disabled action (reported as unhandled, not
        ///     unmatched), and a mid-session <c>SetActionAvailable(name, true)</c> must be able to
        ///     restore the action's rendered string in the next re-sync snapshot.
        /// </summary>
        private static ConvaiActionConfig ResolveSessionActionConfig(
            IConvaiCharacterAgent activeCharacter,
            ConvaiActionConfig wireActionConfig)
        {
            if (wireActionConfig == null || activeCharacter is not Component component)
                return wireActionConfig;

            ConvaiActionConfigSource source = component.GetComponent<ConvaiActionConfigSource>();
            return source != null ? source.BuildRuntimeResolutionConfig() : wireActionConfig;
        }

        private static IReadOnlyList<ConvaiActionDefinition> ResolveActionDefinitionCatalog(
            IConvaiCharacterAgent activeCharacter)
        {
            if (activeCharacter is not Component component)
                return null;

            ConvaiActionConfigSource source = component.GetComponent<ConvaiActionConfigSource>();

            // Deliberately unnarrowed: the catalog keeps disabled definitions so a stale backend
            // command for a disabled action is still classified (reported as unhandled rather than
            // vanishing as unmatched) and a mid-session re-enable can restore it. The
            // session narrows it to the actions in the wire config.
            return source?.GetEffectiveDefinitions(requireExecutable: true);
        }

        private void LogUserVadSettings(UserVadSettings resolvedUserVadSettings)
        {
            if (resolvedUserVadSettings == null || resolvedUserVadSettings.UseServerDefault)
            {
                _logger?.Debug(
                    "Using server default vad_params (field omitted from connect payload).");
                return;
            }

            if (_logger?.IsEnabled(LogLevel.Info) == true)
                _logger?.Info(
                "Sending custom vad_params: " +
                $"confidence={resolvedUserVadSettings.Confidence}, " +
                $"start_secs={resolvedUserVadSettings.StartSecs}, " +
                $"stop_secs={resolvedUserVadSettings.StopSecs}, " +
                $"min_volume={resolvedUserVadSettings.MinVolume}");
        }

        private void LogActionConfigDiagnostics(IConvaiCharacterAgent activeCharacter)
        {
            if (activeCharacter is not Component component)
                return;

            ConvaiActionConfigSource source = component.GetComponent<ConvaiActionConfigSource>();
            if (source == null)
                return;

            IReadOnlyList<ConvaiActionConfigDiagnostic> diagnostics = ConvaiActionConfigValidator.Validate(source);
            if (diagnostics == null || diagnostics.Count == 0)
                return;

            for (int i = 0; i < diagnostics.Count; i++)
            {
                ConvaiActionConfigDiagnostic diagnostic = diagnostics[i];
                if (diagnostic == null)
                    continue;

                string message = $"[RoomConnectionRuntimeAdapter] Action config diagnostic: {diagnostic}";
                if (diagnostic.Severity == ConvaiActionConfigDiagnosticSeverity.Error)
                    _logger?.Error(message);
                else
                    _logger?.Warning(message);
            }
        }

        /// <summary>
        ///     Resolves the <c>action_config</c> one character sends and stores it as that character's
        ///     session baseline. A group member's config lists only the other characters, and its
        ///     runtime syncs keep it that way; outside group mode a character's own entry is kept.
        /// </summary>
        /// <returns>The config sent for this character, or null when it sends none.</returns>
        private ConvaiActionConfig ApplyActionContext(IConvaiCharacterAgent character, bool groupMember)
        {
            LogActionConfigDiagnostics(character);
            ConvaiActionConfig wireActionConfig = ResolveActionConfig(character);
            if (groupMember && AsConvaiCharacter(character) is { } self)
                wireActionConfig?.Characters?.RemoveAll(self.IsActionCharacterSelf);
            ApplyResolvedActionContext(
                character,
                new ConvaiActionSession(
                    wireActionConfig,
                    ResolveSessionActionConfig(character, wireActionConfig),
                    ResolveActionDefinitionCatalog(character)),
                groupMember);
            return wireActionConfig;
        }

        /// <summary>
        ///     A previous group connect left a baseline on every member; this connect replaces only the
        ///     active character's, so the other members' are dropped and they fall back to their sources.
        /// </summary>
        private void ReleaseGroupActionContexts(IConvaiCharacterAgent activeCharacter)
        {
            IReadOnlyList<IConvaiCharacterAgent> characters = _characters;
            for (int i = 0; characters != null && i < characters.Count; i++)
            {
                IConvaiCharacterAgent character = characters[i];
                if (!ReferenceEquals(character, activeCharacter) &&
                    AsConvaiCharacter(character) is { ExcludeSelfFromActionCharacters: true })
                    ClearResolvedActionContext(character);
            }
        }

        private static void ClearConnectActionContexts(
            IConvaiCharacterAgent activeCharacter,
            IReadOnlyList<IConvaiCharacterAgent> groupMembers)
        {
            ClearResolvedActionContext(activeCharacter);
            for (int i = 0; groupMembers != null && i < groupMembers.Count; i++)
                ClearResolvedActionContext(groupMembers[i]);
        }

        /// <summary>
        ///     Puts the scene's world objects in every request sent as a create, single-character or roster,
        ///     which has no data message size limit, and tells each character what the room will hold.
        /// </summary>
        /// <remarks>
        ///     The service hands the list only to agents it spawns: every seat of a new room gets it, but a
        ///     join never forwards it to running agents, and a create with a shared session key can attach to
        ///     a room that already exists. Those rooms' contents stay unknown, so the post-connect update
        ///     sends the whole list.
        /// </remarks>
        private static List<ConvaiActionObjectDefinition> ResolveConnectSceneDescription(
            IConvaiCharacterAgent activeCharacter,
            bool sentAsCreate,
            string sharedSessionKey,
            IReadOnlyList<IConvaiCharacterAgent> roster)
        {
            List<RtviSceneMetadata> metadata = sentAsCreate
                ? Convai.Runtime.SceneMetadata.ConvaiWorldObjectRegistry.GetSceneMetadataList()
                : null;
            List<RtviSceneMetadata> seed =
                string.IsNullOrWhiteSpace(sharedSessionKey) ? metadata : null;
            AsConvaiCharacter(activeCharacter)?.SetConnectSceneMetadata(seed);
            for (int i = 0; roster != null && i < roster.Count; i++)
                AsConvaiCharacter(roster[i])?.SetConnectSceneMetadata(seed);
            if (metadata == null || metadata.Count == 0) return null;

            var description = new List<ConvaiActionObjectDefinition>(metadata.Count);
            foreach (RtviSceneMetadata entry in metadata)
                description.Add(new ConvaiActionObjectDefinition { Name = entry.Name, Description = entry.Description });
            return description;
        }

        private static ConvaiCharacter AsConvaiCharacter(IConvaiCharacterAgent character) =>
            character as ConvaiCharacter ??
            (character is Component component && component.TryGetComponent(out ConvaiCharacter target)
                ? target
                : null);

        /// <summary>
        ///     Starts the character's action session. The session holds both action views: the config
        ///     actually sent to the backend (the server-shared truth that runtime patch
        ///     reconciliation and ACK commit read), and the wider local config used only for local
        ///     name-to-scene resolution. The two are deliberately not the same object — see
        ///     <see cref="ResolveSessionActionConfig" />.
        /// </summary>
        private static void ApplyResolvedActionContext(
            IConvaiCharacterAgent character,
            ConvaiActionSession session,
            bool excludeSelfFromActionCharacters)
        {
            ConvaiCharacter target = AsConvaiCharacter(character);
            if (target == null) return;

            target.BeginActionSession(session);
            target.ExcludeSelfFromActionCharacters = excludeSelfFromActionCharacters;
        }

        private static void ClearResolvedActionContext(IConvaiCharacterAgent character)
        {
            ConvaiCharacter target = AsConvaiCharacter(character);
            if (target == null) return;

            target.EndActionSession();
            target.ExcludeSelfFromActionCharacters = false;
        }

        private void PersistSession(
            string characterId,
            string persistenceKey,
            string identityScope,
            string characterReference,
            bool enableSessionResume)
        {
            _lastSuccessfulIdentityScope = identityScope;
            if (!string.IsNullOrWhiteSpace(characterId))
            {
                _characterSessionReferences[characterId] = characterReference;
                string successfulSessionId = _controller?.CharacterSessionID;
                if (!string.IsNullOrEmpty(successfulSessionId))
                {
                    _sessionCharacterReferences[successfulSessionId] = characterReference;
                    _sessionIdentityScopes[successfulSessionId] = identityScope;
                }
            }
            if (!enableSessionResume) return;

            string sessionId = _controller?.CharacterSessionID;
            if (string.IsNullOrEmpty(sessionId)) return;

            _sessionPersistence?.SaveSession(persistenceKey, sessionId);
            if (!string.IsNullOrWhiteSpace(characterId))
            {
                _characterIdentityScopes[characterId] = identityScope;
                _savedSessionKeys[characterId] = persistenceKey;
            }

        }
    }

    internal sealed class RoomDisconnectRuntimeAdapter
    {
        private readonly Func<AudioTrackManager> _audioTrackManagerProvider;
        private readonly Action<DisconnectReason, bool, string> _completeDisconnectionTracking;
        private readonly Func<IConvaiRoomController> _controllerProvider;
        private readonly ILogger _logger;
        private readonly Action _resetBargeInCoordinatorState;
        private readonly Action<SessionState, SessionError?> _updateSessionState;

        public RoomDisconnectRuntimeAdapter(
            Func<AudioTrackManager> audioTrackManagerProvider,
            Func<IConvaiRoomController> controllerProvider,
            Action<SessionState, SessionError?> updateSessionState,
            Action<DisconnectReason, bool, string> completeDisconnectionTracking,
            Action resetBargeInCoordinatorState,
            ILogger logger = null)
        {
            _audioTrackManagerProvider = audioTrackManagerProvider ??
                                         throw new ArgumentNullException(nameof(audioTrackManagerProvider));
            _controllerProvider = controllerProvider ?? throw new ArgumentNullException(nameof(controllerProvider));
            _updateSessionState = updateSessionState ?? throw new ArgumentNullException(nameof(updateSessionState));
            _completeDisconnectionTracking =
                completeDisconnectionTracking ?? throw new ArgumentNullException(nameof(completeDisconnectionTracking));
            _resetBargeInCoordinatorState = resetBargeInCoordinatorState ??
                                            throw new ArgumentNullException(
                                                nameof(resetBargeInCoordinatorState));
            _logger = logger.WithSource(nameof(RoomDisconnectRuntimeAdapter), LogCategory.Transport);
        }

        /// <summary>
        ///     Every client-requested disconnect ends here. The session is over, so the room is not
        ///     kept for a rejoin.
        /// </summary>
        /// <param name="ct">Cancels the wait for the room to close.</param>
        /// <param name="sessionEstablished">
        ///     False for a session that never reached Connected (still connecting, or failed), which
        ///     goes straight to Disconnected after successful cleanup rather than through Disconnecting.
        /// </param>
        public async Task DisconnectAsync(CancellationToken ct, bool sessionEstablished = true)
        {
            _resetBargeInCoordinatorState();
            try
            {
                AudioTrackManager audioTrackManager = _audioTrackManagerProvider();
                if (audioTrackManager != null)
                {
                    try
                    {
                        await audioTrackManager.UnpublishMicrophoneAsync();
                    }
                    catch (Exception ex)
                    {
                        if (_logger?.IsEnabled(LogLevel.Warning) == true)
                            _logger?.Warning(
                            $"DisconnectAsync failed to unpublish microphone cleanly: {ex.Message}");
                    }

                    audioTrackManager.ResetForConnectionBoundary();
                }

                _logger?.Info("DisconnectAsync called.");

                if (sessionEstablished)
                    _updateSessionState(SessionState.Disconnecting, null);

                // Disconnected certifies cleanup. A failed or cancelled close may still own a live room,
                // so retain Error until a later retry closes it rather than connecting over it.
                try
                {
                    IConvaiRoomController controller = _controllerProvider();
                    if (controller != null)
                        await controller.DisconnectFromRoomAsync(ct);
                }
                catch (Exception)
                {
                    _updateSessionState(SessionState.Error, null);
                    throw;
                }

                _completeDisconnectionTracking(DisconnectReason.ClientInitiated, true, "Disconnected from room");
            }
            finally
            {
                _resetBargeInCoordinatorState();
            }
        }

        /// <summary>
        ///     The room dropped without the client asking. <paramref name="reason" /> is
        ///     <see cref="DisconnectReason.RoomDeleted" /> when the transport reports the server deleted the room,
        ///     <see cref="DisconnectReason.ServerSessionEnded" /> when the server announced the end, else
        ///     <see cref="DisconnectReason.TransportError" />, which keeps the room for a rejoin.
        /// </summary>
        public void HandleUnexpectedDisconnect(DisconnectReason reason, bool updateSessionState,
            string completionMessage)
        {
            _resetBargeInCoordinatorState();
            try
            {
                _audioTrackManagerProvider()?.ResetForConnectionBoundary();
                _completeDisconnectionTracking(reason, updateSessionState, completionMessage);
            }
            finally
            {
                _resetBargeInCoordinatorState();
            }
        }
    }
}
