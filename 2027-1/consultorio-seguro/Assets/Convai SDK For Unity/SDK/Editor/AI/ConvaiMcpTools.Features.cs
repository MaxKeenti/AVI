using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Convai.Domain.Models;
using Convai.Runtime;
using Convai.Editor.Actions;
using Convai.Editor.Diagnostics;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Events;
using Convai.Runtime.UI;
using Convai.Runtime.UI.Transcript;
using Convai.Shared.Compatibility;
using Convai.Domain.Types;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using static Convai.Editor.AI.ConvaiMcpResponses;

namespace Convai.Editor.AI
{
    internal static partial class ConvaiMcpTools
    {
        public static object ConfigureActions(ConvaiConfigureActionsRequest request) => ConvaiFeatureAuthoringService.ConfigureActions(request);
        public static object DiagnoseActions(ConvaiDiagnoseActionsRequest request)
        {
            request ??= new ConvaiDiagnoseActionsRequest();
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, request.IncludeInactive,
                    out ConvaiCharacter character, out string failure))
                return FeatureFailure(ConvaiMcpResolvers.CharacterErrorCode, failure);
            ConvaiActionConfigSource source = character.GetComponent<ConvaiActionConfigSource>();
            ConvaiActionDispatcher dispatcher = character.GetComponent<ConvaiActionDispatcher>();
            long characterId = ConvaiMcpEntityRef.ToToolId(character);
            ConvaiActionSetupReport report = ConvaiActionSetupReport.Run(character);
            var issues = new List<object>(report.Findings.Count);
            for (int i = 0; i < report.Findings.Count; i++)
            {
                ConvaiSetupFinding finding = report.Findings[i];
                if (finding.Severity == ConvaiModuleFindingSeverity.Ok) continue;
                long affectedId = finding.Locate != null ? ConvaiMcpEntityRef.ToToolId(finding.Locate) : characterId;
                issues.Add(CharacterIssue(finding.Id, finding.Severity.ToString(), finding.Message, finding.Title,
                    affectedId, characterId, finding.Fix != null, ConvaiMcpToolCatalog.ConfigureActions));
            }
            // Effective definitions (de-duplicated), not the raw inline list.
            IReadOnlyList<ConvaiActionDefinition> effectiveDefinitions = source != null
                ? source.GetEffectiveDefinitions()
                : Array.Empty<ConvaiActionDefinition>();
            return Success(report.IsHealthy ? "Convai actions are ready." : "Convai action diagnosis found issues.", new { ready = report.IsHealthy, issues, configuration = new { characterInstanceId = ConvaiMcpEntityRef.ToToolId(character), definitionCount = effectiveDefinitions.Count, objectCount = source?.Objects.Count ?? 0, characterCount = source?.Characters.Count ?? 0, initialAttentionObject = source?.InitialAttentionObject ?? string.Empty, dispatcherPresent = dispatcher != null, actions = DescribeActionAvailability(effectiveDefinitions) }, runtime = new { isPlaying = UnityEngine.Application.isPlaying, dispatcherEnabled = dispatcher != null && dispatcher.isActiveAndEnabled } });
        }

        /// <summary>Read surface for the availability flag: effective action names + enabled state.</summary>
        private static object[] DescribeActionAvailability(IReadOnlyList<ConvaiActionDefinition> definitions) =>
            definitions
                .Where(definition => definition != null && !string.IsNullOrWhiteSpace(definition.ActionName))
                .Select(definition => (object)new { name = definition.ActionName.Trim(), enabled = definition.Enabled })
                .ToArray();

        public static async Task<object> SimulateAction(ConvaiSimulateActionRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.ActionName)) return FeatureFailure("ACTION_REQUIRED", "actionName is required.");
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                    out ConvaiCharacter character, out string failure))
                return FeatureFailure(ConvaiMcpResolvers.CharacterErrorCode, failure);
            ConvaiActionConfigSource source = character.GetComponent<ConvaiActionConfigSource>();
            ConvaiActionDefinition definition = source?.GetEffectiveDefinitions()
                .FirstOrDefault(item => string.Equals(item?.ActionName?.Trim(), request.ActionName.Trim(), StringComparison.OrdinalIgnoreCase));
            if (definition == null) return FeatureFailure("ACTION_NOT_FOUND", $"Action '{request.ActionName}' is not configured.");
            if (!TryBuildSimulationCommand(definition, request, out ConvaiActionCommand command, out failure))
                return FeatureFailure("INVALID_PARAMETERS", failure);
            // The same read the dispatcher gives the command, without queuing it, so both modes give
            // the same answer and nothing invalid runs.
            IReadOnlyList<ConvaiActionDropReport> drops = ConvaiActionTestRunService.Validate(
                character, new[] { command }, out IReadOnlyList<ConvaiActionCommand> read);
            if (drops.Count > 0)
                return FeatureFailure(
                    drops[0].Reason == ConvaiActionDropReason.UnknownOrUnexecutableAction ? "ACTION_NOT_FOUND" : "INVALID_PARAMETERS",
                    drops[0].Explanation);
            if (TryFindChoiceMismatch(read, out failure))
                return FeatureFailure("INVALID_PARAMETERS", failure);
            if (!UnityEngine.Application.isPlaying) return Success("Action payload validated. Enter Play Mode explicitly to execute it.", new { executed = false, valid = true, requiresPlayMode = true, characterInstanceId = ConvaiMcpEntityRef.ToToolId(character), actionName = definition.ActionName, target = request.Target ?? string.Empty });
            ConvaiActionDispatcher dispatcher = character.GetComponent<ConvaiActionDispatcher>();
            if (dispatcher == null || !dispatcher.isActiveAndEnabled) return FeatureFailure("DISPATCHER_UNAVAILABLE", "Active ConvaiActionDispatcher is required.");
            var completion = new TaskCompletionSource<ConvaiActionStepReport>();
            string actionName = definition.ActionName.Trim();
            void Handler(ConvaiActionStepReport report) { if (string.Equals(report?.Invocation?.Definition?.ActionName?.Trim(), actionName, StringComparison.OrdinalIgnoreCase)) completion.TrySetResult(report); }
            dispatcher.OnStepCompleted.AddListener(Handler);
            try
            {
                ConvaiActionTestRunService.Run(dispatcher, new[] { command }, bypassSpeechGate: false);
                Task finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(Mathf.Clamp(request.TimeoutSeconds, 0.1f, 60f))));
                if (finished != completion.Task) return FeatureFailure("SIMULATION_TIMEOUT", "Timed out waiting for action completion.");
                ConvaiActionStepReport report = await completion.Task;
                bool ok = report.Result.Status == ConvaiActionExecutionStatus.Succeeded;
                return Envelope(ok, ok ? "Action simulation succeeded." : "Action simulation completed with failure.", new { executed = true, status = report.Result.Status.ToString(), report.Message, report.FailureMessage, report.BatchAborted });
            }
            finally { dispatcher.OnStepCompleted.RemoveListener(Handler); }
        }
        public static object ConfigureTranscripts(ConvaiConfigureTranscriptsRequest request) => ConvaiFeatureAuthoringService.ConfigureTranscripts(request);
        public static object DiagnoseTranscripts(ConvaiDiagnoseTranscriptsRequest request)
        {
            request ??= new ConvaiDiagnoseTranscriptsRequest();
            if (!ConvaiMcpResolvers.TryManager(request.ManagerInstanceId, true,
                    out ConvaiManager manager, out string error))
                return FeatureFailure(ConvaiMcpResolvers.ManagerErrorCode, error);
            var issues = new List<object>();
            if (ConvaiSettings.Instance == null || !ConvaiSettings.Instance.TranscriptSystemEnabled) issues.Add(Issue("TRANSCRIPTS_DISABLED", "Error", "Transcript System is disabled in Convai project settings.", "ConvaiSettings.TranscriptSystemEnabled=false", ConvaiMcpEntityRef.ToToolId(manager), false, ConvaiMcpToolCatalog.ConfigureTranscripts, new { dryRun = true }));
            ConvaiTranscriptEventRelay[] relays = ConvaiObjectFind.All<ConvaiTranscriptEventRelay>(FindObjectsInactive.Include).Where(x => x.gameObject.scene == SceneManager.GetActiveScene()).ToArray();
            int uiCount = CountShippedTranscriptUis(SceneManager.GetActiveScene());
            object timeline = new { available = false, version = 0L, openEntryCount = 0, finalEntryCount = 0, textIncluded = false, entries = Array.Empty<object>() };
            if (UnityEngine.Application.isPlaying)
            {
                try
                {
                    TranscriptTimeline value = manager.Transcripts.CurrentTimeline;
                    TranscriptHealth health = manager.Transcripts.Health;
                    timeline = new
                    {
                        available = true,
                        version = value.Version,
                        openEntryCount = health.OpenEntryCount,
                        finalEntryCount = health.RetainedEntryCount - health.OpenEntryCount,
                        health = new
                        {
                            retainedEntryCount = health.RetainedEntryCount,
                            retainedTextLength = health.RetainedTextLength,
                            openEntryCount = health.OpenEntryCount,
                            truncatedEntryCount = health.TruncatedEntryCount,
                            evictedEntryCount = health.EvictedEntryCount
                        },
                        textIncluded = request.IncludeText,
                        entriesShown = Math.Min(value.Entries.Count, MaxDescribedTranscriptEntries),
                        entries = DescribeTranscriptEntries(
                            value.Entries.Skip(Math.Max(0, value.Entries.Count - MaxDescribedTranscriptEntries)),
                            request.IncludeText)
                    };
                }
                catch (InvalidOperationException exception) { issues.Add(Issue("TRANSCRIPT_FACADE_UNAVAILABLE", "Warning", exception.Message, "ConvaiManager.Transcripts", ConvaiMcpEntityRef.ToToolId(manager), false, ConvaiMcpToolCatalog.DiagnoseTranscripts, new { managerInstanceId = ConvaiMcpEntityRef.ToToolId(manager) })); }
            }
            return Success(issues.Count == 0 ? "Convai transcripts are ready." : "Convai transcript diagnosis found issues.", new { ready = issues.Count == 0, issues, configuration = new { managerInstanceId = ConvaiMcpEntityRef.ToToolId(manager), transcriptSystemEnabled = ConvaiSettings.Instance != null && ConvaiSettings.Instance.TranscriptSystemEnabled, relayCount = relays.Length, transcriptUiCount = uiCount, transcriptUiCountNote = "Counts shipped SDK transcript UIs (ConvaiTranscriptDisplay, ChatTranscriptUI); custom views built on ConvaiManager.Transcripts are not counted." }, runtime = timeline, includeTextRequested = request.IncludeText });
        }
        internal static int CountShippedTranscriptUis(Scene scene)
        {
            int transcriptDisplayCount = ConvaiObjectFind.All<ConvaiTranscriptDisplay>(FindObjectsInactive.Include)
                .Count(item => item != null && item.gameObject.scene == scene);
            int chatTranscriptUiCount = ConvaiObjectFind.All<ChatTranscriptUI>(FindObjectsInactive.Include)
                .Count(item => item != null && item.gameObject.scene == scene);

            return transcriptDisplayCount + chatTranscriptUiCount;
        }

        internal static object FeatureFailure(string code, string message) => Failure(code, message, new { });
        /// <summary>
        ///     Builds the raw command a Convai Character would send for this request: each supplied
        ///     value goes into the slot of the same name, in the order the action's template renders
        ///     them. Only an unknown parameter name fails here; the ingress read judges the values.
        /// </summary>
        private static bool TryBuildSimulationCommand(
            ConvaiActionDefinition definition,
            ConvaiSimulateActionRequest request,
            out ConvaiActionCommand command,
            out string error)
        {
            command = null;
            IReadOnlyList<ConvaiActionParameterDefinition> slots = ConvaiActionWireGrammar.SlotsOf(definition);
            var texts = new string[slots.Count];
            if (request.Parameters != null)
            {
                foreach (KeyValuePair<string, string> pair in request.Parameters)
                {
                    int index = -1;
                    for (int i = 0; i < slots.Count && index < 0; i++)
                        if (!string.IsNullOrWhiteSpace(pair.Key) &&
                            string.Equals(slots[i]?.Name?.Trim(), pair.Key.Trim(), StringComparison.OrdinalIgnoreCase))
                            index = i;
                    if (index < 0)
                    {
                        error = $"Unknown parameter '{pair.Key}'.";
                        return false;
                    }
                    texts[index] = pair.Value;
                }
            }

            command = ConvaiActionTestRunModel.BuildCommand(definition, request.Target, texts);
            error = string.Empty;
            return command != null;
        }

        /// <summary>
        ///     A Choice value outside the authored choices does not stop a command, it falls back to
        ///     the default. A simulation asked for that value, so it is reported.
        /// </summary>
        private static bool TryFindChoiceMismatch(IReadOnlyList<ConvaiActionCommand> read, out string error)
        {
            Dictionary<string, ConvaiActionParameterValue> parameters = read.Count > 0 ? read[0]?.Parameters : null;
            if (parameters != null)
                foreach (KeyValuePair<string, ConvaiActionParameterValue> pair in parameters)
                    if (pair.Value is { IsConstraintMatch: false } && !string.IsNullOrEmpty(pair.Value.RawValue))
                    {
                        error = $"Parameter '{pair.Key}' must match an authored choice.";
                        return true;
                    }

            error = string.Empty;
            return false;
        }

        // Metadata only unless includeText: a player's id and every speaker name count as user data.
        // The newest entries only, so a long session does not produce an oversized tool response.
        private const int MaxDescribedTranscriptEntries = 50;

        private static object[] DescribeTranscriptEntries(IEnumerable<TranscriptEntry> entries, bool includeText) => entries
            .Select(entry => (object)new
            {
                entryId = entry.Id,
                order = entry.Order,
                speakerType = entry.Speaker?.Type.ToString(),
                speakerId = includeText || entry.Speaker?.Type == TranscriptSpeakerType.Character ? entry.Speaker?.Id : null,
                speakerName = includeText ? entry.Speaker?.DisplayName : null,
                source = entry.Source.ToString(),
                isFinal = entry.IsFinal,
                outcome = entry.Outcome.ToString(),
                responseId = entry.Correlation.ResponseId,
                conversationLineId = entry.Correlation.ConversationLineId,
                textLength = entry.Text.Length,
                text = includeText ? entry.Text : null
            })
            .ToArray();
    }
}
