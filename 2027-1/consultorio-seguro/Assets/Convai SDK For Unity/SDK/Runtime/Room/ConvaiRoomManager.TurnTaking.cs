using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.Logging;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.DependencyInjection;
using UnityEngine;

namespace Convai.Runtime.Room
{
    public partial class ConvaiRoomManager
    {
#if UNITY_INCLUDE_TESTS
        internal Action<bool> ConversationInputModeSetMicMutedOverrideForTests { get; set; }
        internal Func<bool, bool> ConversationInputModeSetSttMutedOverrideForTests { get; set; }
        internal Func<bool> ConversationInputModeForceStopOverrideForTests { get; set; }
#endif

        internal IConvaiOperation<Unit> SetConversationInputModeAsync(
            ConversationInputMode mode,
            CancellationToken cancellationToken = default)
        {
            ConvaiOperationException invalidStateException = CreateInvalidConversationInputModeStateException() ??
                                                              CreateGroupConversationInputModeException(mode);
            if (invalidStateException != null)
                return ConvaiOperation<Unit>.Failed(invalidStateException);

            return ConvaiOperation<Unit>.FromTask(SetConversationInputModeAsyncCore(mode, cancellationToken));
        }

        IConvaiOperation<Unit> IConvaiRoomConnectionService.SetConversationInputModeAsync(
            ConversationInputMode mode, CancellationToken cancellationToken) =>
            SetConversationInputModeAsync(mode, cancellationToken);

        private async Task<Unit> SetConversationInputModeAsyncCore(
            ConversationInputMode mode,
            CancellationToken cancellationToken)
        {
            await ConvaiTimers.WaitAsync(_conversationInputModeTransitionGate, cancellationToken);
            try
            {
                ConvaiOperationException invalidStateException = CreateInvalidConversationInputModeStateException() ??
                                                                  CreateGroupConversationInputModeException(mode);
                if (invalidStateException != null)
                    throw invalidStateException;

                ConversationInputMode currentMode = ActiveConversationInputMode;
                if (currentMode == mode)
                    return Unit.Value;

                _conversationInputModeTransitionInProgress = true;

                TurnTakingOptions currentSourceOptions = ConnectionRuntime.SessionTurnTakingSourceOptions;
                if (currentSourceOptions == null)
                {
                    throw new ConvaiOperationException(
                        SessionErrorCodes.SessionInvalidState,
                        "[ConvaiRoomManager] Conversation input mode switch requires an active connected session.");
                }

                TurnTakingOptions nextSourceOptions = currentSourceOptions.Clone();
                nextSourceOptions.Mode = mode;

                ResolvedTurnTakingOptions currentResolvedOptions = CurrentResolvedTurnTakingOptions;
                ResolvedTurnTakingOptions nextResolvedOptions =
                    TurnTakingOptionsResolver.ResolveFromSource(nextSourceOptions);

                if (_logger?.IsEnabled(LogLevel.Info, LogCategory.SDK) == true)
                    _logger?.Info(
                    $"Switching conversation input mode: {currentMode} -> {mode}.",
                    LogCategory.SDK);

                switch ((currentMode, mode))
                {
                    case (ConversationInputMode.PushToTalk, ConversationInputMode.HandsFree):
                        await TransitionPushToTalkToHandsFreeAsync(
                            currentResolvedOptions,
                            nextSourceOptions,
                            nextResolvedOptions,
                            cancellationToken);
                        break;

                    case (ConversationInputMode.HandsFree, ConversationInputMode.PushToTalk):
                        await TransitionHandsFreeToPushToTalkAsync(
                            currentResolvedOptions,
                            nextSourceOptions,
                            nextResolvedOptions,
                            cancellationToken);
                        break;

                    default:
                        UpdateConnectedSessionTurnTakingState(nextSourceOptions, nextResolvedOptions);
                        break;
                }

                return Unit.Value;
            }
            finally
            {
                _conversationInputModeTransitionInProgress = false;
                _conversationInputModeTransitionGate.Release();
            }
        }

        private async Task TransitionPushToTalkToHandsFreeAsync(
            ResolvedTurnTakingOptions currentResolvedOptions,
            TurnTakingOptions nextSourceOptions,
            ResolvedTurnTakingOptions nextResolvedOptions,
            CancellationToken cancellationToken)
        {
            if (!PushToTalk.PrepareControllersForModeTransition(
                    nextResolvedOptions,
                    "runtime-switch:push-to-talk-to-handsfree"))
            {
                SetConversationInputModeMicMuted(true);
                PushToTalk.PrepareControllersForModeTransition(
                    currentResolvedOptions,
                    "runtime-switch:push-to-talk-to-handsfree-rollback");
                throw CreateConversationInputModeControlException(
                    "Push-to-talk capture could not be finalized before switching to Hands Free.");
            }

            if (!SetConversationInputModeSttMuted(false))
            {
                SetConversationInputModeMicMuted(true);
                PushToTalk.PrepareControllersForModeTransition(
                    currentResolvedOptions,
                    "runtime-switch:push-to-talk-to-handsfree-rollback");
                throw CreateConversationInputModeControlException(
                    "Backend speech recognition could not be enabled for Hands Free mode.");
            }

            bool aecChanged = currentResolvedOptions.EnableAcousticEchoCancellation !=
                              nextResolvedOptions.EnableAcousticEchoCancellation;
            try
            {
                await EnsureMicrophonePublishedForRuntimeModeAsync(aecChanged, cancellationToken);
                SetConversationInputModeMicMuted(false);
                UpdateConnectedSessionTurnTakingState(nextSourceOptions, nextResolvedOptions);
            }
            catch
            {
                SetConversationInputModeMicMuted(true);
                SetConversationInputModeSttMuted(true);
                PushToTalk.PrepareControllersForModeTransition(
                    currentResolvedOptions,
                    "runtime-switch:push-to-talk-to-handsfree-rollback");
                throw;
            }
        }

        private async Task TransitionHandsFreeToPushToTalkAsync(
            ResolvedTurnTakingOptions currentResolvedOptions,
            TurnTakingOptions nextSourceOptions,
            ResolvedTurnTakingOptions nextResolvedOptions,
            CancellationToken cancellationToken)
        {
            SetConversationInputModeMicMuted(true);
            if (!ForceConversationInputModeUserStoppedSpeaking())
            {
                SetConversationInputModeMicMuted(false);
                throw CreateConversationInputModeControlException(
                    "The active Hands Free turn could not be finalized before switching to Push To Talk.");
            }

            if (!SetConversationInputModeSttMuted(true))
            {
                SetConversationInputModeMicMuted(false);
                throw CreateConversationInputModeControlException(
                    "Backend speech recognition could not be paused for Push To Talk mode.");
            }

            if (!PushToTalk.PrepareControllersForModeTransition(
                    nextResolvedOptions,
                    "runtime-switch:handsfree-to-push-to-talk"))
            {
                SetConversationInputModeSttMuted(false);
                SetConversationInputModeMicMuted(false);
                PushToTalk.PrepareControllersForModeTransition(
                    currentResolvedOptions,
                    "runtime-switch:handsfree-to-push-to-talk-rollback");
                throw CreateConversationInputModeControlException(
                    "Push-to-talk controllers could not prepare for the requested input mode.");
            }

            try
            {
                if (nextResolvedOptions.PushToTalkStartupMode == PushToTalkMicStartupMode.OpenOnFirstPress)
                {
                    await StopListeningAsync(cancellationToken).AsTask();
                    SetConversationInputModeMicMuted(true);
                }
                else
                {
                    bool aecChanged = currentResolvedOptions.EnableAcousticEchoCancellation !=
                                      nextResolvedOptions.EnableAcousticEchoCancellation;
                    await EnsureMicrophonePublishedForRuntimeModeAsync(aecChanged, cancellationToken);
                    SetConversationInputModeMicMuted(true);
                }

                UpdateConnectedSessionTurnTakingState(nextSourceOptions, nextResolvedOptions);
            }
            catch
            {
                SetConversationInputModeSttMuted(false);
                SetConversationInputModeMicMuted(false);
                PushToTalk.PrepareControllersForModeTransition(
                    currentResolvedOptions,
                    "runtime-switch:handsfree-to-push-to-talk-rollback");
                throw;
            }
        }

        private async Task EnsureMicrophonePublishedForRuntimeModeAsync(
            bool republishIfAlreadyPublished,
            CancellationToken cancellationToken)
        {
            // A text-only session switches its input mode without a microphone; the mode applies once the
            // microphone is allowed.
            if (!CurrentResolvedTurnTakingOptions.MicrophoneAllowed)
                return;

            ReassertPlayerSpeechHold();
            if (_roomAudioRuntimeAdapter != null)
            {
                await _roomAudioRuntimeAdapter.EnsurePublishedMicrophoneAsync(
                    republishIfAlreadyPublished,
                    cancellationToken);
                return;
            }

            await StartListeningAsync(cancellationToken: cancellationToken).AsTask();
        }

        private void SetConversationInputModeMicMuted(bool muted)
        {
#if UNITY_INCLUDE_TESTS
            if (ConversationInputModeSetMicMutedOverrideForTests != null)
            {
                ConversationInputModeSetMicMutedOverrideForTests(muted);
                return;
            }
#endif

            SetMicMuted(muted);
        }

        private bool SetConversationInputModeSttMuted(bool muted)
        {
#if UNITY_INCLUDE_TESTS
            if (ConversationInputModeSetSttMutedOverrideForTests != null)
                return ConversationInputModeSetSttMutedOverrideForTests(muted);
#endif
            // Sent is enough: an unmute's answer can come after the timeout.
            return ServerCommandResult.UnsentStatus(SetSttMuted(muted)) == null;
        }

        private bool ForceConversationInputModeUserStoppedSpeaking()
        {
#if UNITY_INCLUDE_TESTS
            if (ConversationInputModeForceStopOverrideForTests != null)
                return ConversationInputModeForceStopOverrideForTests();
#endif
            return ServerCommandResult.UnsentStatus(ForceUserStoppedSpeaking()) == null;
        }

        private static ConvaiOperationException CreateConversationInputModeControlException(string message) =>
            new(SessionErrorCodes.ConnectionServiceUnavailable, $"[ConvaiRoomManager] {message}");

        private ConvaiManager ResolveOwningManager()
        {
            ConvaiManager activeManager = ConvaiSceneComponents.Services?.Manager;
            if (activeManager != null &&
                activeManager.TryGetRoomManager(out ConvaiRoomManager activeRoomManager) &&
                ReferenceEquals(activeRoomManager, this))
            {
                return activeManager;
            }

            return GetComponent<ConvaiManager>();
        }

        private ConvaiOperationException CreateInvalidConversationInputModeStateException()
        {
            if (CurrentState == SessionState.Connected && IsConnected && ConnectionRuntime.HasConnectedSessionTurnTakingState)
                return null;

            return new ConvaiOperationException(
                SessionErrorCodes.SessionInvalidState,
                $"[ConvaiRoomManager] Conversation input mode switching requires an active connected room. Current state: {CurrentState}.");
        }

        // A group conversation hears the player only through push-to-talk press edges (contract §2.4).
        private ConvaiOperationException CreateGroupConversationInputModeException(ConversationInputMode mode) =>
            mode != ConversationInputMode.PushToTalk && IsGroupConversationRoom
                ? new ConvaiOperationException(SessionErrorCodes.SessionInvalidState,
                    "[ConvaiRoomManager] A group conversation needs Push To Talk; disconnect to change the input mode.")
                : null;
    }
}
