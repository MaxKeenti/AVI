using System.Collections.Generic;
using Convai.Domain.Types;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;

namespace Convai.Editor.Actions
{
    /// <summary>
    ///     The one editor-side path for local action commands. The Actions Editor's Test Run, its
    ///     multi-select run, the Live raw-command card and the MCP <c>SimulateAction</c> tool all hand
    ///     raw, wire-shaped commands to <see cref="ConvaiActionDispatcher.EnqueueActions" />, whose
    ///     ingress read parses, coerces and explains them exactly as it does for a backend batch.
    /// </summary>
    internal static class ConvaiActionTestRunService
    {
        /// <summary>
        ///     Queues <paramref name="commands" /> as one ordered batch. With
        ///     <paramref name="bypassSpeechGate" /> the first step skips the dispatcher's speech gate,
        ///     for runs that happen without a conversation.
        /// </summary>
        internal static void Run(
            ConvaiActionDispatcher dispatcher,
            IReadOnlyList<ConvaiActionCommand> commands,
            bool bypassSpeechGate)
        {
            if (commands == null || commands.Count == 0)
                return;

            for (int i = 0; i < commands.Count; i++)
            {
                if (commands[i] != null)
                    commands[i].BypassSpeechGate = bypassSpeechGate;
            }

            if (dispatcher != null)
                dispatcher.EnqueueActions(commands);
        }

        /// <summary>
        ///     Reads <paramref name="commands" /> through the character's ingress without queuing them,
        ///     and returns every reason they would not work. <paramref name="read" /> holds the commands
        ///     as the dispatcher would receive them.
        /// </summary>
        internal static IReadOnlyList<ConvaiActionDropReport> Validate(
            ConvaiCharacter character,
            IReadOnlyList<ConvaiActionCommand> commands,
            out IReadOnlyList<ConvaiActionCommand> read)
        {
            var drops = new ConvaiActionDropCollector(wantsDetail: true);
            read = character.ActionIntake.ReadLocal(
                ConvaiActionCommand.CloneBatch(commands), drops);
            return drops.Reports;
        }
    }
}
