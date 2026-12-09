using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Identity;
using Convai.Domain.Logging;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Diagnostics;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Audio;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Utilities;
using Convai.Runtime.Persistence;
using Convai.Runtime.Vision.Context;
using Convai.Domain.Types;
using UnityEngine;
using RtviSceneMetadata = Convai.Runtime.Protocol.Messages.SceneMetadata;
using ISessionPersistence = Convai.Domain.Abstractions.ISessionPersistence;
using ILogger = Convai.Domain.Logging.ILogger;

namespace Convai.Runtime.Room
{
    /// <summary>
    ///     Unity-facing room and audio component managed by <see cref="ConvaiManager" />.
    ///     Implements the scene-level room connection and room audio service contracts.
    /// </summary>
    public partial class ConvaiRoomManager : MonoBehaviour, IConvaiRoomConnectionService, IRoomSessionEvents,
        IConvaiRoomAudioService,
        IConvaiDynamicContextTransport, IInjectable<IConvaiRoomManagerDependencies>
    {
        #region IConvaiRoomAudioService Properties

        internal bool IsMicMuted => _audioRuntime?.IsMicMuted ?? false;

        /// <summary>Whether the last microphone start succeeded and no stop has run since.</summary>
        internal bool IsListening { get; private set; }

        #endregion

        /// <summary>The published microphone's level, behind <c>ConvaiAudio.MicrophoneLevel</c>.</summary>
        internal float MicrophoneLevel => _roomAudioRuntimeAdapter?.MicrophoneLevel ?? 0f;

        /// <summary>Behind <c>ConvaiAudio.IsMicrophoneLevelAvailable</c>.</summary>
        internal bool IsMicrophoneLevelAvailable => _roomAudioRuntimeAdapter?.IsMicrophoneLevelAvailable ?? false;

        internal bool RequiresUserGestureForAudio =>
            _transportProvider?.Capabilities.RequiresUserGestureForAudio ?? false;

        internal bool IsAudioPlaybackActive
        {
            get
            {
                IRealtimeTransport transport = TryGetTransport();
                return transport == null || transport.IsAudioPlaybackActive;
            }
        }

        internal bool CanEnableAudioPlayback
        {
            get
            {
                IRealtimeTransport transport = TryGetTransport();
                return transport == null || transport.CanEnableAudio();
            }
        }

        internal void EnableAudioPlayback()
        {
            IRealtimeTransport transport = TryGetTransport();
            transport?.EnableAudio();
        }

        /// <summary>
        ///     Enables audio playback and immediately attempts to start microphone capture.
        ///     Useful for WebGL permission flows driven by a single user gesture. In a text-only session
        ///     (<see cref="IsMicrophoneAllowed" /> false) it only enables playback.
        /// </summary>
        internal void EnableAudioAndStartListening()
        {
            EnableAudioPlayback();
            // A text-only session still needs the gesture for the character's voice, but has no
            // microphone to start; asking for one would only report a failure nobody requested.
            if (!IsMicrophoneAllowed)
                return;

            IgnoreTextOnlyRefusalAsync(StartListeningAsync().AsTask()).Forget("StartListeningAsync");
        }

        /// <summary>
        ///     Completes for a start refused because the session is text-only: that is the answer to a choice
        ///     the application made, not a fault, and is only noted for debugging. Other faults pass through.
        /// </summary>
        private static async Task IgnoreTextOnlyRefusalAsync(Task listening)
        {
            try
            {
                await listening;
            }
            catch (ConvaiOperationException ex) when (ex.Code == Convai.Domain.Errors.SessionErrorCodes.AudioMicNotAllowed)
            {
                ConvaiLogger.Debug("StartListeningAsync did not open the microphone: the session is text-only.",
                    LogCategory.SDK);
            }
        }

        #region Serialized Fields

        // No [Header] on any field in this component, and deliberately so: Unity draws a header
        // wherever the field is drawn, and every field here is drawn by ConvaiRoomManagerEditor
        // inside a section that has already named the group. The headers rendered a second, bolder
        // caption underneath the real one — "Dynamic Vision Context" under its own group caption,
        // "Inline Reconnect Defaults" in the middle of Reconnect. Grouping is the inspector's job here.

        [field: SerializeField]
        [field: Tooltip("Room endpoint.")]
        public ConvaiServerEndpoint ServerEndpoint { get; private set; } = ConvaiServerEndpoint.Connect;

        /// <summary>Gets a value indicating whether the manager connects automatically on <see cref="Start" />.</summary>
        [field: SerializeField]
        [field:
            Tooltip(
                "Connects the room on Start. If no character is active then, connects once when the first one " +
                "appears. Turn off for manual connection.")]
        public bool ConnectOnStart { get; private set; } = true;

        [SerializeField]
        [Tooltip(
            "Advanced room-level turn-taking, microphone startup, and initial STT defaults.")]
        private TurnTakingOptions _turnTakingOptions = TurnTakingOptions.CreateHandsFreeDefault();

        [SerializeField]
        [Tooltip(
            "Advanced backend user voice activity detection defaults.")]
        private UserVadSettings _userVadSettings = UserVadSettings.CreateDefault();

        [SerializeField]
        [Tooltip("Vision mode. On connects with video, publishes the camera and sends vision config; Off connects audio only with backend vision disabled.")]
        private ConvaiVisionContextMode _visionContextMode = ConvaiVisionContextMode.Off;

        [SerializeField] [Tooltip("Backend frame sampling settings for dynamic context vision.")]
        private ConvaiVisionInputSettings _visionInputSettings = ConvaiVisionInputSettings.CreateDefault();

        [SerializeField] [Tooltip("Backend respond-mode policy for vision triggers, dynamic-context updates, Narrative Design triggers and scene metadata.")]
        private ConvaiRespondModeSettings _respondModes = ConvaiRespondModeSettings.CreateDefault();

        [SerializeField] [Tooltip("Keyboard key used by the built-in push-to-talk flow for this scene.")]
        private KeyCode _pushToTalkKey = KeyCode.T;

        [SerializeField]
        [Min(0f)]
        [Tooltip(
            "How long a room can be rejoined before forcing a fresh room.")]
        private float _roomRejoinTtlSeconds = 60f;

        [SerializeField]
        [Tooltip("How session resume behaves on reconnect.")]
        private ResumePolicy _resumePolicy = ResumePolicy.ResumeIfPossible;

        [SerializeField]
        [Tooltip("Whether the agent should spawn again when rejoining an existing room.")]
        private bool _spawnAgentOnRejoin = true;

        [SerializeField] [Min(0)] [Tooltip("How long ConnectAsync waits for Start() before timing out.")]
        private int _startWaitTimeoutMs = 5000;

        [SerializeField]
        [Min(0f)]
        [Tooltip("Delay before starting the microphone after a successful connection.")]
        private float _autoMicStartDelaySeconds = 0.5f;

        /// <summary>
        ///     When true, the connect request sends debug=true so the backend enables RTVI metrics for this session
        ///     (debug/analytics).
        /// </summary>
        [field: SerializeField]
        [field:
            Tooltip(
                "Enable debug mode: backend will enable RTVI metrics for this session. Use for debugging or analytics; leave off in production.")]
        public bool Debug { get; internal set; }

        // These fields must always be serialized to maintain consistent serialization layout across platforms.
        // They are read/written only in ConvaiRoomManager.Editor.cs (editor-only partial).
#pragma warning disable CS0414 // assigned but never read — used in editor partial class
        [SerializeField] [HideInInspector]
        private ConvaiConnectionType _lastValidatedConnectionType = ConvaiConnectionType.Audio;
#pragma warning restore CS0414

        [SerializeField] [HideInInspector] private bool _visionSetupPrompted;

        // _visionSetupQueued is declared in ConvaiRoomManager.Editor.cs (editor-only partial)

        #endregion

        #region Public Properties

        private string ResolvedCoreServerBaseURL
        {
            get
            {
                return TryGetRuntimeCredentials(out RuntimeCredentials credentials)
                    ? credentials.CoreServerUrl
                    : ConvaiSettings.Instance?.ServerUrl;
            }
        }

        /// <summary>
        ///     Gets the full Core Server URL with the endpoint path appended.
        /// </summary>
        public string CoreServerURL => ServerEndpoint.BuildUrl(ResolvedCoreServerBaseURL);

        /// <summary>Non-secret application-owned account label for session isolation. Never supply an API key or token.</summary>
        [field: SerializeField]
        public string SessionResumeDeveloperNamespace { get; set; }

        /// <summary>Gets the connection type the vision mode resolves to: Video when vision is On, Audio otherwise.</summary>
        public ConvaiConnectionType EffectiveConnectionType =>
            EffectiveVisionContextEnabled ? ConvaiConnectionType.Video : ConvaiConnectionType.Audio;

        /// <summary>Gets the vision mode. A stored value other than On reads as Off.</summary>
        public ConvaiVisionContextMode EffectiveVisionContextMode =>
            EffectiveVisionContextEnabled ? ConvaiVisionContextMode.On : ConvaiVisionContextMode.Off;

        /// <summary>Gets whether vision is On: a Video connection that sends the vision config on connect.</summary>
        public bool EffectiveVisionContextEnabled => _visionContextMode == ConvaiVisionContextMode.On;

        /// <summary>Gets a copy of the vision frame-sampling settings.</summary>
        public ConvaiVisionInputSettings EffectiveVisionInputSettings =>
            _visionInputSettings?.Clone() ?? ConvaiVisionInputSettings.CreateDefault();

        /// <summary>Gets a copy of the per-lane respond-mode defaults.</summary>
        public ConvaiRespondModeSettings EffectiveRespondModes =>
            _respondModes?.Clone() ?? ConvaiRespondModeSettings.CreateDefault();

        public KeyCode PushToTalkKey => _pushToTalkKey;

        public TurnTakingOptions EffectiveTurnTakingOptions =>
            _turnTakingOptions?.Clone() ?? TurnTakingOptions.CreateHandsFreeDefault();

        public UserVadSettings EffectiveUserVadSettings =>
            _userVadSettings?.Clone() ?? UserVadSettings.CreateDefault();

        public string EffectiveVideoTrackName => ResolveVideoTrackName();

        public string EffectiveReconnectPolicyDescription
        {
            get
            {
                if (!_isInjected)
                    return CreateReconnectPolicy().ToString();

                return (ConnectionRuntime.ReconnectPolicy ?? ReconnectPolicy.Default).ToString();
            }
        }

        internal RoomVisionInputConfig CreateEffectiveVisionInputConfig() =>
            EffectiveVisionContextEnabled ? EffectiveVisionInputSettings.ToRoomVisionInputConfig() : null;

        // Sent even when dynamic vision is disabled: most lanes govern plain dynamic-context features.
        internal RoomRespondModesConfig CreateEffectiveRespondModes() =>
            EffectiveRespondModes.ToRoomRespondModesConfig();

        private ReconnectPolicy CreateReconnectPolicy() =>
            new(
                _roomRejoinTtlSeconds,
                _resumePolicy,
                _spawnAgentOnRejoin,
                _startWaitTimeoutMs,
                _autoMicStartDelaySeconds);

        private bool TryGetRuntimeCredentials(out RuntimeCredentials credentials)
        {
            credentials = default;
            if (_credentialProvider == null)
                return false;

            string apiKey = _credentialProvider.CurrentCredential;
            string serverUrl = _credentialProvider.GetServerUrl();
            if (string.IsNullOrEmpty(apiKey))
                return false;

            credentials = new RuntimeCredentials(apiKey, serverUrl);
            return true;
        }

        /// <summary>Gets the current player agent, when available.</summary>
        public IConvaiPlayerAgent Player { get; private set; }

        /// <summary>Gets the list of discovered scene character agents.</summary>
        public IReadOnlyList<IConvaiCharacterAgent> CharacterList => _characterList;

        public int ConnectAttemptCount => _roomConnectionRuntimeAdapter?.ConnectAttemptCount ?? 0;

        public int ReconnectCount => _roomConnectionRuntimeAdapter?.ReconnectCount ?? 0;

        public string LastSessionErrorCode => _roomConnectionRuntimeAdapter?.LastSessionErrorCode ?? string.Empty;
        public string LastSessionErrorMessage => _roomConnectionRuntimeAdapter?.LastSessionErrorMessage ?? string.Empty;
        public DateTime? LastSuccessfulConnectionUtc => _roomConnectionRuntimeAdapter?.LastSuccessfulConnectionUtc;

        public string LastOwnershipRebindOutcome => _lastOwnershipRebindOutcome ?? string.Empty;
        public string CurrentRoomName => _convaiRoomController?.RoomName ?? string.Empty;
        public string CurrentSessionId => _convaiRoomController?.SessionID ?? string.Empty;
        public string CurrentCharacterSessionId => _convaiRoomController?.CharacterSessionID ?? string.Empty;

        /// <summary>
        ///     The end-user ID the service confirmed for the current room, or empty when not connected. It is the
        ///     identity Convai stores memories under; treat it as user data and don't log it.
        /// </summary>
        public string CurrentEndUserId => _convaiRoomController?.ResolvedEndUserId ?? string.Empty;

        /// <summary>Whether long-term memory runs for the current room, as the service reported on connect.</summary>
        public LongTermMemoryStatus CurrentLongTermMemoryStatus =>
            ToLongTermMemoryStatus((_convaiRoomController as IRoomDetailsStateTarget)?.ResolvedMemoryStatus);

        internal static LongTermMemoryStatus ToLongTermMemoryStatus(string memoryStatus) =>
            memoryStatus?.Trim().ToLowerInvariant() switch
            {
                "active" => LongTermMemoryStatus.Active,
                RoomDetailsStateApplier.MemorySkippedNoEndUserStatus => LongTermMemoryStatus.SkippedNoEndUser,
                _ => LongTermMemoryStatus.NotReported
            };
        public string RoomControllerTypeName => _convaiRoomController?.GetType().Name ?? string.Empty;
        public string TransportTypeName => TryGetTransport()?.GetType().Name ?? string.Empty;
        internal TransportState? CurrentTransportState => TryGetTransport()?.State;

        private IConvaiCharacterAgent _activeCharacter;
        private List<IConvaiCharacterAgent> _characterList;

        #endregion

        #region IConvaiRoomConnectionService Events

        /// <inheritdoc cref="IRoomSessionEvents.Connected" />
        internal event Action Connected;

        /// <inheritdoc cref="IRoomSessionEvents.OnSessionStateChanged" />
        internal event Action<SessionStateChanged> OnSessionStateChanged;

        event Action IRoomSessionEvents.Connected
        {
            add => Connected += value;
            remove => Connected -= value;
        }

        event Action<SessionStateChanged> IRoomSessionEvents.OnSessionStateChanged
        {
            add => OnSessionStateChanged += value;
            remove => OnSessionStateChanged -= value;
        }

        /// <inheritdoc />
        public event Action<ConversationInputMode> ConversationInputModeChanged;

        #endregion

        #region IConvaiRoomAudioService Events

        internal event Action<bool> MicMuteChanged;

        internal event Action<string, bool> RemoteAudioEnabledChanged;

        #endregion

        #region IConvaiRoomConnectionService Properties

        /// <inheritdoc />
        /// <remarks>A group conversation room is audio only, so vision publishing stays off in it.</remarks>
        public ConvaiConnectionType ConnectionType =>
            IsGroupConversationRoom ? ConvaiConnectionType.Audio : EffectiveConnectionType;

        // Internal so scene code reads ConvaiManager.ConversationAvailability or ConvaiCharacter.SessionState.
        internal SessionState CurrentState => _roomConnectionRuntimeAdapter?.CurrentState ?? SessionState.Disconnected;

        internal bool IsConnected => _roomConnectionRuntimeAdapter?.IsConnected ?? false;

        internal bool HasRoomDetails => _convaiRoomController?.HasRoomDetails ?? false;

        SessionState IConvaiRoomConnectionService.CurrentState => CurrentState;

        bool IConvaiRoomConnectionService.IsConnected => IsConnected;

        bool IConvaiRoomConnectionService.HasRoomDetails => HasRoomDetails;

        /// <inheritdoc />
        public bool HasPendingOwnershipReconnect { get; private set; }

        /// <summary>Behind <c>ConvaiManager.IsAwaitingReply</c>.</summary>
        internal bool IsAwaitingReply => _awaitingReplyTracker?.IsAwaiting ?? false;

        /// <summary>Behind <c>ConvaiManager.ConnectionQuality</c>.</summary>
        internal ConnectionQuality ConnectionQuality => ConnectionQualityTracker.Quality;

        /// <summary>Raised on the main thread when <see cref="ConnectionQuality" /> changes.</summary>
        internal event Action<ConnectionQuality> ConnectionQualityChanged;

        /// <inheritdoc />
        public ConversationInputMode ActiveConversationInputMode =>
            _roomConnectionRuntimeAdapter?.ActiveConversationInputMode ?? EffectiveTurnTakingOptions.Mode;

        /// <inheritdoc />
        /// <remarks>
        ///     Returns the platform-agnostic room facade. On native platforms, this wraps LiveKit.Room.
        ///     On WebGL, this wraps the browser-based room implementation.
        ///     Use this property instead of accessing LiveKit.Room directly for cross-platform compatibility.
        /// </remarks>
        public IRoomFacade CurrentRoom
        {
            get
            {
                if (_convaiRoomController?.CurrentRoom != null) return _convaiRoomController.CurrentRoom;
                return null;
            }
        }

        internal RTVIHandler RtvHandler => _convaiRoomController?.RTVIHandler;

        /// <inheritdoc cref="IConvaiRoomConnectionService.SendNarrativeTrigger" />
        internal IConvaiOperation<ServerCommandResult> SendNarrativeTrigger(IConvaiCharacterAgent character,
            ConvaiNarrativeTriggerRequest request)
        {
            // A default request, made without SavedTrigger, InlineEvent or ScriptedSpeech, names no field to send.
            if (request.WireFieldName == null || RefuseInGroupConversation(GroupConversationCommand.NarrativeTrigger))
                return Unsent("trigger-message", ServerCommandStatus.Refused, character);

            // Never repeated: its answer waits on the narrative service, so a slow answer is not a lost trigger.
            return SendCommand(character, new RTVITriggerMessage(request),
                request.Mode == ConvaiNarrativeTriggerMode.SavedTrigger ? request.WireFieldValue : null,
                safeToRepeat: false);
        }

        /// <inheritdoc cref="IConvaiRoomConnectionService.UpdateSceneMetadata" />
        internal IConvaiOperation<ServerCommandResult> UpdateSceneMetadata(IConvaiCharacterAgent character,
            IReadOnlyList<RtviSceneMetadata> sceneMetadata)
        {
            if (sceneMetadata == null) return Unsent("update-scene-metadata", ServerCommandStatus.Refused, character);

            List<RtviSceneMetadata> payload =
                sceneMetadata as List<RtviSceneMetadata> ?? new List<RtviSceneMetadata>(sceneMetadata);
            WarnTargetOnlyInGroupConversation(GroupConversationCommand.SceneMetadata, character);
            // Never repeated: outside the silent respond mode it starts or interrupts a reply, so its answer can be
            // slow, and a second copy would do that again.
            return SendCommand(character, new RTVIUpdateSceneMetadata(payload), null, safeToRepeat: false);
        }

        IConvaiOperation<ServerCommandResult> IConvaiDynamicContextTransport.SendDynamicContext(
            IConvaiCharacterAgent character, ConvaiDynamicContextUpdate update)
        {
            if (update == null) return Unsent("context-update", ServerCommandStatus.Refused, character);

            // In a group conversation context reaches any member, target or not, and never makes anyone speak.
            GroupConversationSession group = GroupConversationSession;
            if (group != null && group.TryGetMembershipIdByCharacterId(character?.CharacterId, out string membershipId))
                return SendCharacterContext(group, membershipId, character, WithKeptInitialContext(membershipId, update));

            // Until the group session starts, context is held: it would reach only the target, and could make it
            // speak. The session's start sends what each member kept.
            if (group == null && IsGroupConversationRoom)
                return Unsent("context-update", ServerCommandStatus.NotConnected, character,
                    GroupConversationStartingReason);

            // The server answers a repeated update id without applying the update again.
            return SendCommand(character, new RTVIUpdateDynamicContext(update), update.UpdateId,
                safeToRepeat: !string.IsNullOrEmpty(update.UpdateId));
        }

        /// <inheritdoc cref="IConvaiRoomConnectionService.UpdateTemplateKeys" />
        internal IConvaiOperation<ServerCommandResult> UpdateTemplateKeys(IConvaiCharacterAgent character,
            Dictionary<string, string> templateKeys)
        {
            if (templateKeys == null) return Unsent("update-template-keys", ServerCommandStatus.Refused, character);

            WarnTargetOnlyInGroupConversation(GroupConversationCommand.TemplateKeys, character);
            return SendCommand(character, new RTVIUpdateTemplateKeys(templateKeys), null, safeToRepeat: true);
        }

        /// <inheritdoc cref="IConvaiRoomConnectionService.SetTtsEnabled" />
        /// <remarks>Refused in a group conversation, where it would reach only the conversation target.</remarks>
        internal IConvaiOperation<ServerCommandResult> SetTtsEnabled(bool ttsEnabled) =>
            RefuseInGroupConversation(GroupConversationCommand.TtsToggle)
                ? Unsent("tts-toggle", ServerCommandStatus.Refused, null, "unsupported_in_group_conversation")
                : SendCommand(null, new RTVITtsToggle(ttsEnabled), null, safeToRepeat: false);

        /// <summary>Mutes or unmutes server-side speech-to-text for an input-mode switch.</summary>
        /// <remarks>
        ///     Refused in a group conversation, where push-to-talk alone opens and closes speech recognition. An
        ///     unmute can be answered after the answer timeout, so Unanswered does not mean it was not applied.
        /// </remarks>
        internal IConvaiOperation<ServerCommandResult> SetSttMuted(bool muted) =>
            RefuseInGroupConversation(GroupConversationCommand.SttToggle)
                ? Unsent("stt-toggle", ServerCommandStatus.Refused, null, "unsupported_in_group_conversation")
                : SendCommand(null, new RTVISttToggle(muted), null, safeToRepeat: false);

        /// <inheritdoc cref="IConvaiRoomConnectionService.InterruptBot" />
        internal IConvaiOperation<ServerCommandResult> InterruptBot()
            => SendInterruption(BargeInTrigger.Manual, requireActivePlayback: false);

        private IConvaiOperation<ServerCommandResult> SendInterruption(BargeInTrigger trigger,
            bool requireActivePlayback)
        {
            const string type = "interrupt-bot";
            // In a group conversation interrupt-bot stops only the target; a push-to-talk press stops everyone.
            if (IsGroupConversationRoom)
            {
                if (!_groupConversationInterruptWarned)
                {
                    _groupConversationInterruptWarned = true;
                    _logger?.Warning("interrupt-bot is not sent in a group conversation: use push-to-talk; " +
                                     "interrupt-bot reaches only the target.");
                }

                return Unsent(type, ServerCommandStatus.Refused, null, "unsupported_in_group_conversation");
            }

            if (RtvHandler == null || !IsConnected) return Unsent(type, ServerCommandStatus.NotConnected, null);
            if (requireActivePlayback && !(_bargeInCoordinator?.HasActivePlayback ?? false))
                return Unsent(type, ServerCommandStatus.Refused, null, "no_active_playback");

            // Only the conversation target's actor acts on an interrupt; with no target there is nothing to stop.
            if (!TryRouteCommand(CurrentMultiCharacterSession, null, out _))
                return Unsent(type, ServerCommandStatus.NotTarget, null);

            _clientLatencyMetricsCollector?.RecordBargeInMarker(
                BargeInMarker.Create(BargeInMarkerStage.InterruptRequested, trigger));
            _bargeInCoordinator?.ObserveInterruptRequested();
            _bargeInCoordinator?.Commit(trigger);
            IConvaiOperation<ServerCommandResult> sent =
                SendCommand(null, new RTVIInterruptBot(), null, safeToRepeat: false);
            _clientLatencyMetricsCollector?.RecordBargeInMarker(
                BargeInMarker.Create(BargeInMarkerStage.InterruptSent, trigger));
            return sent;
        }

        /// <summary>Ends the active hands-free turn during an input-mode switch.</summary>
        /// <remarks>Refused in a group conversation, where push-to-talk alone opens and closes speech recognition.</remarks>
        internal IConvaiOperation<ServerCommandResult> ForceUserStoppedSpeaking()
        {
            if (RefuseInGroupConversation(GroupConversationCommand.ForceUserStoppedSpeaking))
                return Unsent("force-user-stopped-speaking", ServerCommandStatus.Refused, null,
                    "unsupported_in_group_conversation");

            // The server repeats the envelope id as the answer's stop_id.
            var message = new RTVIForceUserStoppedSpeaking();
            return SendCommand(null, message, message.Id, safeToRepeat: false);
        }

        /// <inheritdoc cref="IConvaiRoomConnectionService.ResetIdleTimer" />
        internal IConvaiOperation<ServerCommandResult> ResetIdleTimer() =>
            SendCommand(null, new RTVIResetIdleTimer(), null, safeToRepeat: false);

        /// <inheritdoc cref="IConvaiRoomConnectionService.RequestVisionStatusAsync" />
        internal IConvaiOperation<ServerCommandResult> RequestVisionStatusAsync(string updateId = null)
        {
            var message = new RTVIVisionStatus(updateId);
            return SendCommand(null, message, message.Id, safeToRepeat: false);
        }

        /// <inheritdoc cref="IConvaiRoomConnectionService.TriggerVisionAsync" />
        internal IConvaiOperation<ServerCommandResult> TriggerVisionAsync(ConvaiVisionTriggerRequest request)
        {
            if (RefuseInGroupConversation(GroupConversationCommand.VisionTrigger))
                return Unsent("vision-trigger", ServerCommandStatus.Refused, null, "unsupported_in_group_conversation");
            var message = new RTVIVisionTrigger(request);
            return SendCommand(null, message, message.Id, safeToRepeat: false);
        }

        /// <inheritdoc cref="IConvaiRoomConnectionService.UpdateRespondModeAsync" />
        /// <remarks>Refused in a group conversation, where it would reach only the conversation target.</remarks>
        internal IConvaiOperation<ServerCommandResult> UpdateRespondModeAsync(ConvaiRespondModeLane lane,
            ConvaiRespondMode mode, string updateId = null)
        {
            if (RefuseInGroupConversation(GroupConversationCommand.RespondModeUpdate))
                return Unsent("respond-mode-update", ServerCommandStatus.Refused, null, "unsupported_in_group_conversation");
            return SendCommand(null, new RTVIRespondModeUpdate(lane, mode, updateId), lane.ToWireString(),
                safeToRepeat: true);
        }

        IConvaiOperation<ServerCommandResult> IConvaiRoomConnectionService.SendNarrativeTrigger(
            IConvaiCharacterAgent character, ConvaiNarrativeTriggerRequest request) =>
            SendNarrativeTrigger(character, request);

        IConvaiOperation<ServerCommandResult> IConvaiRoomConnectionService.UpdateSceneMetadata(
            IConvaiCharacterAgent character, IReadOnlyList<RtviSceneMetadata> sceneMetadata) =>
            UpdateSceneMetadata(character, sceneMetadata);

        IConvaiOperation<ServerCommandResult> IConvaiRoomConnectionService.UpdateTemplateKeys(
            IConvaiCharacterAgent character, Dictionary<string, string> templateKeys) =>
            UpdateTemplateKeys(character, templateKeys);

        IConvaiOperation<ServerCommandResult> IConvaiRoomConnectionService.SetTtsEnabled(bool ttsEnabled) =>
            SetTtsEnabled(ttsEnabled);

        IConvaiOperation<ServerCommandResult> IConvaiRoomConnectionService.InterruptBot() => InterruptBot();

        IConvaiOperation<ServerCommandResult> IConvaiRoomConnectionService.ResetIdleTimer() => ResetIdleTimer();

        IConvaiOperation<ServerCommandResult> IConvaiRoomConnectionService.RequestVisionStatusAsync(string updateId) =>
            RequestVisionStatusAsync(updateId);

        IConvaiOperation<ServerCommandResult> IConvaiRoomConnectionService.TriggerVisionAsync(
            ConvaiVisionTriggerRequest request) => TriggerVisionAsync(request);

        IConvaiOperation<ServerCommandResult> IConvaiRoomConnectionService.UpdateRespondModeAsync(
            ConvaiRespondModeLane lane, ConvaiRespondMode mode, string updateId) =>
            UpdateRespondModeAsync(lane, mode, updateId);

        /// <summary>
        ///     Where a command for <paramref name="character" /> goes; <c>null</c> means whoever the conversation target
        ///     is. A room without a roster broadcasts (<paramref name="destinations" /> null). A roster room addresses
        ///     the target's seat, and has nowhere to send while the character is not the target or the target is
        ///     changing.
        /// </summary>
        internal static bool TryRouteCommand(MultiCharacterRoomSession session, IConvaiCharacterAgent character,
            out string[] destinations)
        {
            destinations = null;
            if (session == null) return true;
            if (!session.TryGetRoutedIdentity(character, out string identity)) return false;

            destinations = new[] { identity };
            return true;
        }

        /// <summary>
        ///     Whether <paramref name="characterId" /> is the character the player is talking to. Without a roster
        ///     every character is. In a roster room only the character in the target's seat is, and none while the
        ///     room has no target or its target is a seat this client does not know: none of this client's
        ///     characters hears the player then.
        /// </summary>
        internal static bool IsConversationTarget(MultiCharacterRoomSession session, string characterId)
        {
            if (session == null) return true;
            CharacterRoomMembership target = session.FindByMembershipId(session.ActiveMembershipId);
            return target != null && string.Equals(target.CharacterId, characterId, StringComparison.Ordinal);
        }

        /// <summary>
        ///     Sends a command to <paramref name="character" />, or with <c>null</c> to the conversation, which in a
        ///     roster room only the target's actor applies, and completes with the server's answer. It is not sent, and
        ///     completes at once, when the room is not connected, when in a multi-character room the character is not
        ///     the conversation target, or when it is over LiveKit's data limit. <paramref name="safeToRepeat" /> sends
        ///     it once more when no answer comes: only for a command the server applies once however often it arrives.
        /// </summary>
        private IConvaiOperation<ServerCommandResult> SendCommand(IConvaiCharacterAgent character,
            RTVISendMessageBase message, string key, bool safeToRepeat)
        {
            RTVIHandler handler = RtvHandler;
            if (handler == null || !IsConnected)
                return Unsent(message.Type, ServerCommandStatus.NotConnected, character);
            MultiCharacterRoomSession session = CurrentMultiCharacterSession;
            if (!TryRouteCommand(session, character, out string[] destinations))
                return Unsent(message.Type, ServerCommandStatus.NotTarget, character);
            if (!handler.TryPrepare(message, out byte[] bytes))
                return Unsent(message.Type, ServerCommandStatus.Refused, character);
            // Room-scoped commands still belong to the seat they were routed to.
            CharacterRoomMembership recipient = destinations?.Length == 1
                ? session?.Resolve(null, destinations[0], null)
                : null;
            string answeringCharacterId = character?.CharacterId ?? recipient?.CharacterId;
            // The same bytes, not the caller's objects as they are by then, and only while this room still routes
            // to the character.
            Func<bool> resend = safeToRepeat ? () => Resend(handler, character, message, bytes) : null;
            IConvaiOperation<ServerCommandResult> operation = ConvaiOperation<ServerCommandResult>.FromTask(handler.TrackCommand(
                message.Type,
                recipient?.ParticipantId ?? handler.ResolvePttParticipant(answeringCharacterId),
                answeringCharacterId,
                key,
                resend));
            handler.SendPrepared(message, bytes, destinations);
            return operation;
        }

        private bool Resend(RTVIHandler handler, IConvaiCharacterAgent character, RTVISendMessageBase message,
            byte[] bytes)
        {
            if (!ReferenceEquals(RtvHandler, handler) || !IsConnected ||
                !TryRouteCommand(CurrentMultiCharacterSession, character, out string[] destinations))
                return false;

            handler.SendPrepared(message, bytes, destinations);
            return true;
        }

        private static IConvaiOperation<ServerCommandResult> Unsent(string commandType, ServerCommandStatus status,
            IConvaiCharacterAgent character, string reason = null) =>
            ConvaiOperation<ServerCommandResult>.Succeeded(
                new ServerCommandResult(commandType, status, reason, characterId: character?.CharacterId));

        #endregion

        #region Private Fields

        private RemoteAudioPreferenceManager _remoteAudioPreferences;

        private AudioTrackManager _audioTrackManager;

        private IConvaiRoomController _convaiRoomController;
        private ILogger _logger;
        private IConvaiRoomControllerFactory _controllerFactory;
        private IMicrophoneSourceFactory _microphoneSourceFactory;
        private AwaitingReplyTracker _awaitingReplyTracker;
        private LocalConnectionQualityTracker _connectionQualityTracker;
        private VoiceProcessingPreparation _voiceProcessingPreparation;
        private ITransportProvider _transportProvider;

        private IRealtimeTransport TryGetTransport() => _convaiRoomController?.Transport;

        private PlayerSessionAdapter _playerSession;
        private ICredentialProvider _credentialProvider;
        private IEndUserIdentityProvider _endUserIdentityProvider;
        private IEndUserMetadataProvider _endUserMetadataProvider;
        private readonly MutableEndUserContextProvider _mutableEndUserContextProvider = new();

        private IEventHub _eventHub;
        private IRoomOwnershipProvider _roomOwnershipProvider;
        private SubscriptionToken _characterReadyToken;
        private SubscriptionToken _characterReadySignalToken;
        private SubscriptionToken _characterReadyWithdrawnToken;
        private SubscriptionToken _characterSpeechStateToken;
        private SubscriptionToken _characterTurnCompletedToken;
        private SubscriptionToken _characterSpokenLineToken;
        private SubscriptionToken _lipSyncPackedDataToken;
        private SubscriptionToken _clientVoiceActivityStateToken;
        private SubscriptionToken _playerSpeakingStateToken;
        private SubscriptionToken _serverCommandResultToken;
        private SubscriptionToken _sessionEndingToken;
        private SubscriptionToken _rtviMetricsToken;
        private SessionEndingReceived? _pendingServerSessionEnd;
        private ISessionPersistence _sessionPersistence;

        private string _pendingOwnershipRequestedCharacterId;
        private RoomSessionLifecycle _sessionLifecycle;
        private RoomCharacterLifecycleCoordinator _characterLifecycleCoordinator;
        private RoomControllerEventBinder _roomControllerEventBinder;
        private ClientLatencyMetricsCollector _clientLatencyMetricsCollector;
        private BargeInCoordinator _bargeInCoordinator;
        private IConvaiRuntimeSettingsService _runtimeSettingsService;
        private IMicrophoneDeviceService _microphoneDeviceService;
        private string _lastOwnershipRebindOutcome;

        private bool _isInjected;

        // The same adapter as _roomAudioRuntimeAdapter in a composed room; tests put a fake here alone.
        private IRoomAudioRuntimeAdapter _audioRuntime;
        private RoomDisconnectRuntimeAdapter _roomDisconnectRuntimeAdapter;
        private RoomConnectionRuntimeAdapter _roomConnectionRuntimeAdapter;
        private RoomAudioRuntimeAdapter _roomAudioRuntimeAdapter;
        private readonly RoomCompositionService _roomCompositionService = new();
        private readonly SemaphoreSlim _conversationInputModeTransitionGate = new(1, 1);
        private Coroutine _autoStartMicrophoneCoroutine;
        private bool _autoStartMicrophoneCompleted;
        private bool _autoStartMicrophonePending;
        private int _autoStartMicrophoneRequestId;
        private bool _conversationInputModeTransitionInProgress;

        #endregion

        #region Unity

        /// <summary>
        ///     Keeps the microphone level gate from hearing the characters this room is playing.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         This component owns both the audio adapter and the track manager that knows which
        ///         characters are audible, and it is the main thread — which is the only thread that
        ///         answer may be asked on. One property read per frame while a microphone is open,
        ///         and nothing at all when there is none.
        ///     </para>
        /// </remarks>
        private void Update()
        {
            _roomAudioRuntimeAdapter?.RefreshMicrophoneEchoSuppression();
            _awaitingReplyTracker?.Tick();
            RetryGroupContextSeeds(UnityEngine.Time.unscaledTimeAsDouble);
            if (!_groupConversationSessionSimulated) GroupConversationSession?.Tick();
        }

        #endregion

        #region Coordinators

        public IRoomConnectionCoordinator ConnectionCoordinator { get; private set; }

        public IAgentRegistry AgentRegistry { get; private set; }

        public MultiCharacterRoomSession CurrentMultiCharacterSession =>
            (AgentRegistry as IMultiCharacterSessionRegistry)?.CurrentMultiCharacterSession;

        #endregion

        #region Public Methods

        /// <remarks>
        ///     Typed injection entrypoint used by the runtime host.
        /// </remarks>
        void IInjectable<IConvaiRoomManagerDependencies>.
            InjectDependencies(IConvaiRoomManagerDependencies dependencies) =>
            InjectDependencies(dependencies);

        internal void InjectDependencies(IConvaiRoomManagerDependencies dependencies)
        {
            if (dependencies == null) throw new ArgumentNullException(nameof(dependencies));
            RequireDependency(dependencies.EventHub, nameof(dependencies.EventHub));
            RequireDependency(dependencies.AgentRegistry, nameof(dependencies.AgentRegistry));
            RequireDependency(dependencies.Logger, nameof(dependencies.Logger));
            RequireDependency(dependencies.SessionPersistence, nameof(dependencies.SessionPersistence));
            RequireDependency(dependencies.CredentialProvider, nameof(dependencies.CredentialProvider));
            RequireDependency(dependencies.SessionStateMachine, nameof(dependencies.SessionStateMachine));

            DetachMicrophoneAccessGate();
            _transportProvider = dependencies.TransportProvider;
            AttachMicrophoneAccessGate();
            AgentRegistry = dependencies.AgentRegistry;
            _eventHub = dependencies.EventHub;
            _logger = dependencies.Logger.WithSource(nameof(ConvaiRoomManager), LogCategory.Transport);
            _runtimeSettingsService = dependencies.RuntimeSettingsService;
            _microphoneDeviceService = dependencies.MicrophoneDeviceService;
            _roomOwnershipProvider = dependencies.RoomOwnershipProvider;
            _sessionPersistence = dependencies.SessionPersistence;
            _credentialProvider = dependencies.CredentialProvider;
            UpdateEndUserContextProviders(
                dependencies.EndUserIdentityProvider,
                dependencies.EndUserMetadataProvider);

            if (_transportProvider != null)
            {
                _controllerFactory = _transportProvider.CreateRoomControllerFactory();
                _microphoneSourceFactory = _transportProvider.CreateMicrophoneFactory();
            }

            _lastOwnershipRebindOutcome = null;
            ComposeConnectionRuntime(dependencies);

            AttachRuntimeEventBridges();
            _isInjected = true;
            ConvaiLogger.Debug("Dependencies injected via typed bundle", LogCategory.SDK);
        }

        private static void RequireDependency(object dependency, string name)
        {
            if (dependency == null)
                throw new InvalidOperationException(
                    $"{nameof(ConvaiRoomManager)} requires {name}; inject dependencies through ConvaiManager.");
        }

        internal void UpdateEndUserContextProviders(
            IEndUserIdentityProvider identityProvider,
            IEndUserMetadataProvider metadataProvider)
        {
            _mutableEndUserContextProvider.SetProviders(identityProvider, metadataProvider);
            _endUserIdentityProvider = _mutableEndUserContextProvider;
            _endUserMetadataProvider = _mutableEndUserContextProvider;
            _roomConnectionRuntimeAdapter?.SetEndUserContextProviders(
                _endUserIdentityProvider, _endUserMetadataProvider);
        }

        /// <summary>
        ///     Configures the reconnect policy. Call before any connection attempts.
        /// </summary>
        public void SetReconnectPolicy(ReconnectPolicy policy)
        {
            ConnectionRuntime.SetReconnectPolicy(policy);
            ConvaiLogger.Debug($"Reconnect policy set: {policy}", LogCategory.SDK);
        }

        private void AttachRuntimeEventBridges()
        {
            if (_remoteAudioPreferences != null)
                _remoteAudioPreferences.RemoteAudioEnabledChanged += OnRemoteAudioPreferenceChanged;

            if (_characterReadyToken == default && _eventHub != null)
                _characterReadyToken = _eventHub.Subscribe<CharacterReady>(HandleCharacterReadyEvent);

            // Immediate: the handler raises CharacterReady in the same call that read the signal.
            if (_characterReadySignalToken == default && _eventHub != null)
            {
                _characterReadySignalToken = _eventHub.Subscribe<CharacterReadySignalled>(
                    signal => _characterLifecycleCoordinator?.HandleReadySignal(signal),
                    EventDeliveryPolicy.Immediate);
            }

            if (_characterReadyWithdrawnToken == default && _eventHub != null)
            {
                _characterReadyWithdrawnToken = _eventHub.Subscribe<CharacterReadyWithdrawn>(
                    withdrawn => _characterLifecycleCoordinator?.HandleReadyWithdrawn(withdrawn),
                    EventDeliveryPolicy.Immediate);
            }

            if (_characterSpeechStateToken == default && _eventHub != null)
            {
                _characterSpeechStateToken =
                    _eventHub.Subscribe<CharacterSpeechStateChanged>(HandleCharacterSpeechEvidence);
            }

            if (_characterTurnCompletedToken == default && _eventHub != null)
            {
                _characterTurnCompletedToken = _eventHub.Subscribe<CharacterTurnCompleted>(
                    completion => _bargeInCoordinator?.ObserveTurnCompleted(completion));
            }

            if (_characterSpokenLineToken == default && _eventHub != null)
                _characterSpokenLineToken = _eventHub.Subscribe<CharacterSpokenLine>(HandleCharacterSpokenLineEvidence);

            if (_lipSyncPackedDataToken == default && _eventHub != null)
                _lipSyncPackedDataToken = _eventHub.Subscribe<LipSyncPackedDataReceived>(HandleLipSyncEvidence);

            if (_playerSpeakingStateToken == default && _eventHub != null)
            {
                _playerSpeakingStateToken =
                    _eventHub.Subscribe<PlayerSpeakingStateChanged>(HandlePlayerSpeakingEvidence);
            }

            if (_clientVoiceActivityStateToken == default && _eventHub != null)
            {
                _clientVoiceActivityStateToken =
                    _eventHub.Subscribe<ClientVoiceActivityStateChanged>(HandleClientVoiceActivity);
            }

            if (_serverCommandResultToken == default && _eventHub != null)
            {
                _serverCommandResultToken =
                    _eventHub.Subscribe<ServerCommandResultReceived>(HandleServerCommandResult);
            }

            if (_sessionEndingToken == default && _eventHub != null)
                _sessionEndingToken = _eventHub.Subscribe<SessionEndingReceived>(HandleSessionEnding);

            if (_rtviMetricsToken == default && _eventHub != null)
                _rtviMetricsToken = _eventHub.Subscribe<RtviMetricsReceived>(HandleRtviMetrics);

            AwaitingReply.Attach(_eventHub);
        }

        private AwaitingReplyTracker AwaitingReply =>
            _awaitingReplyTracker ??= new AwaitingReplyTracker(
                () => Time.realtimeSinceStartupAsDouble,
                ResolveReplyTargetCharacterId,
                () => CharacterResponseState.LatestTurnNumber);

        // The character whose reply answers the player: the room's conversation target in a
        // multi-character room, the one character otherwise. Null while a room has settled on none, and in a group
        // conversation, where the server chooses who answers: any member's reply does.
        private string ResolveReplyTargetCharacterId()
        {
            if (IsGroupConversationRoom) return null;

            MultiCharacterRoomSession session = CurrentMultiCharacterSession;
            if (session != null)
                return session.FindByMembershipId(session.ActiveMembershipId)?.Character?.CharacterId;

            return _activeCharacter?.CharacterId;
        }

        private void DetachRuntimeEventBridges()
        {
            _awaitingReplyTracker?.Detach();

            if (_remoteAudioPreferences != null)
                _remoteAudioPreferences.RemoteAudioEnabledChanged -= OnRemoteAudioPreferenceChanged;

            if (_characterReadyToken != default && _eventHub != null)
            {
                _eventHub.Unsubscribe(_characterReadyToken);
                _characterReadyToken = default;
            }

            if (_characterReadySignalToken != default && _eventHub != null)
            {
                _eventHub.Unsubscribe(_characterReadySignalToken);
                _characterReadySignalToken = default;
            }

            if (_characterReadyWithdrawnToken != default && _eventHub != null)
            {
                _eventHub.Unsubscribe(_characterReadyWithdrawnToken);
                _characterReadyWithdrawnToken = default;
            }

            if (_characterSpeechStateToken != default && _eventHub != null)
            {
                _eventHub.Unsubscribe(_characterSpeechStateToken);
                _characterSpeechStateToken = default;
            }

            if (_characterTurnCompletedToken != default && _eventHub != null)
            {
                _eventHub.Unsubscribe(_characterTurnCompletedToken);
                _characterTurnCompletedToken = default;
            }

            if (_characterSpokenLineToken != default && _eventHub != null)
            {
                _eventHub.Unsubscribe(_characterSpokenLineToken);
                _characterSpokenLineToken = default;
            }

            if (_lipSyncPackedDataToken != default && _eventHub != null)
            {
                _eventHub.Unsubscribe(_lipSyncPackedDataToken);
                _lipSyncPackedDataToken = default;
            }

            if (_playerSpeakingStateToken != default && _eventHub != null)
            {
                _eventHub.Unsubscribe(_playerSpeakingStateToken);
                _playerSpeakingStateToken = default;
            }

            if (_clientVoiceActivityStateToken != default && _eventHub != null)
            {
                _eventHub.Unsubscribe(_clientVoiceActivityStateToken);
                _clientVoiceActivityStateToken = default;
            }

            if (_serverCommandResultToken != default && _eventHub != null)
            {
                _eventHub.Unsubscribe(_serverCommandResultToken);
                _serverCommandResultToken = default;
            }

            if (_sessionEndingToken != default && _eventHub != null)
            {
                _eventHub.Unsubscribe(_sessionEndingToken);
                _sessionEndingToken = default;
            }

            if (_rtviMetricsToken != default && _eventHub != null)
            {
                _eventHub.Unsubscribe(_rtviMetricsToken);
                _rtviMetricsToken = default;
            }
        }

        #endregion
    }
}
