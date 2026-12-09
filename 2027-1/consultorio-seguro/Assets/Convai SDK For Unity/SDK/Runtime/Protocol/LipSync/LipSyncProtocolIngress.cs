using System;
using System.Collections.Generic;
using Convai.Domain.DomainEvents.LipSync;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models.LipSync;
using Convai.Domain.Types;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Protocol;
using Convai.Runtime.Protocol.Messages;
using Newtonsoft.Json.Linq;
using Unity.Profiling;

namespace Convai.Runtime.Protocol.LipSync
{
    /// <summary>
    ///     Owns LipSync protocol detection, parsing, routing, timeline messages, and ingress diagnostics.
    /// </summary>
    internal sealed class LipSyncProtocolIngress
    {
        private const double DropLogIntervalSeconds = 5d;

        private static readonly ProfilerMarker DetectMarker = new("Convai.LipSync.Inbound.Detect");
        private static readonly ProfilerMarker ParseMarker = new("Convai.LipSync.Inbound.Parse");
        private static readonly ProfilerMarker PublishMarker = new("Convai.LipSync.Inbound.Publish");

        private readonly IAgentRegistry _agentRegistry;
        private readonly Func<string> _connectedCharacterId;
        private readonly BlendshapeFrameStatsTracker _blendshapeFrameStats = new(8);
        private readonly RepeatedMessageThrottle _dropThrottle = new(DropLogIntervalSeconds);
        private readonly IEventHub _eventHub;
        private readonly ILogger _logger;
        private readonly float _parseFrameRate;
        private readonly LipSyncTransportOptions _transportOptions;

        public LipSyncProtocolIngress(
            IAgentRegistry agentRegistry,
            IEventHub eventHub,
            ILogger logger,
            LipSyncTransportOptions transportOptions,
            Func<string> connectedCharacterId = null)
        {
            _agentRegistry = agentRegistry ?? throw new ArgumentNullException(nameof(agentRegistry));
            _connectedCharacterId = connectedCharacterId ?? (() => null);
            _eventHub = eventHub;
            _logger = logger.WithSource(nameof(LipSyncProtocolIngress), LogCategory.LipSync);
            _transportOptions = transportOptions;
            _parseFrameRate = transportOptions.OutputFps > 0 ? transportOptions.OutputFps : 60f;
        }

        public bool TryHandlePacket(in ProtocolPacket packet)
        {
            using (DetectMarker.Auto())
            {
                if (!LipSyncMessageDetector.MayContainLipSyncServerMessage(packet.Payload.Span))
                    return false;
            }

            LipSyncParseResult parseResult;
            using (ParseMarker.Auto())
            {
                parseResult = LipSyncServerMessageParser.Parse(
                    packet.Payload,
                    _parseFrameRate,
                    _transportOptions);
            }

            if (!parseResult.Handled) return false;

            if (!parseResult.Parsed)
            {
                string payloadTypeForLog = string.IsNullOrWhiteSpace(parseResult.PayloadType)
                    ? "lipsync-server-message"
                    : parseResult.PayloadType;

                if (!string.IsNullOrWhiteSpace(parseResult.DropReasonCode))
                    LogDropRateLimited(parseResult.DropReasonCode, payloadTypeForLog);
                else
                    {
                        if (_logger.IsEnabled(LogLevel.Info, LogCategory.LipSync))
                            _logger.Info(
                            $"LipSync candidate handled but not parsed: payloadType='{payloadTypeForLog}', participant='{packet.ParticipantId}'.",
                            LogCategory.LipSync);
                    }

                return true;
            }

            // Parsed with some rows held in place of invalid ones.
            if (!string.IsNullOrEmpty(parseResult.DropReasonCode))
                LogDropRateLimited(parseResult.DropReasonCode, parseResult.PayloadType, "Held invalid rows in");

            using (PublishMarker.Auto())
            {
                PublishIncomingChunk(packet.ParticipantId, parseResult.PayloadType, parseResult.Chunk);
            }

            return true;
        }

        public bool TryHandleServerMessage(string type, JObject payload, string participantId)
        {
            switch (type)
            {
                case "blendshape-turn-stats":
                    HandleBlendshapeTurnStats(payload, participantId);
                    return true;
                case "neurosync-blendshapes-cancel":
                    HandleTimelineReset(payload, participantId);
                    return true;
                default:
                    return false;
            }
        }

        private void PublishIncomingChunk(string participantId, string payloadType, LipSyncPackedChunk chunk)
        {
            if (chunk == null || !chunk.IsValid)
            {
                if (IsInfoEnabled())
                {
                    if (_logger.IsEnabled(LogLevel.Info, LogCategory.LipSync))
                        _logger.Info(
                        $"LipSync publish skipped: invalid chunk, participant='{participantId}', chunkNull={chunk == null}.",
                        LogCategory.LipSync);
                }

                return;
            }

            LipSyncResponseOwner owner = chunk.Owner;
            if (!owner.HasIdentity || !chunk.StartFrameIndex.HasValue)
            {
                LogDropRateLimited("lipsync.parse.missing_timeline", payloadType);
                return;
            }

            _blendshapeFrameStats.Add(owner, chunk.FrameCount);

            PublishPackedDataReceived(participantId, chunk);
        }

        private void PublishPackedDataReceived(string participantId, LipSyncPackedChunk chunk)
        {
            if (chunk == null || !chunk.IsValid || _eventHub == null)
            {
                if (IsInfoEnabled())
                {
                    if (_logger.IsEnabled(LogLevel.Info, LogCategory.LipSync))
                        _logger.Info(
                        $"LipSync event publish skipped: eventHubNull={_eventHub == null}, participant='{participantId}', chunkNull={chunk == null}, valid={chunk?.IsValid.ToString() ?? "false"}.",
                        LogCategory.LipSync);
                }

                return;
            }

            if (!TryResolveCharacterIdFromParticipant(participantId, out string characterId))
            {
                LogDropRateLimited("lipsync.route.character_unresolved", "lipsync-packed-data");
                return;
            }

            _eventHub.Publish(LipSyncPackedDataReceived.Create(
                characterId,
                participantId ?? string.Empty,
                chunk));

            if (IsDebugEnabled())
            {
                if (_logger.IsEnabled(LogLevel.Debug, LogCategory.LipSync))
                    _logger.Debug(
                    $"LipSync chunk published: characterId='{characterId}', participant='{participantId}', {ChunkSummary(chunk)}.",
                    LogCategory.LipSync);
            }
        }

        private void HandleBlendshapeTurnStats(JObject payload, string participantId)
        {
            var statsPayload = payload?.ToObject<BlendshapeTurnStatsPayload>();
            if (statsPayload?.Stats == null) return;

            BlendshapeTurnStats stats = statsPayload.Stats;
            var owner = new LipSyncResponseOwner(
                statsPayload.ResponseId,
                statsPayload.NeuroSyncTurnId,
                statsPayload.Epoch,
                statsPayload.Sequence);
            bool hasOwnerScopedCount = _blendshapeFrameStats.TryTake(
                owner, out int ownerScopedCount, out int messageCount, out int sequencedMessageCount,
                out int? lowestSequence, out int? highestSequence);
            int receivedFrames = hasOwnerScopedCount ? ownerScopedCount : 0;

            if (!TryResolveCharacterIdFromParticipant(participantId, out string characterId))
            {
                LogDropRateLimited("lipsync.route.character_unresolved", "blendshape-turn-stats");
                return;
            }

            bool frameCountMatch = receivedFrames == stats.TotalBlendshapes;
            if (_logger.IsEnabled(LogLevel.Info, LogCategory.LipSync))
                _logger.Info(
                $"[LipSync] TurnStats - Server: {stats.TotalBlendshapes} frames | " +
                $"Received: {receivedFrames} frames ({(hasOwnerScopedCount ? "owner-scoped" : "no chunks for owner")}) | Match: {(frameCountMatch ? "YES" : "NO")} | " +
                (hasOwnerScopedCount ? $"{MessageSummary(messageCount, sequencedMessageCount, lowestSequence, highestSequence)} | " : string.Empty) +
                $"Owner: response='{statsPayload.ResponseId}', turn={statsPayload.NeuroSyncTurnId?.ToString() ?? "null"}, epoch={statsPayload.Epoch?.ToString() ?? "null"} | " +
                $"Audio: {stats.TotalAudioBytes} bytes | Turn Duration: {stats.TotalTurnDurationMs / 1000.0:F2}s | " +
                $"Audio Duration: {stats.TotalAudioDurationMs / 1000.0:F2}s | FPS: {stats.Fps:F2} | " +
                $"Interrupted: {(stats.WasInterrupted ? "YES" : "NO")} | " +
                $"TTFB/TTFE/TTFA: {FormatMs(stats.TtfbMs)}/{FormatMs(stats.TtfeMs)}/{FormatMs(stats.TtfaMs)}",
                LogCategory.LipSync);

            _eventHub?.Publish(BlendshapeTurnStatsReceived.Create(
                characterId,
                participantId,
                stats.TotalBlendshapes,
                receivedFrames,
                stats.TotalAudioBytes,
                stats.TotalTurnDurationMs,
                stats.TotalAudioDurationMs,
                stats.Fps,
                owner,
                stats.WasInterrupted,
                stats.TtfbMs,
                stats.TtfeMs,
                stats.TtfaMs));
        }

        // core-service's NeuroSync processors cancel a reply for a barge-in or a replacement
        // (interruption*, new_turn, replacement_*); the bridge logs those at Debug. These name a forced
        // or failed end instead. The server currently sends only forced_turn_end as a cancel, and only
        // when the turn's interruption cancel did not go out; end_error and done_timeout name failed
        // turn ends and are listed in case the server sends them later.
        private static readonly HashSet<string> WarningCancelReasons = new(StringComparer.Ordinal)
            { "end_error", "done_timeout", "forced_turn_end" };

        private void HandleTimelineReset(JObject payload, string participantId)
        {
            var cancel = payload?.ToObject<LipSyncCancelPayload>();
            if (cancel == null) return;

            string resolvedParticipantId = participantId ?? string.Empty;
            if (!TryResolveCharacterIdFromParticipant(resolvedParticipantId, out string characterId))
            {
                LogDropRateLimited("lipsync.route.character_unresolved", "neurosync-blendshapes-cancel");
                return;
            }

            string reason = cancel.Reason;
            if (reason != null && WarningCancelReasons.Contains(reason) &&
                _logger.IsEnabled(LogLevel.Warning, LogCategory.LipSync))
                _logger.Warning(
                    $"LipSync reply cancelled by the server: reason='{reason}', characterId='{characterId}', response='{cancel.ResponseId}'.",
                    LogCategory.LipSync);

            _eventHub?.Publish(LipSyncTimelineResetRequested.Create(
                characterId,
                resolvedParticipantId,
                new LipSyncResponseOwner(cancel.ResponseId, cancel.NeuroSyncTurnId, cancel.Epoch, cancel.Sequence),
                cancel.ValidThroughFrameIndex,
                reason));
        }

        private void LogDropRateLimited(string dropReasonCode, string payloadType, string action = "Dropped")
        {
            if (string.IsNullOrWhiteSpace(dropReasonCode)) return;

            string key = $"{payloadType}:{dropReasonCode}";
            if (!_dropThrottle.ShouldSay(key, RepeatedMessageThrottle.ElapsedSeconds, out int suppressedCount))
                return;

            string suppressedSuffix = suppressedCount > 0
                ? $" (suppressed {suppressedCount} similar drops in last {DropLogIntervalSeconds:F0}s)"
                : string.Empty;
            if (_logger.IsEnabled(LogLevel.Warning, LogCategory.LipSync))
                _logger.Warning($"[{dropReasonCode}] {action} '{payloadType}' payload.{suppressedSuffix}", LogCategory.LipSync);
        }

        private bool IsDebugEnabled() => _logger.IsEnabled(LogLevel.Debug, LogCategory.LipSync);

        private bool IsInfoEnabled() => _logger.IsEnabled(LogLevel.Info, LogCategory.LipSync);

        private bool TryResolveCharacterIdFromParticipant(string participantId, out string characterId)
        {
            characterId = string.Empty;
            if (!ProtocolCharacterResolver.TryAttribute(_agentRegistry, _connectedCharacterId(), participantId,
                    out IConvaiCharacterAgent agent))
                return false;

            characterId = agent.CharacterId?.Trim() ?? string.Empty;
            return !string.IsNullOrWhiteSpace(characterId);
        }

        private static string ChunkSummary(LipSyncPackedChunk chunk)
        {
            if (chunk == null) return "chunk=null";

            return
                $"frames={chunk.FrameCount}, profile='{chunk.ProfileId}', fps={chunk.FrameRate:F1}, response='{FormatValue(chunk.Owner.ResponseId)}', turn={FormatValue(chunk.Owner.TurnId)}, epoch={FormatValue(chunk.Owner.Epoch)}, start={FormatValue(chunk.StartFrameIndex)}, seq={FormatValue(chunk.Owner.Sequence)}, owner={chunk.Owner.HasIdentity}, timeline={chunk.HasTimelineMetadata}";
        }

        // The server stamps each chunk's sequence just before handing it to the transport, so a hole in the
        // span is a message it sent that never arrived. The counter is shared with a few non-chunk messages of
        // the same response (turn stats among them), so a complete reply normally shows one or two not seen.
        // Only chunks that carry a sequence can fill the span; one without must not hide a hole.
        private static string MessageSummary(
            int messageCount, int sequencedMessageCount, int? lowestSequence, int? highestSequence)
        {
            if (!lowestSequence.HasValue || !highestSequence.HasValue) return $"Messages: {messageCount} (no sequence)";

            int notSeen = highestSequence.Value - lowestSequence.Value + 1 - sequencedMessageCount;
            return $"Messages: {messageCount} (seq {lowestSequence.Value}-{highestSequence.Value}, {notSeen} not seen)";
        }

        private static string FormatValue(string value) => string.IsNullOrWhiteSpace(value) ? "null" : value;

        private static string FormatValue(int? value) => value.HasValue ? value.Value.ToString() : "null";

        private static string FormatMs(double? value) => value.HasValue ? $"{value.Value:F0}ms" : "n/a";
    }
}
