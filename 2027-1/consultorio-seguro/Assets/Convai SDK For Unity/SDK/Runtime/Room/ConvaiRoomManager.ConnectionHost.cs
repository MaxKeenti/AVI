using System.Collections.Generic;
using Convai.CoreApi;
using Convai.Runtime.Networking.Audio;
using Convai.Runtime.Networking.Connection;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Types;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;

namespace Convai.Runtime.Room
{
    public partial class ConvaiRoomManager
    {
        // The same interface is available before injection for runtime microphone and input-mode choices.
        // Injection rebinds infrastructure on the same owner, preserving runtime input choices.
        internal RoomConnectionRuntimeAdapter ConnectionRuntime => _roomConnectionRuntimeAdapter ??=
            new RoomConnectionRuntimeAdapter(new ConnectionSettings(this), host: new ConnectionHost(this));

        internal void BindConnection(IConvaiRoomController controller)
        {
            _convaiRoomController = controller;
            ConnectionRuntime.Bind(controller, _activeCharacter, _characterList, _playerSession, _audioTrackManager);
            _roomControllerEventBinder?.Attach(controller);
        }

        internal void SetConnectionRoster(IConvaiCharacterAgent activeCharacter, List<IConvaiCharacterAgent> characters)
        {
            _activeCharacter = activeCharacter;
            _characterList = characters;
            ConnectionRuntime.Bind(_convaiRoomController, activeCharacter, characters, _playerSession, _audioTrackManager);
        }

        private void ComposeConnectionRuntime(IConvaiRoomManagerDependencies dependencies)
        {
            (ConnectionCoordinator as System.IDisposable)?.Dispose();
            ConnectionRuntime.Initialize(dependencies);
            _roomConnectionRuntimeAdapter.SetEndUserContextProviders(_endUserIdentityProvider, _endUserMetadataProvider);
            _roomConnectionRuntimeAdapter.Bind(_convaiRoomController, _activeCharacter, _characterList,
                _playerSession, _audioTrackManager);
            _sessionLifecycle = _roomConnectionRuntimeAdapter.SessionLifecycle;
            _roomDisconnectRuntimeAdapter = _roomConnectionRuntimeAdapter.DisconnectRuntime;
            _remoteAudioPreferences = new RemoteAudioPreferenceManager(AgentRegistry, _logger);
            _characterLifecycleCoordinator = new RoomCharacterLifecycleCoordinator(
                () => CurrentState, () => CharacterList, () => AgentRegistry, () => _audioTrackManager,
                state => UpdateSessionState(state), scheduleRecoveryRecheck: ScheduleCharacterReadyRecoveryRecheck,
                publishCharacterReady: ready => _eventHub?.Publish(ready));
            _roomControllerEventBinder = new RoomControllerEventBinder(HandleUnexpectedRoomDisconnected,
                HandleRemoteAudioTrackSubscribed, HandleRemoteAudioTrackUnsubscribed);
            _roomAudioRuntimeAdapter = new RoomAudioRuntimeAdapter(
                () => _audioTrackManager, () => _convaiRoomController, () => _microphoneSourceFactory,
                factory => _microphoneSourceFactory = factory, () => _transportProvider,
                () => CurrentResolvedTurnTakingOptions,
                () => _runtimeSettingsService?.Current.PreferredMicrophoneDeviceId,
                () => _microphoneDeviceService, () => _eventHub, () => gameObject,
                () => _bargeInCoordinator?.IsReplyPaused ?? false, _logger, agentRegistry: AgentRegistry);
            _audioRuntime = _roomAudioRuntimeAdapter;
            IsListening = false;
            ConnectionCoordinator = new RoomConnectionCoordinator(_roomConnectionRuntimeAdapter, _logger);
        }

        // Only authored settings remain live here. In particular, the serialized auto-property backing
        // field for SessionResumeDeveloperNamespace and its runtime setter must retain their behavior.
        private sealed class ConnectionSettings : RoomConnectionSettings
        {
            private readonly ConvaiRoomManager _room;
            internal ConnectionSettings(ConvaiRoomManager room) => _room = room;
            public override ConvaiConnectionType ConnectionType => _room.EffectiveConnectionType;
            public override string CoreServerUrl => _room.CoreServerURL;
            public override string ResumeEnvironment => ConvaiSettings.Instance?.ApiEnvironment.ToString();
            public override string ResumeDeveloperNamespace => _room.SessionResumeDeveloperNamespace;
            public override TurnTakingOptions TurnTakingOptions => _room.EffectiveTurnTakingOptions;
            public override bool ConfiguredMicrophoneAllowed => _room._turnTakingOptions?.LocalAudioPolicy?.AllowMicrophone ?? true;
            public override UserVadSettings UserVadSettings => _room.EffectiveUserVadSettings;
            public override RoomVisionInputConfig VisionInputConfig => _room.CreateEffectiveVisionInputConfig();
            public override RoomRespondModesConfig RespondModes => _room.CreateEffectiveRespondModes();
            public override ReconnectPolicy ReconnectPolicy => _room.CreateReconnectPolicy();
        }

        private sealed class ConnectionHost : RoomConnectionHost
        {
            private readonly ConvaiRoomManager _room;
            internal ConnectionHost(ConvaiRoomManager room) => _room = room;
            public override bool CanConnect => _room.isActiveAndEnabled;
            public override bool PrepareConnection() => _room.PrepareOwnershipCompositionForNextConnect();
            public override void ResetBargeIn() => _room._bargeInCoordinator?.ResetForConnectionBoundary();
            public override void Connecting() => _room.DetachSimulatedGroupConversationSession(_room.GroupConversationSession);
            public override void StateChanged(SessionStateChanged change) => _room.HandleCoordinatorStateChanged(change);
            public override void JoinAttemptStarting(RoomConnectRequest options)
            {
                if (_room._characterLifecycleCoordinator != null)
                    _room._characterLifecycleCoordinator.JoinsRunningAgent = options?.MayJoinRunningAgent == true;
            }
            public override void ResetConnectionEffects() => _room.ResetConnectionScopedRuntimeState();
            public override void ObserveConnectedRoom() => _room.ObserveConversationTargetSession(_room.CurrentMultiCharacterSession);
            public override void RequestMicrophoneStart() => _room.RequestAutoStartMicrophone("room-connected");
            public override void StartGroupConversation() => _room.StartGroupConversationSession();
            public override void ConnectionFailed(ConnectionFailure failure) => _room.EndGroupConversationSession();
            public override void Disconnected() => _room._pendingServerSessionEnd = null;
            public override void PrepareVoiceProcessing(ResolvedTurnTakingOptions options)
            {
                _room._voiceProcessingPreparation ??= new VoiceProcessingPreparation(() => _room._microphoneSourceFactory);
                _room._voiceProcessingPreparation.Begin(options);
            }
            public override void ReleaseVoiceProcessing() => _room.ReleaseVoiceProcessingPreparation();
            public override void ConversationInputModeChanged(ConversationInputMode mode) =>
                _room.ConversationInputModeChanged?.Invoke(mode);
            public override void MicrophoneAllowedChanged(bool allowed) => _room.RaiseMicrophoneAllowedChanged(allowed);
        }
    }
}
