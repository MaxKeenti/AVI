using LogLevel = Convai.Domain.Logging.LogLevel;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Runtime.Actions;
using Convai.Runtime.Core.Async;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.Room;
using Convai.Shared.Actions;
using UnityEngine;

namespace Convai.Runtime.Components
{
    public partial class ConvaiCharacter : IConvaiDynamicContext
    {
        /// <summary>Default dynamic-context batching delay before staged updates are sent.</summary>
        public const float DynamicContextBatchDelaySeconds = 0.5f;
        private const float DynamicContextMaxBatchDelaySeconds = 3f;

        private readonly ConvaiDynamicContextTracker _dynamicContextTracker = new();
        // Runtime action changes sent and not yet committed, in send order: each commits once its answer and every
        // earlier one's have come.
        private readonly List<PendingRuntimeActionStateUpdate> _pendingRuntimeActionStateUpdates = new();
        private Coroutine _dynamicContextFlushCoroutine;
        private float _dynamicContextBatchWindowStartTime = -1f;
        private float _dynamicContextNextFlushTime = -1f;
        private long _dynamicContextUpdateSequence;
        private bool _warnedUncountedGroupConversationAcknowledgement;

        // Every client counts updates from one, and the server answers a repeated update id without applying the
        // update, so the id also names this character instance.
        private readonly string _dynamicContextUpdateScope = Guid.NewGuid().ToString("N").Substring(0, 8);

        private sealed class PendingRuntimeActionStateUpdate
        {
            public string UpdateId { get; set; }
            public ConvaiActionConfigPatch ActionConfig { get; set; }
            public bool ProjectsLocalTargets { get; set; }
            public string TopLevelAttentionObject { get; set; }
            public DateTime SentAtUtc { get; set; }

            /// <summary>How the update's send ended; null while it waits for its answer.</summary>
            public ServerCommandResult Answer { get; set; }
        }

        /// <summary>
        ///     Character-owned runtime surface for tracked dynamic context state and events.
        /// </summary>
        public IConvaiDynamicContext DynamicContext => this;

        private IConvaiDynamicContextTransport DynamicContextTransport => ConnectionService as IConvaiDynamicContextTransport;

        // Nothing is sent outside a conversation, or while the component is disabled.
        private bool CanSendDynamicContext => IsInConversation && isActiveAndEnabled;

        void IConvaiDynamicContext.SetState(
            string name,
            string value,
            ConvaiRespondMode reaction)
        {
            if (!TryValidateDynamicContextStateName(name) || !TryValidateDynamicContextStateValue(name, value)) return;

            if (_dynamicContextTracker.StageState(name, value, reaction))
                ScheduleDynamicContextFlush();
        }

        void IConvaiDynamicContext.SetStates(
            IReadOnlyDictionary<string, string> states,
            ConvaiRespondMode reaction)
        {
            if (states == null || states.Count == 0)
            {
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning($"[{_characterName}] Cannot set empty dynamic context states");
                return;
            }

            bool changed = false;
            foreach (KeyValuePair<string, string> state in states)
            {
                if (!TryValidateDynamicContextStateName(state.Key) ||
                    !TryValidateDynamicContextStateValue(state.Key, state.Value))
                    continue;

                changed |= _dynamicContextTracker.StageState(state.Key, state.Value, reaction);
            }

            if (changed) ScheduleDynamicContextFlush();
        }

        void IConvaiDynamicContext.AddEvent(string text, ConvaiRespondMode reaction)
        {
            if (!TryValidateDynamicContextEventText(text)) return;

            if (!_dynamicContextTracker.StageEvent(text, reaction)) return;

            if (_dynamicContextTracker.DroppedStagedEvents == 1 && Logger?.IsEnabled(LogLevel.Warning) == true)
                Logger?.Warning(
                    $"[{_characterName}] More than {ConvaiDynamicContextTracker.MaxStagedEvents} dynamic context " +
                    "events are waiting to be sent; the oldest are dropped.");
            ScheduleDynamicContextFlush();
        }

        void IConvaiDynamicContext.RemoveState(string name)
        {
            if (!TryValidateDynamicContextStateName(name)) return;

            if (_dynamicContextTracker.StageStateRemoval(name))
                ScheduleDynamicContextFlush();
        }

        void IConvaiDynamicContext.Reset(bool removeStatic)
        {
            _dynamicContextTracker.StageReset(removeStatic);
            ResetDynamicContextBatchTiming();
            ScheduleDynamicContextFlush();
        }

        void IConvaiDynamicContext.SetCurrentAttentionObject(
            object currentAttentionObject,
            ConvaiRespondMode reaction) =>
            StageDynamicContextAttentionObject(currentAttentionObject, reaction);

        void IConvaiDynamicContext.ClearCurrentAttentionObject(ConvaiRespondMode reaction) =>
            StageDynamicContextAttentionObject(string.Empty, reaction);

        void IConvaiDynamicContext.Flush() => FlushPendingContextUpdates();

        bool IConvaiDynamicContext.TryGetStateValue(string name, out string value)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                value = null;
                return false;
            }

            return _dynamicContextTracker.TryGetStateValue(name, out value);
        }

        bool IConvaiDynamicContext.Apply(ConvaiDynamicContextUpdate update)
        {
            if (!TryValidateRawDynamicContextUpdate(update)) return false;

            if (!IsInConversation)
            {
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                    $"[{_characterName}] Cannot apply raw dynamic context update: not in conversation");
                return false;
            }

            if (!isActiveAndEnabled)
            {
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                    $"[{_characterName}] Cannot apply raw dynamic context update: the character is disabled. " +
                    "Apply it again once it is enabled.");
                return false;
            }

            if (!TryPrepareRuntimeActionStateUpdate(
                    update,
                    out ConvaiDynamicContextUpdate preparedUpdate,
                    out ConvaiActionConfigReconciliation reconciliation,
                    out bool hasRuntimeActionState,
                    out string error))
            {
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                    $"[{_characterName}] Raw dynamic context update rejected (invalid_action_patch): {error}");
                return false;
            }

            // A raw update is not held: it stands apart from the tracked batch, and its action patch is reconciled
            // against the config as it is now.
            ServerCommandStatus? unsent = SendDynamicContextUpdate(preparedUpdate, "raw dynamic context update",
                out IConvaiOperation<ServerCommandResult> send);
            if (unsent == ServerCommandStatus.NotTarget && Logger?.IsEnabled(LogLevel.Warning) == true)
                Logger?.Warning(
                    $"[{_characterName}] Raw dynamic context update not sent: this character is not the " +
                    "conversation target. Apply it again once it is.");
            if (unsent != null) return false;

            if (hasRuntimeActionState)
                RegisterPendingRuntimeActionStateUpdate(preparedUpdate, reconciliation, send);
            return true;
        }

        private void StageDynamicContextAttentionObject(
            object currentAttentionObject,
            ConvaiRespondMode reaction)
        {
            if (currentAttentionObject == null)
            {
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                    $"[{_characterName}] Dynamic context attention object cannot be null");
                return;
            }

            // Attention is validated against the predicted config here, at stage time. Send any
            // staged runtime target registrations first so a target registered moments ago is part
            // of that prediction — otherwise setting attention to a just-registered target would be
            // rejected purely because its own sync had not left the batch window yet.
            FlushPendingActionConfigSync();

            bool predicted = TryBuildPredictedRuntimeActionConfig(out ConvaiActionConfig predictedConfig, out string error);

            // While the character cannot send (disabled, or not in conversation) its staged sync waits, and the
            // flush that sends this attention sends the sync first, so its targets count. One that would be
            // rejected does not.
            if (predicted && _hasPendingActionConfigSync && !CanSendDynamicContext &&
                ConvaiActionConfigPatchReconciler.TryReconcile(
                    predictedConfig,
                    BuildActionConfigWirePatch(),
                    null,
                    GetRuntimeActionDefinitionCatalog(),
                    out ConvaiActionConfigReconciliation withStagedSync,
                    out _))
                predictedConfig = withStagedSync.Snapshot;

            if (!predicted ||
                !ConvaiActionConfigPatchReconciler.TryReconcile(
                    predictedConfig,
                    null,
                    currentAttentionObject,
                    GetRuntimeActionDefinitionCatalog(),
                    out ConvaiActionConfigReconciliation reconciliation,
                    out error))
            {
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                    $"[{_characterName}] Dynamic context attention update rejected (invalid_attention): {error}");
                return;
            }

            _dynamicContextTracker.StageAttention(reconciliation.TopLevelAttentionObject, reaction);
            ScheduleDynamicContextFlush();
        }

        private void FlushPendingDynamicContext()
        {
            if (!CanSendDynamicContext) return;

            StopScheduledDynamicContextFlush();

            if (_dynamicContextTracker.HasPendingReset)
            {
                if (IsHeld(SendDynamicContextUpdate(
                        new ConvaiDynamicContextUpdate(
                            null,
                            ConvaiContextUpdateMode.Reset,
                            ConvaiRespondMode.Silent,
                            removeStatic: _dynamicContextTracker.PendingRemoveStatic,
                            updateId: CreateDynamicContextUpdateId()),
                        "pending dynamic context reset", out _)))
                    // Held, and so is everything staged after it.
                    return;

                _dynamicContextTracker.ClearPendingReset();
                ResetDynamicContextBatchTiming();
            }

            if (!_dynamicContextTracker.HasPendingBatch) return;

            ConvaiDynamicContextBatch batch = _dynamicContextTracker.BuildPendingBatch();
            ConvaiDynamicContextUpdate preparedUpdate;
            ConvaiActionConfigReconciliation reconciliation;
            bool hasRuntimeActionState;
            string error;
            while (!TryPrepareRuntimeActionStateUpdate(
                       new ConvaiDynamicContextUpdate(
                           batch.Text,
                           batch.Mode,
                           batch.Reaction,
                           currentAttentionObject: batch.HasAttention ? batch.AttentionObject : null,
                           updateId: CreateDynamicContextUpdateId()),
                       out preparedUpdate,
                       out reconciliation,
                       out hasRuntimeActionState,
                       out error))
            {
                if (!batch.HasAttention)
                {
                    if (Logger?.IsEnabled(LogLevel.Warning) == true)
                        Logger?.Warning(
                        $"[{_characterName}] Dynamic context batch rejected (invalid_action_patch): {error}");
                    return;
                }

                // Attention is checked when it is staged, but its target can be gone by the flush (removed, or
                // its sync still held). Drop the attention so the rest of the batch is not stuck behind it.
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                    $"[{_characterName}] Dynamic context attention dropped at send (invalid_attention): {error}");
                _dynamicContextTracker.DropPendingAttention();
                if (!_dynamicContextTracker.HasPendingBatch)
                {
                    ResetDynamicContextBatchTiming();
                    return;
                }

                batch = _dynamicContextTracker.BuildPendingBatch();
            }

            ServerCommandStatus? unsent = SendDynamicContextUpdate(preparedUpdate, "dynamic context batch",
                out IConvaiOperation<ServerCommandResult> send);
            if (unsent == null)
            {
                if (hasRuntimeActionState)
                    RegisterPendingRuntimeActionStateUpdate(preparedUpdate, reconciliation, send);
            }
            // A batch the connected room refused is dropped, so later changes are not merged into it.
            else if (IsHeld(unsent)) return;

            _dynamicContextTracker.ClearPendingBatch();
            ResetDynamicContextBatchTiming();
        }

        private void FlushPendingContextUpdates()
        {
            // Consume the shared batching window even when only action targets or scene metadata
            // changed. Otherwise its expired deadline makes every later registry mutation flush
            // synchronously, repeatedly copying the full config and its pending acknowledgements.
            StopScheduledDynamicContextFlush();
            ResetDynamicContextBatchTiming();
            // Registry sync first: it enters the pending runtime-action queue, so a same-flush
            // attention update reconciles against a predicted config that already contains the
            // freshly registered targets. Nothing is committed locally until each is acknowledged —
            // a discarded sync discards the attention update that depended on it.
            FlushPendingActionConfigSync();
            FlushPendingDynamicContext();
            FlushPendingSceneMetadata();
        }

        private void ScheduleDynamicContextFlush()
        {
            if (!CanSendDynamicContext) return;

            float now = Time.unscaledTime;
            if (_dynamicContextBatchWindowStartTime < 0f)
                _dynamicContextBatchWindowStartTime = now;

            float maxDeadline = _dynamicContextBatchWindowStartTime + DynamicContextMaxBatchDelaySeconds;
            _dynamicContextNextFlushTime = Mathf.Min(now + DynamicContextBatchDelaySeconds, maxDeadline);
            if (_dynamicContextFlushCoroutine != null) return;

            _dynamicContextFlushCoroutine = StartCoroutine(FlushDynamicContextAfterDelay());
        }

        private IEnumerator FlushDynamicContextAfterDelay()
        {
            while (true)
            {
                float remaining = _dynamicContextNextFlushTime - Time.unscaledTime;
                if (remaining <= 0f) break;

                yield return new WaitForSecondsRealtime(remaining);
            }

            _dynamicContextFlushCoroutine = null;
            FlushPendingContextUpdates();
        }

        // On enable: whatever waited while the character was disabled gets a fresh batching window.
        private void ResumeDynamicContextFlush()
        {
            if (_dynamicContextTracker.HasPendingReset || _dynamicContextTracker.HasPendingBatch ||
                _hasPendingActionConfigSync || _hasPendingSceneMetadataSync)
                ScheduleDynamicContextFlush();
        }

        private void StopScheduledDynamicContextFlush()
        {
            if (_dynamicContextFlushCoroutine == null) return;

            StopCoroutine(_dynamicContextFlushCoroutine);
            _dynamicContextFlushCoroutine = null;
        }

        private void ResetDynamicContextBatchTiming()
        {
            _dynamicContextBatchWindowStartTime = -1f;
            _dynamicContextNextFlushTime = -1f;
        }

        private string CreateDynamicContextUpdateId()
        {
            _dynamicContextUpdateSequence++;
            string characterId = string.IsNullOrWhiteSpace(CharacterId) ? "character" : CharacterId;
            return $"unity-{characterId}-{_dynamicContextUpdateScope}-{_dynamicContextUpdateSequence}";
        }

        // Null when the update went out, otherwise why not. send completes with the server's answer.
        private ServerCommandStatus? SendDynamicContextUpdate(ConvaiDynamicContextUpdate update, string purpose,
            out IConvaiOperation<ServerCommandResult> send)
        {
            send = null;
            IConvaiDynamicContextTransport transport = DynamicContextTransport;
            if (transport == null)
            {
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                    $"[{_characterName}] Dynamic context transport unavailable for {purpose}");
                return ServerCommandStatus.NotConnected;
            }

            send = transport.SendDynamicContext(this, update);
            ServerCommandStatus? unsent = ServerCommandResult.UnsentStatus(send);
            if (unsent != ServerCommandStatus.NotConnected) return unsent;

            // A group conversation holds context until its session starts, which sends it.
            if (send != null && send.AsTask().Result.Reason == ConvaiRoomManager.GroupConversationStartingReason)
            {
                if (Logger?.IsEnabled(LogLevel.Debug) == true)
                    Logger?.Debug($"[{_characterName}] Holding the {purpose} until the group conversation starts");
            }
            else if (Logger?.IsEnabled(LogLevel.Warning) == true)
                Logger?.Warning(
                $"[{_characterName}] Connection not ready for {purpose}");
            return unsent;
        }

        private bool TryValidateDynamicContextStateName(string name)
        {
            if (!string.IsNullOrWhiteSpace(name)) return true;

            if (Logger?.IsEnabled(LogLevel.Warning) == true)
                Logger?.Warning($"[{_characterName}] Dynamic context state name cannot be empty");
            return false;
        }

        private bool TryValidateDynamicContextStateValue(string name, string value)
        {
            if (value != null) return true;

            if (Logger?.IsEnabled(LogLevel.Warning) == true)
                Logger?.Warning(
                $"[{_characterName}] Dynamic context state '{name}' cannot use a null value");
            return false;
        }

        private bool TryValidateDynamicContextEventText(string text)
        {
            if (!string.IsNullOrWhiteSpace(text)) return true;

            if (Logger?.IsEnabled(LogLevel.Warning) == true)
                Logger?.Warning($"[{_characterName}] Dynamic context event text cannot be empty");
            return false;
        }

        private bool TryValidateRawDynamicContextUpdate(ConvaiDynamicContextUpdate update)
        {
            if (update == null)
            {
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                    $"[ConvaiCharacter] [{_characterName}] Raw dynamic context update cannot be null");
                return false;
            }

            if (update.Mode == ConvaiContextUpdateMode.Reset ||
                update.Text != null ||
                update.ActionConfig != null ||
                update.CurrentAttentionObject != null)
                return true;

            if (Logger?.IsEnabled(LogLevel.Warning) == true)
                Logger?.Warning(
                $"[ConvaiCharacter] [{_characterName}] Raw dynamic context updates require text, action_config, current_attention_object, or Reset mode");
            return false;
        }

        private bool TryPrepareRuntimeActionStateUpdate(
            ConvaiDynamicContextUpdate update,
            out ConvaiDynamicContextUpdate preparedUpdate,
            out ConvaiActionConfigReconciliation reconciliation,
            out bool hasRuntimeActionState,
            out string error)
        {
            preparedUpdate = update;
            reconciliation = default;
            error = string.Empty;
            hasRuntimeActionState = update.ActionConfig != null || update.CurrentAttentionObject != null;
            if (!hasRuntimeActionState)
                return true;

            if (!TryBuildPredictedRuntimeActionConfig(out ConvaiActionConfig predictedConfig, out error))
                return false;

            if (!ConvaiActionConfigPatchReconciler.TryReconcile(
                    predictedConfig,
                    update.ActionConfig,
                    update.CurrentAttentionObject,
                    GetRuntimeActionDefinitionCatalog(),
                    out reconciliation,
                    out error))
                return false;

            string updateId = string.IsNullOrWhiteSpace(update.UpdateId)
                ? CreateDynamicContextUpdateId()
                : update.UpdateId.Trim();
            for (int i = 0; i < _pendingRuntimeActionStateUpdates.Count; i++)
            {
                if (!string.Equals(
                        _pendingRuntimeActionStateUpdates[i].UpdateId,
                        updateId,
                        StringComparison.Ordinal))
                    continue;

                error = $"update_id '{updateId}' already has a pending runtime action mutation";
                return false;
            }

            preparedUpdate = update.WithRuntimeActionState(
                reconciliation.TopLevelAttentionObject,
                updateId,
                reconciliation.Patch);
            return true;
        }

        private bool TryBuildPredictedRuntimeActionConfig(
            out ConvaiActionConfig predictedConfig,
            out string error)
        {
            // Server-shared state only: local-only lookup aids (scene target components, groups,
            // GameObject bindings) must never leak into what we predict the backend knows.
            predictedConfig = GetServerSharedActionConfig()?.Clone() ?? new ConvaiActionConfig();
            error = string.Empty;
            for (int i = 0; i < _pendingRuntimeActionStateUpdates.Count; i++)
            {
                PendingRuntimeActionStateUpdate pending = _pendingRuntimeActionStateUpdates[i];
                if (ConvaiActionConfigPatchReconciler.TryReconcile(
                        predictedConfig,
                        pending.ActionConfig,
                        pending.TopLevelAttentionObject,
                        GetRuntimeActionDefinitionCatalog(),
                        out ConvaiActionConfigReconciliation reconciliation,
                        out error))
                {
                    predictedConfig = reconciliation.Snapshot;
                    continue;
                }

                error = $"pending update '{pending.UpdateId}' cannot be reconciled: {error}";
                return false;
            }

            return true;
        }

        /// <summary>
        ///     Editor-only friend-assembly seam for previewing the same reconciliation used by send
        ///     and ACK commit. Does not send or mutate runtime state.
        /// </summary>
        internal bool TryPreviewRuntimeActionStateUpdate(
            ConvaiActionConfigPatch actionConfig,
            object topLevelAttentionObject,
            out ConvaiActionConfig predictedConfig,
            out string error)
        {
            predictedConfig = null;
            if (!TryBuildPredictedRuntimeActionConfig(out ConvaiActionConfig current, out error))
                return false;

            if (!ConvaiActionConfigPatchReconciler.TryReconcile(
                    current,
                    actionConfig,
                    topLevelAttentionObject,
                    GetRuntimeActionDefinitionCatalog(),
                    out ConvaiActionConfigReconciliation reconciliation,
                    out error))
                return false;

            predictedConfig = reconciliation.Snapshot.Clone();
            return true;
        }

        /// <summary>Returns a detached snapshot for editor diagnostics.</summary>
        internal IReadOnlyList<ConvaiRuntimeActionUpdateDebugInfo> GetPendingRuntimeActionUpdateDebugInfo()
        {
            if (_pendingRuntimeActionStateUpdates.Count == 0)
                return Array.Empty<ConvaiRuntimeActionUpdateDebugInfo>();

            var snapshot = new List<ConvaiRuntimeActionUpdateDebugInfo>(
                _pendingRuntimeActionStateUpdates.Count);
            for (int i = 0; i < _pendingRuntimeActionStateUpdates.Count; i++)
            {
                PendingRuntimeActionStateUpdate pending = _pendingRuntimeActionStateUpdates[i];
                snapshot.Add(new ConvaiRuntimeActionUpdateDebugInfo(
                    pending.UpdateId,
                    pending.SentAtUtc,
                    pending.ActionConfig != null,
                    pending.TopLevelAttentionObject != null,
                    pending.Answer != null,
                    pending.Answer?.Status.ToString() ?? string.Empty));
            }

            return snapshot;
        }

        private void RegisterPendingRuntimeActionStateUpdate(
            ConvaiDynamicContextUpdate preparedUpdate,
            ConvaiActionConfigReconciliation reconciliation,
            IConvaiOperation<ServerCommandResult> send,
            bool projectsLocalTargets = false)
        {
            var pending = new PendingRuntimeActionStateUpdate
            {
                UpdateId = preparedUpdate.UpdateId,
                ActionConfig = reconciliation.Patch?.Clone(),
                ProjectsLocalTargets = projectsLocalTargets,
                TopLevelAttentionObject = reconciliation.TopLevelAttentionObject,
                SentAtUtc = DateTime.UtcNow
            };
            _pendingRuntimeActionStateUpdates.Add(pending);
            AwaitRuntimeActionStateAnswerAsync(pending, send).Forget("Runtime action update answer");
        }

        // The send's operation always completes: with the server's answer, or Unanswered once its wait runs out or the
        // connection closes. It resumes on the main thread.
        private async Task AwaitRuntimeActionStateAnswerAsync(PendingRuntimeActionStateUpdate pending,
            IConvaiOperation<ServerCommandResult> send)
        {
            ServerCommandResult answer;
            try
            {
                answer = await send.AsTask();
            }
            catch (Exception)
            {
                // A cancelled or faulted send must not hold every later change behind it.
                answer = new ServerCommandResult("context-update", ServerCommandStatus.Unanswered);
            }

            // Cleared on disable or disconnect, or the character is gone.
            if (this == null || !_pendingRuntimeActionStateUpdates.Contains(pending)) return;

            pending.Answer = answer;
            DrainPendingRuntimeActionStateUpdates();
        }

        private void DrainPendingRuntimeActionStateUpdates()
        {
            while (_pendingRuntimeActionStateUpdates.Count > 0 && _pendingRuntimeActionStateUpdates[0].Answer != null)
            {
                PendingRuntimeActionStateUpdate pending = _pendingRuntimeActionStateUpdates[0];
                _pendingRuntimeActionStateUpdates.RemoveAt(0);
                if (!TryCommitAcknowledgedRuntimeActionState(pending, out string reasonCode))
                {
                    WarnDiscardedRuntimeActionMutation(pending.UpdateId, reasonCode);
                    continue;
                }

                if (Logger?.IsEnabled(LogLevel.Debug) == true)
                    Logger?.Debug(
                    $"[{_characterName}] Runtime action state committed after ACK update_id={pending.UpdateId}");
            }

            RetireProjectedTargetNames();
        }

        private bool TryCommitAcknowledgedRuntimeActionState(
            PendingRuntimeActionStateUpdate pending,
            out string reasonCode)
        {
            ServerCommandResult answer = pending.Answer;
            if (answer.Status != ServerCommandStatus.Succeeded)
            {
                reasonCode = answer.Status == ServerCommandStatus.Unanswered ? "ack_timeout" : "ack_error";
                return false;
            }

            DynamicContextUpdateResultReceived acknowledgement = DynamicContextUpdateResultReceived.Create(
                "success", null, answer.Extras, answer.CharacterId, answer.ParticipantId);

            if (!ConvaiActionConfigPatchReconciler.TryReconcile(
                    GetServerSharedActionConfig(),
                    pending.ActionConfig,
                    pending.TopLevelAttentionObject,
                    GetRuntimeActionDefinitionCatalog(),
                    out ConvaiActionConfigReconciliation reconciliation,
                    out _))
            {
                reasonCode = "ack_reconcile_failed";
                return false;
            }

            if (pending.ActionConfig != null && !IsUncountedGroupConversationAcknowledgement(acknowledgement) &&
                !TryVerifyActionConfigAcknowledgement(acknowledgement, reconciliation.Snapshot, out reasonCode))
                return false;

            CommitAcknowledgedActionConfig(reconciliation.Snapshot,
                pending.ProjectsLocalTargets ? null : pending.ActionConfig);

            if (string.Equals(
                    acknowledgement.ActionGenerationStrategyStatus,
                    "requires_reconnect",
                    StringComparison.OrdinalIgnoreCase))
            {
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                    $"[{_characterName}] Runtime action update confirmation asks for a reconnect; no automatic reconnect performed (update_id={pending.UpdateId})");
            }

            reasonCode = string.Empty;
            return true;
        }

        private static bool TryVerifyActionConfigAcknowledgement(
            DynamicContextUpdateResultReceived acknowledgement,
            ConvaiActionConfig expected,
            out string reasonCode)
        {
            if (acknowledgement.ActionConfigUpdated != true ||
                !acknowledgement.ActionsCount.HasValue ||
                !acknowledgement.ObjectsCount.HasValue ||
                !acknowledgement.CharactersCount.HasValue ||
                !acknowledgement.HasCurrentAttentionObject)
            {
                reasonCode = "ack_malformed";
                return false;
            }

            if (acknowledgement.ActionsCount.Value != (expected.Actions?.Count ?? 0) ||
                acknowledgement.ObjectsCount.Value != (expected.Objects?.Count ?? 0) ||
                acknowledgement.CharactersCount.Value != (expected.Characters?.Count ?? 0) ||
                !string.Equals(
                    acknowledgement.CurrentAttentionObject,
                    expected.CurrentAttentionObject,
                    StringComparison.Ordinal))
            {
                reasonCode = "ack_metadata_mismatch";
                return false;
            }

            reasonCode = string.Empty;
            return true;
        }

        /// <summary>
        ///     An ok group conversation answer without the action-config counts is taken as applied. The server's
        ///     <c>character-context-update</c> answer may not carry them yet; discarding every runtime action change
        ///     as malformed would leave the member's actions stale for the whole conversation.
        /// </summary>
        private bool IsUncountedGroupConversationAcknowledgement(DynamicContextUpdateResultReceived acknowledgement)
        {
            if (acknowledgement.ActionConfigUpdated.HasValue || acknowledgement.ActionsCount.HasValue ||
                acknowledgement.ObjectsCount.HasValue || acknowledgement.CharactersCount.HasValue ||
                !TryGetGroupConversationMembership(out _, out _))
                return false;

            if (!_warnedUncountedGroupConversationAcknowledgement)
            {
                _warnedUncountedGroupConversationAcknowledgement = true;
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                        $"[{_characterName}] The group conversation answered a runtime action update without its " +
                        "action-config counts; it is applied unverified.");
            }

            return true;
        }

        private void WarnDiscardedRuntimeActionMutation(string updateId, string reasonCode)
            {
                if (Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                    $"[{_characterName}] Runtime action mutation discarded update_id={updateId} reason={reasonCode}");
            }

        private void ClearPendingRuntimeActionStateUpdates() => _pendingRuntimeActionStateUpdates.Clear();
    }
}
