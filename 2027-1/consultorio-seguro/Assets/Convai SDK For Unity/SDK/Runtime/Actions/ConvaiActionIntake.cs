using System;
using System.Collections.Generic;
using System.Text;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Shared.Actions;
using Newtonsoft.Json.Linq;
using UnityEngine;
using ILogger = Convai.Domain.Logging.ILogger;

namespace Convai.Runtime.Actions
{
    /// <summary>
    ///     Character-owned action intake. Reads packets, admits executable commands and reports
    ///     every drop before the existing public event path delivers the confirmed batch.
    /// </summary>
    internal sealed partial class ConvaiActionIntake
    {
        private readonly Func<ConvaiActionConfig> _config;
        private readonly Func<IReadOnlyList<ConvaiActionDefinition>> _definitions;
        private readonly Func<Vector3?> _origin;
        private readonly Func<IConvaiCharacterDependencies> _dependencies;
        private readonly Func<string> _characterId;

        internal ConvaiActionIntake(
            Func<ConvaiActionConfig> config,
            Func<IReadOnlyList<ConvaiActionDefinition>> definitions,
            Func<Vector3?> origin = null,
            Func<IConvaiCharacterDependencies> dependencies = null,
            Func<string> characterId = null)
        {
            _config = config;
            _definitions = definitions;
            _origin = origin;
            _dependencies = dependencies;
            _characterId = characterId;
        }

        private ILogger Logger => _dependencies?.Invoke()?.Logger;
        private IEventHub EventHub => _dependencies?.Invoke()?.EventHub;
        private string CharacterId => _characterId?.Invoke() ?? string.Empty;

        /// <summary>Reads and reports one attributed wire packet, including an empty or malformed batch.</summary>
        internal IReadOnlyList<ConvaiActionCommand> ReadPacket(JObject payload, string participantId)
        {
            var drops = new ConvaiActionDropCollector();
            bool parsed = ConvaiActionResponseParser.TryParseBatch(
                payload,
                out IReadOnlyList<ConvaiActionCommand> rawActions,
                out int skippedActions);
            if (!parsed)
            {
                rawActions = Array.Empty<ConvaiActionCommand>();
                skippedActions = 1;
            }

            if (skippedActions > 0)
            {
                if (drops.WantsDetail)
                    drops.Add(ConvaiActionDropReportFactory.MalformedEntry(skippedActions));

                drops.Count(
                    ConvaiActionDropReason.MalformedEntry,
                    drops.WantsDetail ? skippedActions - 1 : skippedActions);
            }

            // Scene-wide resolution includes targets never sent to the backend. Read config,
            // catalog and origin in that order, at the same point as the character's former ingress.
            IReadOnlyList<ConvaiActionCommand> actions = ConvaiActionResponseParser.FilterExecutableBatch(
                rawActions, _config(), _definitions(), drops, _origin?.Invoke());

            if (Logger?.IsEnabled(LogLevel.Info, LogCategory.Actions) == true)
                Logger.Info(
                    $"Action response filtered. participantId='{participantId}', characterId='{CharacterId}', accepted={actions.Count}, rejected={drops.DroppedCount}, reasons={FormatActionRejectionReasons(drops.CountsByReason)}",
                    LogCategory.Actions);

            ReportActionDrops(drops);
            ReportNoActionSelected(actions.Count, drops.DroppedCount);

            EventHub?.Publish(ConvaiActionResponseFilterDiagnostic.Create(
                CharacterId,
                participantId,
                actions.Count,
                drops));
            return actions;
        }

        /// <summary>
        ///     Reads local commands without refusing them. Editor validation and local dispatch
        ///     share this path; callers retain their parameter and speech-gate choices.
        /// </summary>
        internal IReadOnlyList<ConvaiActionCommand> ReadLocal(
            IReadOnlyList<ConvaiActionCommand> commands, ConvaiActionDropCollector drops) =>
            ConvaiActionResponseParser.ReadWithoutRefusing(
                commands, _config(), _definitions(), drops, _origin?.Invoke());

        /// <summary>
        ///     How long one distinct action-drop fault stays quiet after being explained.
        /// </summary>
        /// <remarks>
        ///     A dropped command is at most one per conversational turn, and the explanation is
        ///     several sentences long. Half a minute is roughly "once per thing you try".
        /// </remarks>
        private const double ActionDropReportIntervalSeconds = 30d;

        /// <summary>
        ///     Keeps a repeated backend action-drop fault to one line every
        ///     <see cref="ActionDropReportIntervalSeconds" />, keyed by drop signature.
        /// </summary>
        /// <remarks>
        ///     A Convai Character asks for the same missing target on every turn, and a warning per
        ///     turn buries the console it was meant to inform. A set that is never cleared would mute
        ///     the attempt made after the author changed something to fix it. See
        ///     <see cref="RepeatedMessageThrottle" />.
        /// </remarks>
        private readonly RepeatedMessageThrottle _actionDropThrottle = new(ActionDropReportIntervalSeconds);

        /// <summary>
        ///     Says why each dropped command was dropped, once per distinct fault per interval: the
        ///     first occurrence is impossible to miss, the hundredth costs a suffix, and the one after
        ///     the author changed something is said again.
        /// </summary>
        private void ReportActionDrops(ConvaiActionDropCollector drops)
        {
            IReadOnlyList<ConvaiActionDropReport> reports = drops.Reports;
            if (reports.Count == 0)
                return;

            double nowElapsed = RepeatedMessageThrottle.ElapsedSeconds;
            for (int i = 0; i < reports.Count; i++)
            {
                ConvaiActionDropReport report = reports[i];
                if (!_actionDropThrottle.ShouldSay(report.Signature, nowElapsed, out int suppressed))
                    continue;

                if (Logger?.IsEnabled(LogLevel.Warning, LogCategory.Actions) == true)
                    Logger.Warning(
                        $"[Actions] {report.Explanation}{DescribeSuppressedRepeats(suppressed)}",
                        LogCategory.Actions);
            }
        }

        // The count keeps a throttled line honest: "it happened once" and "it happened on all
        // forty turns" are otherwise the same sentence.
        private static string DescribeSuppressedRepeats(int suppressed) =>
            suppressed > 0
                ? $" (and {suppressed} more like it in the last {ActionDropReportIntervalSeconds:F0}s)"
                : string.Empty;

        /// <summary>
        ///     Separates "the Convai Character chose no action" from "it chose one and the SDK
        ///     dropped it".
        /// </summary>
        /// <remarks>
        ///     Both look identical from the outside, and they need opposite investigations: one is
        ///     about whether the action was described well enough to be chosen, the other is a
        ///     Unity-side wiring or naming problem.
        /// </remarks>
        private void ReportNoActionSelected(int acceptedCount, int droppedCount)
        {
            if (acceptedCount > 0 || droppedCount > 0)
                return;

            if (!_actionDropThrottle.ShouldSay(
                    "no-action-selected", RepeatedMessageThrottle.ElapsedSeconds, out _))
                return;

            if (Logger?.IsEnabled(LogLevel.Info, LogCategory.Actions) == true)
                Logger.Info(
                    "[Actions] The Convai Character replied without choosing an action. Nothing was " +
                    "dropped — none was selected. If one was expected, the action's description is what " +
                    "the character reads when deciding, so that is where to look first.",
                    LogCategory.Actions);
        }

        private static string FormatActionRejectionReasons(IReadOnlyDictionary<string, int> reasons)
        {
            if (reasons == null || reasons.Count == 0)
                return "none";

            var keys = new List<string>(reasons.Keys);
            keys.Sort(StringComparer.Ordinal);
            var builder = new StringBuilder();
            for (int i = 0; i < keys.Count; i++)
            {
                if (i > 0) builder.Append(',');
                string key = keys[i];
                builder.Append(key).Append(':').Append(reasons[key]);
            }

            return builder.ToString();
        }

    }
}
