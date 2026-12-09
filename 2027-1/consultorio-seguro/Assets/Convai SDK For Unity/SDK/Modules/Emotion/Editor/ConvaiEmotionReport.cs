using UnityEditor;
using System.Collections.Generic;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.Emotion.Components;
using Convai.Modules.Emotion.Profiles;
using UnityEngine;

namespace Convai.Modules.Emotion.Editor
{
    /// <summary>
    ///     One character's Emotion state, folded once and read by all four tools and the setup
    ///     health provider.
    /// </summary>
    /// <remarks>
    ///     Every field here is a projection of <see cref="EmotionSetupService" /> and
    ///     <see cref="EmotionTroubleshooter" />. This type performs no check of its own, so the MCP
    ///     tools, the component inspector and the Emotion editor window cannot describe the same
    ///     character differently.
    /// </remarks>
    internal readonly struct ConvaiEmotionReport
    {
        internal const ConvaiSetupTone Tone = ConvaiSetupTone.Optional;

        private ConvaiEmotionReport(
            ConvaiEmotionController controller,
            EmotionPreflight preflight,
            IReadOnlyList<ConvaiSetupFinding> findings,
            ConvaiEmotionProfile profile,
            EmotionRestingMood restingMood,
            EmotionDetectionMode detectionMode,
            ConvaiModuleFindingSeverity worst)
        {
            Controller = controller;
            IsSceneComponent = controller != null && !EditorUtility.IsPersistent(controller);
            Preflight = preflight;
            Findings = findings;
            Profile = profile;
            RestingMood = restingMood;
            DetectionMode = detectionMode;
            Worst = worst;
        }

        internal ConvaiEmotionController Controller { get; }
        internal EmotionPreflight Preflight { get; }
        internal IReadOnlyList<ConvaiSetupFinding> Findings { get; }

        /// <summary>The personality asset assigned to this character, or <c>null</c>.</summary>
        internal ConvaiEmotionProfile Profile { get; }

        internal EmotionRestingMood RestingMood { get; }
        internal EmotionDetectionMode DetectionMode { get; }

        /// <summary>Whether the component is present and its setup checklist is clear.</summary>
        internal bool IsConfigured => IsPresent && Preflight.IsConfigured;
        internal ConvaiModuleFindingSeverity Worst { get; }

        internal bool IsSceneComponent { get; }
        internal ConvaiChipFacts ChipFacts => ConvaiChipFacts.For(
            Controller, IsSceneComponent, IsConfigured, Worst, Tone,
            switchedOff: DetectionMode == EmotionDetectionMode.Off);

        internal bool IsPresent => Controller != null;

        internal bool HasBlocker => IsPresent && Preflight.HasBlocker;

        /// <summary>
        ///     Whether this character will visibly react to anything.
        /// </summary>
        /// <remarks>
        ///     Detection Off is the whole answer on its own: with no feelings arriving, every other
        ///     setting is decoration. A character that does receive feelings will show them, since
        ///     an empty recipe list falls back to Convai's default expression library rather than
        ///     driving nothing.
        /// </remarks>
        internal bool IsWorking =>
            IsPresent && !HasBlocker && DetectionMode != EmotionDetectionMode.Off;

        /// <remarks>
        ///     <c>Inert</c> is the state that matters: a character can pass every setup check and
        ///     still never change expression because emotion detection is switched off.
        /// </remarks>
        internal ConvaiCapabilityReadiness State =>
            !IsPresent ? ConvaiCapabilityReadiness.NotInstalled
            : HasBlocker ? ConvaiCapabilityReadiness.Blocked
            : DetectionMode == EmotionDetectionMode.Off ? ConvaiCapabilityReadiness.Inert
            : ConvaiCapabilityReadiness.Working;

        /// <summary>One line a survey can show without expanding anything.</summary>
        internal string Summary => State switch
        {
            ConvaiCapabilityReadiness.NotInstalled =>
                "No Emotion component, so this character's face never reacts to what is said.",
            ConvaiCapabilityReadiness.Blocked => Blocker,
            ConvaiCapabilityReadiness.Inert =>
                "Set up, but emotion detection is Off, so this character never receives anything to feel.",
            _ => Profile != null
                ? $"Reacting with the '{Profile.name}' profile, detection {ModeName}."
                : $"Reacting on the Convai defaults, detection {ModeName}."
        };

        /// <summary>What stops it working, or empty when nothing does.</summary>
        internal string Blocker
        {
            get
            {
                if (!IsPresent) return "This character has no Emotion component.";
                IReadOnlyList<ConvaiSetupFinding> checks = Preflight.Checks;
                if (checks == null) return string.Empty;
                for (int i = 0; i < checks.Count; i++)
                    if (checks[i].Severity == ConvaiModuleFindingSeverity.Error)
                        return checks[i].Message;
                return string.Empty;
            }
        }

        /// <summary>The detection mode in the words the documentation and the Inspector use.</summary>
        internal string ModeName => DetectionMode.ToString();

        internal static ConvaiEmotionReport For(GameObject characterRoot) =>
            For(characterRoot == null
                ? null
                : characterRoot.GetComponentInChildren<ConvaiEmotionController>(true));

        internal static ConvaiEmotionReport For(ConvaiEmotionController controller)
        {
            if (controller == null)
            {
                return new ConvaiEmotionReport(null, default, System.Array.Empty<ConvaiSetupFinding>(),
                    null, default, EmotionDetectionMode.Off, ConvaiModuleFindingSeverity.Ok);
            }

            EmotionPreflight preflight = EmotionSetupService.Inspect(controller);

            var findings = new List<ConvaiSetupFinding>(6);
            EmotionTroubleshooter.Evaluate(controller, in preflight, findings);

            return new ConvaiEmotionReport(
                controller,
                preflight,
                findings,
                EmotionSetupService.ResolveAssignedProfile(controller),
                EmotionSetupService.ResolveEffectiveRestingMood(controller),
                // The VALUE, never enumValueIndex: declaration order is Off, Llm, Nrclex, and
                // reading the declaration index here is the habit that shipped the two detection
                // providers swapped.
                (EmotionDetectionMode)new UnityEditor.SerializedObject(controller)
                    .FindProperty("detectionMode").intValue,
                ConvaiSetupStatus.Worst(preflight.Checks, findings, preflight.IsConfigured));
        }
    }
}
