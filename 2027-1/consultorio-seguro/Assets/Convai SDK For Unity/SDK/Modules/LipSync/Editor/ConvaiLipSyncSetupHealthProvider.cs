using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.LipSync.Editor
{
    /// <summary>
    ///     Reports what lip sync makes of a character to every shared Convai surface — the
    ///     Troubleshooter window, the inspector status chips and the MCP tools.
    /// </summary>
    /// <remarks>
    ///     A projection of <see cref="LipSyncSetupTroubleshooter" />, so this provider and the
    ///     component inspector report the same checks and offer the same fixes.
    /// </remarks>
    [InitializeOnLoad]
    internal sealed class ConvaiLipSyncSetupHealthProvider : IConvaiSetupHealthProvider
    {
        private const int DisplayOrder = 140;

        static ConvaiLipSyncSetupHealthProvider() =>
            ConvaiSetupHealthRegistry.Register(new ConvaiLipSyncSetupHealthProvider());

        public string ModuleId => LipSyncSetupTroubleshooter.ModuleId;

        public string DisplayName => "Lip Sync";

        public int Order => DisplayOrder;

        /// <summary>
        ///     Only characters with a lip-sync component: plenty of characters have no face rig, and
        ///     they are not missing anything.
        /// </summary>
        public bool AppliesTo(GameObject characterRoot) =>
            characterRoot != null && characterRoot.GetComponent<ConvaiLipSyncComponent>() != null;

        public ConvaiSetupHealthResult Inspect(GameObject characterRoot)
        {
            ConvaiLipSyncComponent component =
                characterRoot != null ? characterRoot.GetComponent<ConvaiLipSyncComponent>() : null;

            if (component == null)
            {
                return new ConvaiSetupHealthResult(
                    ModuleId, DisplayName, ConvaiCapabilityReadiness.NotInstalled,
                    "Not installed.", string.Empty,
                    new[]
                    {
                        new ConvaiSetupFinding(
                            LipSyncSetupTroubleshooter.NotInstalledId, ConvaiModuleFindingSeverity.Info, "Lip Sync",
                            "This character has no Convai Lip Sync component, so its mouth does not move " +
                            "with its speech. Add it with Convai.ConfigureLipSync or Add Component → " +
                            "Convai Lip Sync.")
                    },
                    DisplayOrder, LipSyncSetupTroubleshooter.Tone);
            }

            List<ConvaiSetupFinding> findings = LipSyncSetupTroubleshooter.Evaluate(component);
            ConvaiCapabilityReadiness readiness = ReadinessOf(findings, out string blocker);
            string summary = readiness == ConvaiCapabilityReadiness.Working
                ? $"{component.TargetMeshes.Count} target mesh(es), profile '{component.LockedProfile.Value}'."
                : blocker;

            return new ConvaiSetupHealthResult(
                ModuleId, DisplayName, readiness, summary, blocker, findings, DisplayOrder, LipSyncSetupTroubleshooter.Tone);
        }

        private static ConvaiCapabilityReadiness ReadinessOf(List<ConvaiSetupFinding> findings, out string blocker)
        {
            for (int i = 0; i < findings.Count; i++)
            {
                if (findings[i].Severity != ConvaiModuleFindingSeverity.Error) continue;
                blocker = findings[i].Message;
                return ConvaiCapabilityReadiness.Blocked;
            }

            blocker = string.Empty;
            return ConvaiCapabilityReadiness.Working;
        }
    }
}
