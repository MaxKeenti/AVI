using System;
using System.Text;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using Convai.Modules.BodyAnimation.Components;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.BodyAnimation.Editor
{
    /// <summary>
    ///     Setup mode: the same preflight checklist and finding model the component inspector
    ///     renders, in full width. This is a mirror, not the primary surface — a user who never
    ///     opens this window must still be able to complete setup entirely from the inspector
    ///    . Fixes route through the same two services every other surface
    ///     uses (<see cref="BodyAnimationSetupService" /> for character-scoped repairs,
    ///     <see cref="BodyAnimationFixes" /> for set-scoped ones), so a fix behaves identically
    ///     wherever it is pressed.
    /// </summary>
    internal sealed partial class ConvaiBodyAnimationEditorWindow
    {
        private const string SetupIncompleteTitle = "Body Animation Setup Incomplete";
        private const string SetupCaveatTitle = "Body Animation Set Up Without A NavMesh";

        private static readonly GUIContent IncludeMovementContent = new(
            BodyAnimationEditorStrings.SetupIncludeMovementLabel,
            BodyAnimationEditorStrings.SetupIncludeMovementTooltip);

        private static readonly GUIContent SetupRunContent = new(BodyAnimationEditorStrings.SetupRunButton);

        private bool _setupIncludeMovement = true;

        private Action _drawIncludeMovement;
        private Action _runCharacterSetup;

        private void DrawSetupMode()
        {
            DrawSetupBody(_report.Checks, _report.Findings, _report.IsConfigured,
                BodyAnimationEditorStrings.SetupBlockedConsequence, SetupRunContent,
                _runCharacterSetup ??= RunCharacterSetup, _drawIncludeMovement ??= DrawIncludeMovement);
        }

        private void RunCharacterSetup() => RunSetup(Target, _setupIncludeMovement, TargetsRechecked);
        private void DrawIncludeMovement() =>
            _setupIncludeMovement = EditorGUILayout.ToggleLeft(IncludeMovementContent, _setupIncludeMovement);

        /// <summary>
        ///     Runs one-click setup after the current IMGUI pass, never inside it, and reports the
        ///     outcome: a toast when the character is set up cleanly, a report with every note when
        ///     something is left or setup came with a caveat (movement added to a scene with no baked
        ///     NavMesh). Shared with the component inspector, so both surfaces set up and word the
        ///     result alike.
        /// </summary>
        /// <remarks>
        ///     A modal raised from within a layout scope discards the layout state the enclosing
        ///     scope is about to close, which leaves the surface throwing on every later repaint with
        ///     no way to recover. Setup also mutates the scene and reimports assets, which is unsafe
        ///     mid-pass for the same reason.
        /// </remarks>
        internal static void RunSetup(
            ConvaiBodyAnimationController controller, bool includeMovement, Action onApplied = null)
        {
            EditorApplication.delayCall += () =>
            {
                if (controller == null) return;

                BodyAnimationSetupResult result = BodyAnimationSetupService.Apply(
                    controller, new BodyAnimationSetupOptions { IncludeMovement = includeMovement });

                bool configured = BodyAnimationSetupService.Inspect(controller).IsConfigured;
                if (configured && !result.HasCaveat)
                {
                    ConvaiEditorFeedback.Toast(result.Summary);
                }
                else
                {
                    var message = new StringBuilder(result.Summary);
                    for (int i = 0; i < result.Notes.Count; i++)
                        message.Append("\n\n• ").Append(result.Notes[i]);

                    ConvaiEditorFeedback.Report(
                        configured ? SetupCaveatTitle : SetupIncompleteTitle, message.ToString());
                }

                onApplied?.Invoke();
            };
        }
    }
}
