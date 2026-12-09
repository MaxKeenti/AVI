using System;
using System.Collections.Generic;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.EventSystem;
using Convai.Domain.Types;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Diagnostics;
using Convai.Runtime.Networking.Audio;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Transport;
using UnityEngine;
using ILogger = Convai.Domain.Logging.ILogger;

namespace Convai.Runtime.Room
{
    internal sealed class RoomCompositionContext
    {
        public IAgentRegistry AgentRegistry { get; set; }
        public IRoomOwnershipProvider OwnershipProvider { get; set; }
        public IEventHub EventHub { get; set; }
        public IConvaiRoomControllerFactory ControllerFactory { get; set; }
        public ICredentialProvider CredentialProvider { get; set; }
        public ILogger Logger { get; set; }
        public ConvaiConnectionType ConnectionType { get; set; }
        public string VideoTrackName { get; set; }
        public ConvaiServerEndpoint ServerEndpoint { get; set; }
        public bool Debug { get; set; }

        /// <summary>Live Debug toggle; gates the client latency collector without a reconnect.</summary>
        public Func<bool> IsDebugEnabled { get; set; }

        public bool ConnectOnStart { get; set; }
        public ReconnectPolicy ReconnectPolicy { get; set; }
        public ITransportProvider TransportProvider { get; set; }
        public RemoteAudioPreferenceManager RemoteAudioPreferences { get; set; }
        public RoomControllerEventBinder RoomControllerEventBinder { get; set; }
        public RoomSessionLifecycle SessionLifecycle { get; set; }
        public Action<bool> HandleMicMuteChanged { get; set; }
        public Func<IRoomFacade> CurrentRoomProvider { get; set; }
        public Func<(bool hasPublisher, bool hasFrameSource)> GetVisionComponentFlags { get; set; }

        /// <summary>Live AEC state of the client barge-in microphone; null while no detector runs.</summary>
        public Func<bool?> ClientBargeInAecActive { get; set; }

        public Func<string, bool> AnswersPlayer { get; set; }

        /// <summary>Whether a group conversation is running, in which the server picks who answers the player.</summary>
        public Func<bool> GroupConversationActive { get; set; }

        public Func<IReadOnlyList<IConvaiCharacterAgent>, LipSyncTransportOptions> ResolveLipSyncTransportOptions
        {
            get;
            set;
        }

        public IUnityScheduler Scheduler { get; set; }
    }

    internal sealed class RoomCompositionState
    {
        public bool IsInjected { get; set; }
        public bool HasStarted { get; set; }
        public SessionState CurrentState { get; set; }
        public bool HasPendingOwnershipReconnect { get; set; }
        public string PendingOwnershipRequestedCharacterId { get; set; }
        public ConnectionContext ConnectionContext { get; set; }
        public IConvaiPlayerAgent Player { get; set; }
        public IConvaiCharacterAgent ActiveCharacter { get; set; }
        public IReadOnlyList<IConvaiCharacterAgent> CharacterList { get; set; }
        public IConvaiRoomController RoomController { get; set; }
    }

    internal sealed class RoomCompositionArtifacts
    {
        public IConvaiPlayerAgent Player { get; set; }
        public List<IConvaiCharacterAgent> Characters { get; set; }
        public IConvaiCharacterAgent ActiveCharacter { get; set; }
        public PlayerSessionAdapter PlayerSession { get; set; }
        public IConvaiRoomController RoomController { get; set; }
        public AudioTrackManager AudioTrackManager { get; set; }
        public ClientLatencyMetricsCollector ClientLatencyMetricsCollector { get; set; }
    }

    internal sealed class RoomCompositionStartupResult
    {
        public bool IsValid { get; set; }
        public bool DisableManager { get; set; }
        public bool ShouldAutoConnect { get; set; }
        public string ErrorMessage { get; set; }
        public RoomStartupFailureReason FailureReason { get; set; }
        public string FailureErrorCode { get; set; }
        public string FailureRecordMessage { get; set; }
        public RoomCompositionArtifacts Artifacts { get; set; }
    }

    internal sealed class RoomOwnershipChangeResult
    {
        public RoomOwnershipRebindStatus Outcome { get; set; }
        public RoomStartupFailureReason FailureReason { get; set; }
        public string RequestedCharacterId { get; set; }
        public RoomCompositionArtifacts Artifacts { get; set; }
        public bool ClearPendingReconnect { get; set; }
        public bool SetPendingReconnect { get; set; }
        public string PendingReconnectCharacterId { get; set; }
        public bool ResetConnectionContext { get; set; }
        public bool TransitionErrorToDisconnected { get; set; }
    }

    internal sealed class RoomCompositionPreparationResult
    {
        public bool Success { get; set; }
        public RoomStartupFailureReason FailureReason { get; set; }
        public RoomCompositionArtifacts Artifacts { get; set; }
        public RoomOwnershipRebindStatus? PublishedOutcome { get; set; }
        public string PublishedCharacterId { get; set; }
        public bool ClearPendingReconnect { get; set; }
        public bool ResetConnectionContext { get; set; }
    }

    internal sealed class RoomCompositionService
    {
        public RoomCompositionStartupResult ValidateAndComposeStartup(
            RoomCompositionContext context,
            RoomCompositionState state)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (state == null) throw new ArgumentNullException(nameof(state));

            if (!state.IsInjected)
            {
                return new RoomCompositionStartupResult
                {
                    DisableManager = true,
                    ErrorMessage =
                        "[Convai SDK Setup Error] ConvaiRoomManager dependencies were not injected before Start().\n\n" +
                        "ConvaiRoomManager requires ConvaiManager setup to inject its dependencies.\n\n" +
                        "To fix this:\n" +
                        "1. Add ConvaiManager to your scene:\n" +
                        "   → Use menu: GameObject > Convai > Add Required Components\n\n" +
                        "2. Verify ConvaiManager is active/enabled in the scene.\n\n" +
                        "📖 See: https://docs.convai.com/api-docs/plugins-and-integrations/convai-unity-sdk/getting-started/installation"
                };
            }

            if (!HasRuntimeCredentials(context))
            {
                return CreateMissingRuntimeCredentialsResult(context.CredentialProvider);
            }

            RoomStartupCompositionResult composition = ComposeStartupState(context);
            if (!composition.IsSuccess)
            {
                // A scene may intentionally create its characters from prefabs at runtime.
                // Complete room-manager startup without connecting so a later ownership
                // refresh can compose the room once the first character is registered.
                if (composition.FailureReason == RoomStartupFailureReason.MissingCharacters)
                {
                    return new RoomCompositionStartupResult
                    {
                        IsValid = true,
                        ShouldAutoConnect = false,
                        FailureReason = RoomStartupFailureReason.MissingCharacters
                    };
                }

                return CreateFailureResult(composition.FailureReason, context.CredentialProvider);
            }

            return new RoomCompositionStartupResult
            {
                IsValid = true,
                // A project may intentionally supply its auth token through RoomSessionConnectOptions.SetAuthToken.
                // In that case composition must finish, but there is no credential available for auto-connect.
                ShouldAutoConnect = context.ConnectOnStart &&
                                    context.CredentialProvider?.HasValidCredentials == true,
                Artifacts = CreateArtifacts(context, composition)
            };
        }

        public RoomOwnershipChangeResult HandleOwnedAgentStateChanged(
            RoomCompositionContext context,
            RoomCompositionState state)
        {
            string requestedCharacterId = CaptureRequestedOwnershipCharacterId(context);

            if (!state.IsInjected || !state.HasStarted)
            {
                return new RoomOwnershipChangeResult
                {
                    Outcome = RoomOwnershipRebindStatus.DeferredUntilStartup,
                    RequestedCharacterId = requestedCharacterId
                };
            }

            switch (state.CurrentState)
            {
                case SessionState.Disconnected:
                case SessionState.Error:
                    {
                        RoomStartupCompositionResult composition = ComposeLatestState(context);
                        if (!composition.IsSuccess)
                        {
                            return new RoomOwnershipChangeResult
                            {
                                Outcome = RoomOwnershipRebindStatus.RejectedInvalidOwnership,
                                RequestedCharacterId = requestedCharacterId,
                                FailureReason = composition.FailureReason,
                                ClearPendingReconnect = true
                            };
                        }

                        return new RoomOwnershipChangeResult
                        {
                            Outcome = RoomOwnershipRebindStatus.AppliedImmediately,
                            RequestedCharacterId = requestedCharacterId,
                            Artifacts = CreateArtifacts(context, composition),
                            ClearPendingReconnect = true,
                            ResetConnectionContext = true,
                            TransitionErrorToDisconnected = state.CurrentState == SessionState.Error
                        };
                    }

                case SessionState.Connected:
                    return new RoomOwnershipChangeResult
                    {
                        Outcome = RoomOwnershipRebindStatus.PendingReconnect,
                        RequestedCharacterId = requestedCharacterId,
                        SetPendingReconnect = true,
                        PendingReconnectCharacterId = requestedCharacterId ?? string.Empty
                    };

                case SessionState.Connecting:
                case SessionState.Reconnecting:
                case SessionState.Disconnecting:
                default:
                    return new RoomOwnershipChangeResult
                    {
                        Outcome = RoomOwnershipRebindStatus.RejectedTransitionState,
                        RequestedCharacterId = requestedCharacterId
                    };
            }
        }

        public RoomCompositionPreparationResult PrepareOwnershipCompositionForNextConnect(
            RoomCompositionContext context,
            RoomCompositionState state)
        {
            if (state.HasPendingOwnershipReconnect)
                return ConsumePendingOwnershipReconnect(context, state);

            if (state.RoomController != null && OwnershipMatchesCurrentComposition(context, state))
            {
                return new RoomCompositionPreparationResult { Success = true };
            }

            RoomStartupCompositionResult composition = ComposeLatestState(context);
            if (!composition.IsSuccess)
            {
                return new RoomCompositionPreparationResult { FailureReason = composition.FailureReason };
            }

            return new RoomCompositionPreparationResult
            {
                Success = true, Artifacts = CreateArtifacts(context, composition)
            };
        }

        public void LogOwnershipRebindFailure(ILogger logger, RoomStartupFailureReason failureReason)
        {
            switch (failureReason)
            {
                case RoomStartupFailureReason.MissingOwnershipProvider:
                    logger?.Warning(
                        "Ownership rebind rejected because no IRoomOwnershipProvider is available.");
                    break;
                case RoomStartupFailureReason.MissingPlayer:
                    logger?.Warning("Ownership rebind rejected because no owned player resolved.");
                    break;
                case RoomStartupFailureReason.MissingCharacters:
                    logger?.Warning(
                        "Ownership rebind rejected because no owned characters resolved.");
                    break;
                case RoomStartupFailureReason.MissingRuntimeCredentials:
                    logger?.Warning(
                        "Ownership rebind rejected because runtime credentials are unavailable.");
                    break;
                case RoomStartupFailureReason.MissingConversationTarget:
                    logger?.Warning(
                        "Ownership rebind rejected because no valid active conversation target resolved.");
                    break;
                case RoomStartupFailureReason.MissingControllerFactory:
                    logger?.Warning(
                        "Ownership rebind rejected because no room controller factory is registered.");
                    break;
                case RoomStartupFailureReason.ControllerCreationFailed:
                    logger?.Warning(
                        "Ownership rebind rejected because room controller creation failed.");
                    break;
            }
        }

        private RoomCompositionPreparationResult ConsumePendingOwnershipReconnect(
            RoomCompositionContext context,
            RoomCompositionState state)
        {
            string requestedCharacterId = state.PendingOwnershipRequestedCharacterId;
            string previousCharacterId = state.ActiveCharacter?.CharacterId ?? state.ConnectionContext?.CharacterId;

            RoomStartupCompositionResult composition = ComposeLatestState(context);
            if (!composition.IsSuccess)
            {
                return new RoomCompositionPreparationResult
                {
                    FailureReason = composition.FailureReason,
                    PublishedOutcome = RoomOwnershipRebindStatus.RejectedInvalidOwnership,
                    PublishedCharacterId = requestedCharacterId
                };
            }

            string activeCharacterId = composition.ActiveCharacter?.CharacterId;
            return new RoomCompositionPreparationResult
            {
                Success = true,
                Artifacts = CreateArtifacts(context, composition),
                ClearPendingReconnect = true,
                ResetConnectionContext =
                    !string.Equals(previousCharacterId, activeCharacterId, StringComparison.Ordinal),
                PublishedOutcome = RoomOwnershipRebindStatus.AppliedImmediately,
                PublishedCharacterId = requestedCharacterId ?? activeCharacterId
            };
        }

        private RoomStartupCompositionResult ComposeLatestState(RoomCompositionContext context)
        {
            if (!HasRuntimeCredentials(context))
                return RoomStartupCompositionResult.Failure(RoomStartupFailureReason.MissingRuntimeCredentials);

            return ComposeStartupState(context);
        }

        private static RoomStartupCompositionResult ComposeStartupState(RoomCompositionContext context) =>
            new RoomStartupComposer().Compose(context);

        private RoomCompositionArtifacts CreateArtifacts(
            RoomCompositionContext context,
            RoomStartupCompositionResult composition)
        {
            WarnIfVisionComponentsMissing(context);

            Func<string, bool> shouldSubscribe = _ => true;
            if (context.RemoteAudioPreferences != null)
                shouldSubscribe = context.RemoteAudioPreferences.ShouldSubscribe;

            composition.RoomController.SetAudioSubscriptionPolicy(shouldSubscribe);

            IAudioStreamFactory audioStreamFactory = context.TransportProvider?.CreateAudioStreamFactory();
            var audioTrackManager = new AudioTrackManager(
                context.CurrentRoomProvider,
                context.AgentRegistry,
                context.Logger,
                audioStreamFactory: audioStreamFactory,
                eventHub: context.EventHub);
            if (context.HandleMicMuteChanged != null)
                audioTrackManager.OnMicMuteChanged += context.HandleMicMuteChanged;

            var latencyCollector = new ClientLatencyMetricsCollector(
                context.EventHub,
                context.IsDebugEnabled ?? (() => false),
                context.Logger,
                context.ClientBargeInAecActive,
                context.AnswersPlayer,
                context.GroupConversationActive);
            latencyCollector.Bind();

            return new RoomCompositionArtifacts
            {
                Player = composition.Player,
                Characters = composition.Characters,
                ActiveCharacter = composition.ActiveCharacter,
                PlayerSession = composition.PlayerSession,
                RoomController = composition.RoomController,
                AudioTrackManager = audioTrackManager,
                ClientLatencyMetricsCollector = latencyCollector
            };
        }

        private RoomCompositionStartupResult CreateFailureResult(
            RoomStartupFailureReason failureReason,
            ICredentialProvider credentialProvider)
        {
            return failureReason switch
            {
                RoomStartupFailureReason.MissingOwnershipProvider => new RoomCompositionStartupResult
                {
                    FailureReason = failureReason,
                    ErrorMessage =
                        "[ConvaiRoomManager] Cannot start the conversation: the Convai SDK did not finish " +
                        "starting up. Check the Console for an earlier Convai error — that one is the real " +
                        "cause. If there is none, this is an SDK fault; please report it. " +
                        "(No IRoomOwnershipProvider was composed before Start.)"
                },
                RoomStartupFailureReason.MissingPlayer => new RoomCompositionStartupResult
                {
                    FailureReason = failureReason,
                    ErrorMessage =
                        "[ConvaiRoomManager] Cannot start the conversation: this scene has no Convai Player. " +
                        "Add a Convai Player component to the object the person plays as — usually the camera " +
                        "rig or first-person controller. If the scene has more than one, assign the right one " +
                        "to Convai Manager > Player.",
                    FailureErrorCode = SessionErrorCodes.ConnectionFailed,
                    FailureRecordMessage = "Failed to connect to Convai room"
                },
                RoomStartupFailureReason.MissingCharacters => new RoomCompositionStartupResult
                {
                    FailureReason = failureReason,
                    ErrorMessage =
                        "[ConvaiRoomManager] Cannot start the conversation: this scene has no Convai Character " +
                        "to talk to. Add a Convai Character component to a character in the scene and give it a " +
                        "Character ID from your Convai account. If the characters are there but excluded, check " +
                        "Convai Manager > Characters Joining The Room.",
                    FailureErrorCode = SessionErrorCodes.ConnectionFailed,
                    FailureRecordMessage = "Failed to connect to Convai room"
                },
                RoomStartupFailureReason.MissingRuntimeCredentials =>
                    CreateMissingRuntimeCredentialsResult(credentialProvider),
                RoomStartupFailureReason.MissingConversationTarget => new RoomCompositionStartupResult
                {
                    FailureReason = failureReason,
                    ErrorMessage =
                        "[ConvaiRoomManager] Cannot start the conversation: the character set in " +
                        "Convai Manager > Initial Character cannot join this room. Choose a character that is " +
                        "active in the scene and included in Convai Manager > Characters Joining The Room.",
                    FailureErrorCode = SessionErrorCodes.ConnectionFailed,
                    FailureRecordMessage = "Failed to connect to Convai room"
                },
                RoomStartupFailureReason.MissingControllerFactory => new RoomCompositionStartupResult
                {
                    FailureReason = failureReason,
                    ErrorMessage =
                        "[ConvaiRoomManager] IConvaiRoomControllerFactory not registered. Platform networking services were not composed before room startup. Ensure ConvaiManager completed bootstrap successfully and that the current platform networking assembly was preserved in the player build."
                },
                RoomStartupFailureReason.ControllerCreationFailed => new RoomCompositionStartupResult
                {
                    FailureReason = failureReason,
                    ErrorMessage = "[ConvaiRoomManager] Failed to create room controller."
                },
                _ => new RoomCompositionStartupResult { FailureReason = failureReason }
            };
        }

        private void WarnIfVisionComponentsMissing(RoomCompositionContext context)
        {
            if (context.ConnectionType != ConvaiConnectionType.Video || context.GetVisionComponentFlags == null)
                return;

            (bool hasPublisher, bool hasFrameSource) = context.GetVisionComponentFlags();
            if (hasPublisher && hasFrameSource)
                return;

            context.Logger?.Warning(
                "ConnectionType is Video but vision components are missing. Add ConvaiVisionPublisher and CameraVisionFrameSource (or another IVisionFrameSource) under this RoomManager to enable vision streaming.");
        }

        private bool OwnershipMatchesCurrentComposition(RoomCompositionContext context, RoomCompositionState state)
        {
            if (context.OwnershipProvider == null)
                return false;

            RoomOwnershipSnapshot ownership = context.OwnershipProvider.CaptureOwnership();
            IReadOnlyList<IConvaiCharacterAgent> ownedCharacters =
                ownership?.Characters ?? Array.Empty<IConvaiCharacterAgent>();

            return ReferenceEquals(state.Player, ownership?.Player)
                   && ReferenceEquals(state.ActiveCharacter, ownership?.ConversationTarget?.Character)
                   && HaveSameCharacterReferences(state.CharacterList, ownedCharacters);
        }

        private static bool HasRuntimeCredentials(RoomCompositionContext context)
        {
            return context.CredentialProvider?.HasValidCredentials == true ||
                   context.CredentialProvider?.SupportsExplicitAuthToken == true;
        }

        private static RoomCompositionStartupResult CreateMissingRuntimeCredentialsResult(
            ICredentialProvider credentialProvider)
        {
            string errorCode = string.IsNullOrWhiteSpace(credentialProvider?.ConfigurationErrorCode)
                ? SessionErrorCodes.ConfigApiKeyMissing
                : credentialProvider.ConfigurationErrorCode;
            string detail = string.IsNullOrWhiteSpace(credentialProvider?.ConfigurationErrorMessage)
                ? "Runtime credentials are not configured"
                : credentialProvider.ConfigurationErrorMessage;
            string sentence = detail.TrimEnd().TrimEnd('.') + ".";

            return new RoomCompositionStartupResult
            {
                FailureReason = RoomStartupFailureReason.MissingRuntimeCredentials,
                ErrorMessage =
                    $"[ConvaiRoomManager] {sentence} Configure credentials via Edit > Project Settings > Convai SDK.",
                FailureErrorCode = errorCode,
                FailureRecordMessage = detail
            };
        }

        private static string CaptureRequestedOwnershipCharacterId(RoomCompositionContext context) =>
            context.OwnershipProvider?.CaptureOwnership()?.ConversationTarget?.Character?.CharacterId;

        private static bool HaveSameCharacterReferences(
            IReadOnlyList<IConvaiCharacterAgent> currentCharacters,
            IReadOnlyList<IConvaiCharacterAgent> candidateCharacters)
        {
            int currentCount = currentCharacters?.Count ?? 0;
            int candidateCount = candidateCharacters?.Count ?? 0;
            if (currentCount != candidateCount)
                return false;

            for (int i = 0; i < currentCount; i++)
            {
                if (!ContainsReference(candidateCharacters, currentCharacters[i]))
                    return false;
            }

            return true;
        }

        private static bool ContainsReference(
            IReadOnlyList<IConvaiCharacterAgent> characters,
            IConvaiCharacterAgent candidate)
        {
            if (characters == null)
                return false;

            for (int i = 0; i < characters.Count; i++)
            {
                if (ReferenceEquals(characters[i], candidate))
                    return true;
            }

            return false;
        }
    }
}
