using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Runtime.Components;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Reports what Narrative Design makes of a character to every shared Convai surface — the
    ///     Troubleshooter window, the inspector status chips and the MCP tools.
    /// </summary>
    /// <remarks>
    ///     A projection of <see cref="NarrativeSetupTroubleshooter" />, so this provider and the
    ///     manager and trigger inspectors report the same checks.
    /// </remarks>
    [InitializeOnLoad]
    internal sealed class ConvaiNarrativeSetupHealthProvider : IConvaiSetupHealthProvider
    {
        private const int DisplayOrder = 150;

        static ConvaiNarrativeSetupHealthProvider() =>
            ConvaiSetupHealthRegistry.Register(new ConvaiNarrativeSetupHealthProvider());

        public string ModuleId => NarrativeSetupTroubleshooter.ModuleId;

        public string DisplayName => "Narrative Design";

        public int Order => DisplayOrder;

        /// <summary>Only characters a manager or trigger is bound to: most characters use no narrative.</summary>
        public bool AppliesTo(GameObject characterRoot) =>
            characterRoot != null &&
            characterRoot.TryGetComponent(out ConvaiCharacter character) &&
            NarrativeSetupTroubleshooter.HasBound(character);

        public ConvaiSetupHealthResult Inspect(GameObject characterRoot)
        {
            if (characterRoot == null || !characterRoot.TryGetComponent(out ConvaiCharacter character) ||
                !NarrativeSetupTroubleshooter.HasBound(character))
                return ConvaiSetupHealthResult.None(ModuleId, DisplayName);

            List<ConvaiSetupFinding> findings = NarrativeSetupTroubleshooter.Evaluate(character, true);

            string blocker = string.Empty;
            for (int i = 0; i < findings.Count; i++)
            {
                if (findings[i].Severity != ConvaiModuleFindingSeverity.Error) continue;
                blocker = findings[i].Message;
                break;
            }

            ConvaiCapabilityReadiness readiness = blocker.Length > 0
                ? ConvaiCapabilityReadiness.Blocked
                : ConvaiCapabilityReadiness.Working;
            string summary = blocker.Length > 0 ? blocker : "Narrative Design is bound to this character.";

            return new ConvaiSetupHealthResult(
                ModuleId, DisplayName, readiness, summary, blocker, findings, DisplayOrder);
        }
    }
}
