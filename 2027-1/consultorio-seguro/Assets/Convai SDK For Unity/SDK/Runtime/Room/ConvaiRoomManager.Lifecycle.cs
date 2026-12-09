using System.Collections;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.Logging;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Session;

namespace Convai.Runtime.Room
{
    public partial class ConvaiRoomManager
    {
        /// <summary>
        ///     Set when Connect On Start found no characters at startup. The first ownership refresh
        ///     that composes a connectable roster then connects once; any explicit connect or
        ///     disconnect clears it.
        /// </summary>
        private bool _connectWhenCharactersArrive;

        private void Awake()
        {
            _playerSpeechHoldThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
        }

        private IEnumerator Start()
        {
            ConvaiLogger.Debug("*** Initializing room connection... ***", LogCategory.SDK);

            RoomCompositionStartupResult startupResult =
                _roomCompositionService.ValidateAndComposeStartup(CreateCompositionContext(), CreateCompositionState());

            if (!startupResult.IsValid)
            {
                if (!string.IsNullOrEmpty(startupResult.ErrorMessage))
                    ConvaiLogger.Error(startupResult.ErrorMessage, LogCategory.SDK);

                if (!string.IsNullOrEmpty(startupResult.FailureErrorCode))
                {
                    RecordConnectionFailure(ConnectionFailure.Create(
                        startupResult.FailureErrorCode,
                        startupResult.FailureRecordMessage,
                        SessionErrorStage.Configuration,
                        SessionErrorCodes.IsRecoverable(startupResult.FailureErrorCode)));
                }

                if (startupResult.DisableManager)
                    enabled = false;

                yield break;
            }

            ApplyCompositionArtifacts(startupResult.Artifacts, true);
            _roomConnectionRuntimeAdapter?.SignalStartCompleted();

            if (!startupResult.ShouldAutoConnect)
            {
                bool missingCharacters = startupResult.FailureReason == RoomStartupFailureReason.MissingCharacters;
                // Same credential gate as an ordinary startup: a project that supplies its own auth
                // token connects through RoomSessionConnectOptions, never automatically.
                _connectWhenCharactersArrive = missingCharacters && ConnectOnStart &&
                                               _credentialProvider?.HasValidCredentials == true;
                string message = missingCharacters
                    ? "No owned characters found at startup - waiting for runtime character registration"
                    : "Lazy connection mode - waiting for manual ConnectAsync() call";
                ConvaiLogger.Debug(message, LogCategory.SDK);
                yield break;
            }

            ConvaiLogger.Debug("Initialization complete. Auto-connecting...", LogCategory.SDK);
            ConnectAsync(destroyCancellationToken).AsTask().Forget("Auto-connect");
        }

        private void OnDestroy()
        {
            DetachRuntimeEventBridges();

            _roomConnectionRuntimeAdapter?.Dispose();
            // The transport provider outlives this component and must not keep asking it.
            DetachMicrophoneAccessGate();
            // Hold handles may outlive this component; from here they only drop their count.
            _playerSpeechHoldsDetached = true;
            DisposeCurrentComposition();
        }
    }
}
