using UnityEditor;
using System;
using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.Gaze.Components;
using UnityEngine;

namespace Convai.Modules.Gaze.Editor
{
    /// <summary>The checklist, findings and verdict for one character, evaluated from the same input.</summary>
    internal readonly struct ConvaiGazeReport
    {
        internal const ConvaiSetupTone Tone = ConvaiSetupTone.Optional;

        private ConvaiGazeReport(ConvaiGazeController controller, GazePreflight preflight, GazeSetupInput input,
            IReadOnlyList<ConvaiSetupFinding> findings, ConvaiModuleFindingSeverity worst)
        {
            Controller = controller;
            IsSceneComponent = controller != null && !EditorUtility.IsPersistent(controller);
            Preflight = preflight;
            Input = input;
            Findings = findings;
            Worst = worst;
        }

        internal ConvaiGazeController Controller { get; }
        /// <summary>The rig, character, watch target and personality checks.</summary>
        internal GazePreflight Preflight { get; }
        /// <summary>The rig, camera and profile state used to evaluate the findings.</summary>
        internal GazeSetupInput Input { get; }
        /// <summary>All findings in evaluation order, including successful checks.</summary>
        internal IReadOnlyList<ConvaiSetupFinding> Findings { get; }
        /// <summary>The worst severity across the checklist and findings, or Ok when absent.</summary>
        internal ConvaiModuleFindingSeverity Worst { get; }
        internal bool IsSceneComponent { get; }
        internal ConvaiChipFacts ChipFacts => ConvaiChipFacts.For(
            Controller, IsSceneComponent, IsConfigured, Worst, Tone);

        internal bool IsPresent => Controller != null;
        /// <summary>Gaze requires no setup beyond adding the component.</summary>
        internal bool IsConfigured => IsPresent;

        internal static ConvaiGazeReport For(GameObject characterRoot) =>
            For(characterRoot != null ? characterRoot.GetComponentInChildren<ConvaiGazeController>(true) : null);

        internal static ConvaiGazeReport For(ConvaiGazeController controller)
        {
            GazeSetupInput input = GazeSetupService.Gather(controller);
            if (controller == null)
            {
                var empty = Array.Empty<ConvaiSetupFinding>();
                return new ConvaiGazeReport(null, new GazePreflight(empty), input, empty, ConvaiModuleFindingSeverity.Ok);
            }

            GazePreflight preflight = GazeSetupService.Inspect(controller, in input);
            var findings = new List<ConvaiSetupFinding>(8);
            GazeSetupTroubleshooter.Evaluate(controller, in input, findings);
            return new ConvaiGazeReport(controller, preflight, input, findings,
                ConvaiSetupStatus.Worst(preflight.Checks, findings, configured: true));
        }
    }
}
