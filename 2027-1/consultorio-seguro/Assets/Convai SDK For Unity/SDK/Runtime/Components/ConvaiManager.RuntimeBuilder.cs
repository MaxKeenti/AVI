using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Identity;
using Convai.Domain.Logging;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Core;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.Modules;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Permissions;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;
using UnityEngine;

namespace Convai.Runtime.Components
{
    /// <summary>
    ///     ConvaiManager partial: runtime pause reasons, application background policy and session controls.
    /// </summary>
    public partial class ConvaiManager
    {
        private IEndUserIdentityProvider _endUserIdentityProvider;
        private IEndUserMetadataProvider _endUserMetadataProvider;
        private readonly Dictionary<string, bool> _backgroundCharacterMuteStates = new();
        private readonly Dictionary<IConvaiCharacterAgent, PausedCharacterAudioState> _pausedCharacterAudioStates = new();
        private readonly HashSet<RuntimePauseReason> _timelinePauseReasons = new();
        private readonly SemaphoreSlim _sessionLifecycleGate = new(1, 1);
        private RuntimeBackgroundPolicy _backgroundPolicy = RuntimeBackgroundPolicy.PauseTimeline;
        private RuntimeBackgroundPolicy _effectiveBackgroundPolicy = RuntimeBackgroundPolicy.PauseTimeline;
        private RuntimePauseReason _activeBackgroundReason = RuntimePauseReason.ApplicationBackground;
        private bool _hasRunInBackgroundSnapshot;
        private bool _hasTranscriptPresentationSnapshot;
        private bool _isApplicationBackgrounded;
        private bool _previousRunInBackground;
        private bool _previousTranscriptPresentationEnabled;

        private sealed class PausedCharacterAudioState
        {
            public AudioSource Source;
            public bool ShouldResume;
        }

        internal ConvaiRuntime ConvaiRuntime => _host?.Runtime;

        internal IReadOnlyList<IConvaiModule> Modules => _host?.Modules;

        /// <summary>The configured application background policy.</summary>
        public RuntimeBackgroundPolicy BackgroundPolicy => _backgroundPolicy;

        /// <summary>The policy currently applied after platform fallbacks.</summary>
        public RuntimeBackgroundPolicy EffectiveBackgroundPolicy => _effectiveBackgroundPolicy;

        /// <summary>Whether Unity has reported that the application is currently backgrounded.</summary>
        public bool IsApplicationBackgrounded => _isApplicationBackgrounded;

        /// <summary>Whether Convai runtime modules are currently paused.</summary>
        public bool IsRuntimePaused => ConvaiRuntime?.State == RuntimeState.Paused;

        /// <summary>
        ///     Raised with the current pause reasons whenever one is added or removed. Modules are paused for the
        ///     first reason and resumed after the last; this also reports the changes in between.
        /// </summary>
        internal event Action<IReadOnlyCollection<RuntimePauseReason>> TimelinePauseReasonsChanged;

        private async Task StartRuntimeAsync()
        {
            try
            {
                await _host.StartRuntimeAsync();

                // Subscribe to facade events after runtime starts (events now flowing)
                _host?.EnsureFacades(_roomManager);
                SubscribeToFacadeEvents();

                ConvaiLogger.Debug("ConvaiRuntime started.", LogCategory.Bootstrap);
            }
            catch (OperationCanceledException) when (_isTearingDown)
            {
            }
            catch (Exception ex)
            {
                ConvaiLogger.Exception(
                    new InvalidOperationException("Failed to start the Convai runtime.", ex),
                    LogCategory.Bootstrap);
            }
        }

        /// <summary>
        ///     Changes the policy used for subsequent application focus/background transitions.
        ///     If the application is already backgrounded, the new policy is applied immediately.
        /// </summary>
        public IConvaiOperation<Unit> SetBackgroundPolicyAsync(
            RuntimeBackgroundPolicy policy,
            CancellationToken cancellationToken = default) =>
            ConvaiOperation<Unit>.FromTask(SetBackgroundPolicyAsyncCore(policy, cancellationToken));

        /// <summary>
        ///     Pauses local audio, shipped transcript presentation, and runtime modules while keeping the room connected.
        /// </summary>
        public IConvaiOperation<Unit> PauseAsync(CancellationToken cancellationToken = default) =>
            ConvaiOperation<Unit>.FromTask(SetTimelinePauseAsync(
                RuntimePauseReason.UserRequested,
                true,
                cancellationToken));

        /// <summary>Resumes a pause requested through <see cref="PauseAsync" />.</summary>
        public IConvaiOperation<Unit> ResumeAsync(CancellationToken cancellationToken = default) =>
            ConvaiOperation<Unit>.FromTask(SetTimelinePauseAsync(
                RuntimePauseReason.UserRequested,
                false,
                cancellationToken));

        /// <summary>
        ///     Performs an explicit disconnect/connect cycle using the configured reconnect and session-resume policy.
        /// </summary>
        public IConvaiOperation<RoomSession> ReconnectAsync(CancellationToken cancellationToken = default) =>
            ConvaiOperation<RoomSession>.FromTask(ReconnectAsyncCore(cancellationToken));

        /// <summary>
        ///     Sends reset-idle-timer for the current connected room and completes with the server's answer.
        ///     <see cref="ServerCommandResult.WasSent" /> on the result tells whether it went out.
        /// </summary>
        public IConvaiOperation<ServerCommandResult> ResetIdleTimer()
        {
            IConvaiOperation<ServerCommandResult> sent =
                _roomManager != null ? _roomManager.ResetIdleTimer() : NotConnected("reset-idle-timer");
            if (ServerCommandResult.UnsentStatus(sent) == null) ClearIdleDeadline();
            return sent;
        }

        /// <summary>
        ///     Turns the character's server-side speech on or off and completes with the server's answer. The
        ///     server can answer after the answer timeout, while a voice provider starts, so
        ///     <see cref="ServerCommandStatus.Unanswered" /> means unknown, not refused.
        /// </summary>
        /// <remarks>
        ///     Refused locally when not connected and in a group conversation. The server refuses it in a
        ///     session whose pipeline has no text-to-speech or native voice output.
        /// </remarks>
        public IConvaiOperation<ServerCommandResult> SetTtsEnabled(bool ttsEnabled) =>
            _roomManager != null ? _roomManager.SetTtsEnabled(ttsEnabled) : NotConnected("tts-toggle");

        /// <summary>
        ///     Stops the character's current reply and completes with the server's answer. Not sent in a group
        ///     conversation (<see cref="ServerCommandStatus.Refused" />), where it would stop only the conversation
        ///     target; a push-to-talk press stops everyone.
        /// </summary>
        public IConvaiOperation<ServerCommandResult> InterruptBot() =>
            _roomManager != null ? _roomManager.InterruptBot() : NotConnected("interrupt-bot");

        /// <summary>
        ///     True from the moment a player finishes a turn until the reply to it starts: the "thinking"
        ///     moment an interface shows between the player's last word and the character's first.
        ///     <c>Events.OnAwaitingReplyChanged</c> reports every change.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The reply is the first one the character the player is talking to (the conversation
        ///         target, or the only character) opens after the player's turn began, followed by its
        ///         <c>TurnId</c>. In a multi-character room, another character's reply does not answer the
        ///         turn, and neither it nor that character's no-reply notice, flagged input, error or usage
        ///         limit ends the wait.
        ///     </para>
        ///     <para>
        ///         For speech, the wait starts once the turn has a non-empty final transcript and the player
        ///         has finished: not at a pause mid-sentence while they are still speaking, and not while a
        ///         push-to-talk button is held. A typed message starts it when it is sent. A silent capture
        ///         never starts it, and if the reply has already started, neither does anything else.
        ///     </para>
        ///     <para>
        ///         It ends when the reply first speaks or completes (a reply with character speech turned
        ///         off, and one the SDK closed, complete too); when the character answers with no reply or
        ///         the input is flagged; on a non-recoverable server error or a usage limit (the errors that
        ///         also end a push-to-talk wait); when the session leaves
        ///         <see cref="SessionState.Connected" />; or after 30 seconds without any sign of the reply.
        ///         A tool the reply calls is such a sign, and the deadline is held while
        ///         it runs. The deadline is checked in the Room Manager's <c>Update</c>, so a disabled Room
        ///         Manager holds the wait until one of the other endings arrives. A player adding to an
        ///         unanswered turn does not restart it. Triggers and narrative events are not player turns.
        ///     </para>
        ///     <para>
        ///         This is not <c>ConvaiPushToTalkController.IsAwaitingTurnCompletion</c>, which covers the
        ///         whole character turn including its speech, nor the ConversationFlow module's
        ///         <c>Thinking</c> state, which is timed for animation and can outlast or undercut the
        ///         real wait.
        ///     </para>
        /// </remarks>
        public bool IsAwaitingReply => _roomManager != null && _roomManager.IsAwaitingReply;

        /// <summary>
        ///     How well the player's own connection to the room is carrying media right now, as the media
        ///     server judges it.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         For a "weak connection" indicator, or to explain a character that sounds choppy or
        ///         answers late. It is the player's link only, not the character's.
        ///     </para>
        ///     <para>
        ///         <see cref="Convai.Runtime.Networking.Connection.ConnectionQuality.Unknown" /> until the
        ///         session is connected and the server has sent its first judgement, which can take a few
        ///         seconds, and again once the session ends. <c>Events.OnConnectionQualityChanged</c> reports
        ///         every change.
        ///     </para>
        /// </remarks>
        public Convai.Runtime.Networking.Connection.ConnectionQuality ConnectionQuality =>
            _roomManager != null
                ? _roomManager.ConnectionQuality
                : Convai.Runtime.Networking.Connection.ConnectionQuality.Unknown;

        /// <summary>
        ///     Queries the backend's dynamic vision buffer and waits for the matching acknowledgement. Use a new id for
        ///     each fresh query: reusing an id returns Core's cached snapshot. Does not retry automatically.
        /// </summary>
        public IConvaiOperation<ServerCommandResult> RequestVisionStatusAsync(string updateId = null) =>
            _roomManager != null
                ? _roomManager.RequestVisionStatusAsync(updateId)
                : NotConnected("vision-status");

        /// <summary>
        ///     Asks the backend to attach buffered vision frames to a turn and waits for the matching acknowledgement.
        ///     A request without a respond mode uses the vision lane's respond mode, Silent unless changed. A
        ///     successful answer may still report a downgrade or no frames; read it with
        ///     <c>VisionContextTriggerReceived.Create</c>. Does not retry automatically. Group conversations refuse it.
        /// </summary>
        public IConvaiOperation<ServerCommandResult> TriggerVisionAsync(ConvaiVisionTriggerRequest request) =>
            _roomManager != null
                ? _roomManager.TriggerVisionAsync(request)
                : NotConnected("vision-trigger");

        /// <summary>
        ///     Changes one input lane's respond mode for the rest of the session and waits for the backend's
        ///     acknowledgement, whose Extras carry the applied mode and the lane snapshot. Group conversations refuse it.
        /// </summary>
        public IConvaiOperation<ServerCommandResult> UpdateRespondModeAsync(ConvaiRespondModeLane lane,
            ConvaiRespondMode mode, string updateId = null) =>
            _roomManager != null
                ? _roomManager.UpdateRespondModeAsync(lane, mode, updateId)
                : NotConnected("respond-mode-update");

        private static IConvaiOperation<ServerCommandResult> NotConnected(string commandType) =>
            ConvaiOperation<ServerCommandResult>.Succeeded(
                new ServerCommandResult(commandType, ServerCommandStatus.NotConnected));

        private async Task<Unit> SetBackgroundPolicyAsyncCore(
            RuntimeBackgroundPolicy policy,
            CancellationToken cancellationToken)
        {
            if (!Enum.IsDefined(typeof(RuntimeBackgroundPolicy), policy))
                throw new ArgumentOutOfRangeException(nameof(policy), policy, "Unknown background policy.");

            await ConvaiTimers.WaitAsync(_sessionLifecycleGate, cancellationToken);
            try
            {
                if (_backgroundPolicy == policy)
                    return Unit.Value;

                if (_isApplicationBackgrounded)
                    await ExitBackgroundPolicyAsync(cancellationToken);

                _backgroundPolicy = policy;
                _effectiveBackgroundPolicy = policy;

                if (_isApplicationBackgrounded)
                    await EnterBackgroundPolicyAsync(_activeBackgroundReason, cancellationToken);

                PublishBackgroundStateChanged(_activeBackgroundReason);
                return Unit.Value;
            }
            finally
            {
                _sessionLifecycleGate.Release();
            }
        }

        private async Task<Unit> SetTimelinePauseAsync(
            RuntimePauseReason reason,
            bool paused,
            CancellationToken cancellationToken)
        {
            await ConvaiTimers.WaitAsync(_sessionLifecycleGate, cancellationToken);
            try
            {
                if (paused)
                    await AddTimelinePauseReasonAsync(reason, cancellationToken);
                else
                    await RemoveTimelinePauseReasonAsync(reason, cancellationToken);

                return Unit.Value;
            }
            finally
            {
                _sessionLifecycleGate.Release();
            }
        }

        private async Task<RoomSession> ReconnectAsyncCore(CancellationToken cancellationToken)
        {
            if (_roomManager == null)
                throw new InvalidOperationException("ConvaiRoomManager is not available.");

            SessionState state = _roomManager.CurrentState;
            if (state is SessionState.Connecting or SessionState.Disconnecting)
                throw new InvalidOperationException($"Cannot reconnect while the session is {state}.");

            if (state != SessionState.Disconnected)
                await _roomManager.DisconnectAsync(cancellationToken: cancellationToken);

            return await _roomManager.ConnectAsync(cancellationToken);
        }

        private async Task ApplyApplicationBackgroundStateAsync(
            bool isBackgrounded,
            RuntimePauseReason reason,
            CancellationToken cancellationToken)
        {
            await ConvaiTimers.WaitAsync(_sessionLifecycleGate, cancellationToken);
            try
            {
                if (_isApplicationBackgrounded == isBackgrounded)
                    return;

                if (isBackgrounded)
                {
                    _isApplicationBackgrounded = true;
                    _activeBackgroundReason = reason;
                    await EnterBackgroundPolicyAsync(reason, cancellationToken);
                }
                else
                {
                    await ExitBackgroundPolicyAsync(cancellationToken);
                    _isApplicationBackgrounded = false;
                }

                PublishBackgroundStateChanged(reason);
            }
            finally
            {
                _sessionLifecycleGate.Release();
            }
        }

        private async Task EnterBackgroundPolicyAsync(
            RuntimePauseReason reason,
            CancellationToken cancellationToken)
        {
            _effectiveBackgroundPolicy = ResolveEffectiveBackgroundPolicy(
                _backgroundPolicy,
                ConvaiPlatform.IsBrowserPlayer);

            switch (_effectiveBackgroundPolicy)
            {
                case RuntimeBackgroundPolicy.PauseTimeline:
                    await AddTimelinePauseReasonAsync(reason, cancellationToken);
                    break;

                case RuntimeBackgroundPolicy.MuteButCatchUp:
                    RequestBackgroundExecution();
                    ApplyBackgroundCharacterMute();
                    break;

                default:
                    RequestBackgroundExecution();
                    break;
            }
        }

        private async Task ExitBackgroundPolicyAsync(CancellationToken cancellationToken)
        {
            switch (_effectiveBackgroundPolicy)
            {
                case RuntimeBackgroundPolicy.PauseTimeline:
                    await RemoveTimelinePauseReasonAsync(_activeBackgroundReason, cancellationToken);
                    break;

                case RuntimeBackgroundPolicy.MuteButCatchUp:
                    RestoreBackgroundCharacterMute();
                    RestoreBackgroundExecutionRequest();
                    break;

                default:
                    RestoreBackgroundExecutionRequest();
                    break;
            }

            _effectiveBackgroundPolicy = _backgroundPolicy;
        }

        private async Task AddTimelinePauseReasonAsync(
            RuntimePauseReason reason,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // A pause queued behind the gate must not land after OnDestroy restored the session state.
            if (_isTearingDown || !_timelinePauseReasons.Add(reason))
                return;

            TimelinePauseReasonsChanged?.Invoke(_timelinePauseReasons);
            if (_timelinePauseReasons.Count > 1)
                return;

            PauseCharacterAudioSources();

            _host?.EnsureFacades(_roomManager);
            if (_host?.Transcripts != null)
            {
                _previousTranscriptPresentationEnabled = _host.Transcripts.IsPresentationEnabled;
                _hasTranscriptPresentationSnapshot = true;
                _host.Transcripts.SetPresentationEnabled(false);
            }

            if (_host != null)
                await _host.PauseRuntimeAsync(reason);
        }

        private async Task RemoveTimelinePauseReasonAsync(
            RuntimePauseReason reason,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!_timelinePauseReasons.Remove(reason))
                return;

            TimelinePauseReasonsChanged?.Invoke(_timelinePauseReasons);
            if (_timelinePauseReasons.Count > 0)
                return;

            if (_host != null)
                await _host.ResumeRuntimeAsync();

            ResumeCharacterAudioSources();

            if (_hasTranscriptPresentationSnapshot)
            {
                _host?.Transcripts?.SetPresentationEnabled(_previousTranscriptPresentationEnabled);
                _hasTranscriptPresentationSnapshot = false;
            }
        }

        private void RequestBackgroundExecution()
        {
            if (!_hasRunInBackgroundSnapshot)
            {
                _previousRunInBackground = UnityEngine.Application.runInBackground;
                _hasRunInBackgroundSnapshot = true;
            }

            UnityEngine.Application.runInBackground = true;
        }

        private void RestoreBackgroundExecutionRequest()
        {
            if (!_hasRunInBackgroundSnapshot)
                return;

            UnityEngine.Application.runInBackground = _previousRunInBackground;
            _hasRunInBackgroundSnapshot = false;
        }

        private void ApplyBackgroundCharacterMute()
        {
            if (_roomManager == null || !TryGetAgentRegistry(out IAgentRegistry registry))
                return;

            foreach (IConvaiCharacterAgent character in registry.Characters)
            {
                string characterId = character?.CharacterId;
                if (string.IsNullOrWhiteSpace(characterId) || _backgroundCharacterMuteStates.ContainsKey(characterId))
                    continue;

                _backgroundCharacterMuteStates[characterId] = _roomManager.IsCharacterMuted(characterId);
                _roomManager.SetCharacterMuted(characterId, true);
            }
        }

        private void PauseCharacterAudioSources()
        {
            if (!TryGetAgentRegistry(out IAgentRegistry registry))
                return;

            foreach (IConvaiCharacterAgent character in registry.Characters)
            {
                if (!registry.TryGetAudioSource(character, out AudioSource source) || source == null)
                    continue;

                if (!_pausedCharacterAudioStates.TryGetValue(character, out PausedCharacterAudioState state) ||
                    state.Source != source)
                {
                    if (state?.Source != null && state.ShouldResume)
                        state.Source.UnPause();

                    state = new PausedCharacterAudioState { Source = source };
                    _pausedCharacterAudioStates[character] = state;
                }

                if (!source.isPlaying)
                    continue;

                state.ShouldResume = true;
                source.Pause();
            }
        }

        private void ResumeCharacterAudioSources()
        {
            foreach (PausedCharacterAudioState state in _pausedCharacterAudioStates.Values)
                if (state?.Source != null && state.ShouldResume)
                    state.Source.UnPause();

            _pausedCharacterAudioStates.Clear();
        }

        private void RestoreBackgroundCharacterMute()
        {
            if (_roomManager != null)
            {
                foreach (KeyValuePair<string, bool> entry in _backgroundCharacterMuteStates)
                    _roomManager.SetCharacterMuted(entry.Key, entry.Value);
            }

            _backgroundCharacterMuteStates.Clear();
        }

        internal static RuntimeBackgroundPolicy ResolveEffectiveBackgroundPolicy(
            RuntimeBackgroundPolicy requestedPolicy,
            bool isWebGl)
        {
            return isWebGl && requestedPolicy == RuntimeBackgroundPolicy.PauseTimeline
                ? RuntimeBackgroundPolicy.MuteButCatchUp
                : requestedPolicy;
        }

        private void PublishBackgroundStateChanged(RuntimePauseReason reason)
        {
            _host?.Events?.Hub.Publish(RuntimeBackgroundStateChanged.Create(
                _isApplicationBackgrounded,
                _backgroundPolicy,
                _effectiveBackgroundPolicy,
                reason));
        }

        private void RestoreSessionLifecycleState()
        {
            RestoreBackgroundCharacterMute();
            RestoreBackgroundExecutionRequest();
            ResumeCharacterAudioSources();

            if (_hasTranscriptPresentationSnapshot)
                _host?.Transcripts?.SetPresentationEnabled(_previousTranscriptPresentationEnabled);

            _hasTranscriptPresentationSnapshot = false;
            if (_timelinePauseReasons.Count > 0)
            {
                _timelinePauseReasons.Clear();
                TimelinePauseReasonsChanged?.Invoke(_timelinePauseReasons);
            }

            _isApplicationBackgrounded = false;
        }

        /// <summary>
        ///     The native or WebGL transport provider for the running platform, or null when its assembly is missing.
        ///     Also used where no manager exists to list microphones from the same factory the room uses.
        /// </summary>
        internal static ITransportProvider ResolvePlatformTransportProvider()
        {
            string typeName = ConvaiPlatform.IsBrowserPlayer
                ? "Convai.Transport.WebGL.WebGLTransportProvider, Convai.Transport.WebGL"
                : "Convai.Transport.Native.NativeTransportProvider, Convai.Transport.Native";
            var providerType = Type.GetType(typeName);
            if (providerType == null)
            {
                ConvaiLogger.Debug($"Transport provider type not found: {typeName}", LogCategory.Bootstrap);
                return null;
            }

            PropertyInfo instanceProp = providerType.GetProperty("Instance",
                BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
            return instanceProp?.GetValue(null) as ITransportProvider;
        }

        /// <summary>
        ///     Overrides the runtime end-user identity provider used for room connections.
        /// </summary>
        public void SetEndUserIdentityProvider(IEndUserIdentityProvider provider)
        {
            _endUserIdentityProvider = provider;
            _host?.SetEndUserIdentityProvider(provider);
        }

        /// <summary>
        ///     Overrides the runtime end-user metadata provider used for room connections.
        /// </summary>
        public void SetEndUserMetadataProvider(IEndUserMetadataProvider provider)
        {
            _endUserMetadataProvider = provider;
            _host?.SetEndUserMetadataProvider(provider);
        }
    }
}
