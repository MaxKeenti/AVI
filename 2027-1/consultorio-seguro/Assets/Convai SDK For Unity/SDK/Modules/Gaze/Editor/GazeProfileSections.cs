using System;
using Convai.Domain.Embodiment.Semantics;
using Convai.Editor.UI;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Data;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.Gaze.Editor
{
    /// <summary>The presentation of one shared Gaze Profile section.</summary>
    internal readonly struct GazeProfileSection
    {
        internal GazeProfileSection(string id, string title, string glyph, bool expandedByDefault, Color? accent)
        { Id = id; Title = title; Glyph = glyph; ExpandedByDefault = expandedByDefault; Accent = accent; }
        internal string Id { get; }
        internal string Title { get; }
        internal string Glyph { get; }
        internal bool ExpandedByDefault { get; }
        internal Color? Accent { get; }
    }

    /// <summary>The same complete profile surface for its inspector and a character's Feel tab.</summary>
    internal static class GazeProfileSections
    {
        /// <summary>Segment labels for <see cref="GazeEyeActuationMode" />, in declaration order.</summary>
        private static readonly GUIContent[] EyeActuationOptions =
        {
            new("Auto", "Prefer eye bones, fall back to eye-look blendshapes, otherwise no eye movement."),
            new("Bones", "Rotate the left and right eye bones only."),
            new("Blendshapes", "Drive the eye-look blendshapes through the face only."),
            new("Off", "No eye movement. Head and body gaze still run.")
        };

        /// <summary>Draws all seven sections, with the personality block first.</summary>
        /// <remarks>Personality must stay first: DrawDials updates the view before other fields can hold edits.</remarks>
        internal static void DrawAll(SerializedObject serialized, ConvaiGazeProfile profile,
            ConvaiGazeController owner, Action<GazeProfileSection, Action> drawSection)
        {
            if (owner != null) GazePersonality.DrawSharingNotice(profile, owner);
            drawSection(new GazeProfileSection(ConvaiGazeProfileInspector.SectionPersonality, "Personality", ConvaiEditorGlyphs.Profile, true, null), () =>
            {
                DrawPurpose("Pick a character type, then nudge it. Everything below is the detail behind these three controls.");

                using (GazePersonality.BeginBlock(profile, owner, drawNotice: owner == null))
                {
                    GazePersonality.DrawDials(profile, serialized, owner);

                    ConvaiEditorTheme.GroupCaption(GazeProfileLabels.StatePolicies);
                    DrawPurpose("Every state the character can be in, and how it looks at things there. " +
                                "Rows that no longer match the character type above are marked.");

                    // Drawn as states rather than as the underlying array: see GazeStatePolicyTable for
                    // why the raw list was the last place a user had to understand the data model.
                    GazeStatePolicyTable.Draw(profile, serialized);

                    EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);
                    DrawLabelled(serialized, "policyBlendSpeed");

                    if (!HasStatePolicy(serialized, DialogueState.Idle))
                        ConvaiEditorTheme.WarningBox("Idle Behavior Missing",
                            "Idle is the fallback for every state the table does not list. Without it, " +
                            "unlisted states have nothing to fall back to.");
                }
            });
            drawSection(new GazeProfileSection(ConvaiGazeProfileInspector.SectionWhoItLooksAt, "Who It Looks At", ConvaiEditorGlyphs.Discovery, false, null), () =>
            {
                DrawPurpose("How the character decides who or what is worth looking at, and how long it stays interested.");

                DrawLabelled(serialized, "playerMaxDistance");
                DrawLabelled(serialized, "playerFullRelevanceDistance");
                DrawLabelled(serialized, "playerLineOfSight");
                DrawLabelled(serialized, "playerObstructionMask");
                DrawLabelled(serialized, "commitmentAcquireSeconds");
                DrawLabelled(serialized, "commitmentReleaseSeconds");
                DrawLabelled(serialized, "targetLossHoldSeconds");
                DrawLabelled(serialized, "enableTargetLossSearch");
                DrawLabelled(serialized, "targetLossSearchMaxSeconds");
                DrawLabelled(serialized, "enableLookAtActionTargets");
                DrawLabelled(serialized, "interestDecayPerSecond");
                DrawLabelled(serialized, "interestRecoveryPerSecond");
                DrawLabelled(serialized, "maxContinuousHoldSeconds");
                DrawLabelled(serialized, "interestBreakThreshold");
                DrawLabelled(serialized, "targetTeleportThreshold");

                ConvaiEditorTheme.GroupCaption("When Nothing Has Its Attention");
                DrawLabelled(serialized, "enableAmbientExploration");
                DrawLabelled(serialized, "ambientYawRangeDegrees");
                DrawLabelled(serialized, "ambientPitchUpDegrees");
                DrawLabelled(serialized, "ambientPitchDownDegrees");
                DrawLabelled(serialized, "ambientIntervalMin");
                DrawLabelled(serialized, "ambientIntervalMax");
                DrawLabelled(serialized, "ambientHeadFollow");
                DrawLabelled(serialized, "ambientRecenterBias");
                DrawLabelled(serialized, "enableCuriosityGlances");
                DrawLabelled(serialized, "curiosityGlanceIntervalMin");
                DrawLabelled(serialized, "curiosityGlanceIntervalMax");
                DrawLabelled(serialized, "curiosityGlanceDuration");
                DrawLabelled(serialized, "curiosityRespondsToAttention");
            });
            drawSection(new GazeProfileSection(ConvaiGazeProfileInspector.SectionHeadAndBody, "Head & Body", ConvaiEditorGlyphs.Motion, false, null), () =>
            {
                DrawPurpose("How much of the character moves: eyes only, eyes and head, or a full turn of the body.");

                DrawLabelled(serialized, "headEntryDegrees");
                DrawLabelled(serialized, "torsoEntryDegrees");
                DrawLabelled(serialized, "feetEntryDegrees");

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);
                DrawLabelled(serialized, "headOnsetSeconds");
                DrawLabelled(serialized, "torsoOnsetSeconds");
                DrawLabelled(serialized, "feetOnsetSeconds");

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);
                DrawLabelled(serialized, "headTurnBaseSeconds");
                DrawLabelled(serialized, "headTurnSecondsPerDegree");
                DrawLabelled(serialized, "torsoTurnBaseSeconds");
                DrawLabelled(serialized, "torsoTurnSecondsPerDegree");
                DrawLabelled(serialized, "movementSkew");
                DrawLabelled(serialized, "shiftTriggerDegrees");
                DrawLabelled(serialized, "idleDriftTempoScale");

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);
                DrawLabelled(serialized, "eyeComfortDegrees");
                DrawLabelled(serialized, "headComfortYawDegrees");

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);
                DrawLabelled(serialized, "headFollowSeconds");
                DrawLabelled(serialized, "torsoFollowSeconds");
                DrawLabelled(serialized, "headStabilization");
                DrawLabelled(serialized, "maxHeadAngularSpeed");
                DrawLabelled(serialized, "maxTorsoAngularSpeed");
                DrawLabelled(serialized, "maxHeadYawDegrees");
                DrawLabelled(serialized, "maxHeadPitchDegrees");
                DrawLabelled(serialized, "neckShare");
                DrawLabelled(serialized, "chainFollowThrough");

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);
                DrawLabelled(serialized, "enableTorsoRecruitment");
                DrawLabelled(serialized, "maxTorsoYawDegrees");
                DrawLabelled(serialized, "maxTorsoPitchDegrees");

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);
                DrawLabelled(serialized, "enableBodyTurn");
                DrawLabelled(serialized, "bodyTurnCompletionToleranceDegrees");
                DrawLabelled(serialized, "bodyTurnHeadRelief");
                DrawLabelled(serialized, "proceduralTurnSpeed");
            });
            drawSection(new GazeProfileSection(ConvaiGazeProfileInspector.SectionEyesAndBlinking, "Eyes & Blinking", ConvaiEditorGlyphs.Blink, false, null), () =>
            {
                DrawPurpose("The small movements that make eyes read as alive rather than as painted on.");

                DrawLabelled(serialized, "eyeActuationMode");
                DrawLabelled(serialized, "eyeMaxYawDegrees");
                DrawLabelled(serialized, "eyeMaxPitchUpDegrees");
                DrawLabelled(serialized, "eyeMaxPitchDownDegrees");
                DrawLabelled(serialized, "eyeSoftLimitFraction");
                DrawLabelled(serialized, "orbitRecenteringStrength");
                DrawLabelled(serialized, "eyeTrackingSharpness");

                ConvaiEditorTheme.GroupCaption("Movement Between Fixations");
                DrawLabelled(serialized, "saccadeMinDurationSeconds");
                DrawLabelled(serialized, "saccadeDurationPerDegree");
                DrawLabelled(serialized, "saccadeDeadzoneDegrees");
                DrawLabelled(serialized, "saccadeReactionSeconds");
                DrawLabelled(serialized, "catchUpErrorDegrees");
                DrawLabelled(serialized, "pursuitLeadSeconds");
                DrawLabelled(serialized, "fixationDriftDegrees");
                DrawLabelled(serialized, "fixationDriftFrequency");
                DrawLabelled(serialized, "microSaccadeIntervalMean");
                DrawLabelled(serialized, "microSaccadeIntervalJitter");
                DrawLabelled(serialized, "microSaccadeAmplitudeDegrees");

                ConvaiEditorTheme.GroupCaption("Looking At A Face");
                DrawLabelled(serialized, "enableFaceScan");
                DrawLabelled(serialized, "faceScanIntervalMean");
                DrawLabelled(serialized, "faceScanIntervalJitter");
                DrawLabelled(serialized, "faceScanRadiusDegrees");
                DrawLabelled(serialized, "enableListenerMouthBias");
                DrawLabelled(serialized, "listenerMouthBiasStrength");

                ConvaiEditorTheme.GroupCaption("Close-Up And VR");
                DrawLabelled(serialized, "enableVergence");
                DrawLabelled(serialized, "vergenceMinDistance");
                DrawLabelled(serialized, "maxConvergenceDegrees");
                DrawLabelled(serialized, "syntheticInterpupillaryDistance");

                ConvaiEditorTheme.GroupCaption("Blinking");
                DrawLabelled(serialized, "enableBlink");
                DrawLabelled(serialized, "blinkIntervalMean");
                DrawLabelled(serialized, "blinkIntervalJitter");
                DrawLabelled(serialized, "blinkCloseSeconds");
                DrawLabelled(serialized, "blinkOpenSeconds");
                DrawLabelled(serialized, "blinkRefractorySeconds");
                DrawLabelled(serialized, "gazeShiftBlinkThresholdDegrees");
                DrawLabelled(serialized, "gazeShiftBlinkProbability");
                DrawLabelled(serialized, "enableEyelidFollow");
                DrawLabelled(serialized, "eyelidFollowStrength");
                DrawLabelled(serialized, "enableBlinkClustering");
                DrawLabelled(serialized, "blinkClusterRateMultiplier");
            });
            drawSection(new GazeProfileSection(ConvaiGazeProfileInspector.SectionReactions, "Reactions", ConvaiEditorGlyphs.Reaction, false, null), () =>
            {
                DrawPurpose("What the character does in response to the conversation: nodding, being interrupted, taking and giving up the floor, and how emotion and closeness color all of it.");

                DrawLabelled(serialized, "enableListeningNods");
                DrawLabelled(serialized, "nodPitchDegrees");
                DrawLabelled(serialized, "nodDurationSeconds");
                DrawLabelled(serialized, "listeningNodIntervalMin");
                DrawLabelled(serialized, "listeningNodIntervalMax");
                DrawLabelled(serialized, "acknowledgeNodProbability");

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);
                DrawLabelled(serialized, "enableInterruptionReaction");
                DrawLabelled(serialized, "interruptionReactionIntensity");

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);
                DrawLabelled(serialized, "enableTurnTakingGaze");
                DrawLabelled(serialized, "planningBreakProbability");
                DrawLabelled(serialized, "enableYieldBlink");
                DrawLabelled(serialized, "enableYieldHeadDip");

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);
                DrawLabelled(serialized, "enableEmotionModulation");
                DrawLabelled(serialized, "emotionModifiers");

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);
                DrawPurpose("Conversation: how this character follows the room - who it attends, how fast it reacts, and how long that attention lasts.");
                DrawLabelled(serialized, "attentionEngagement");
                DrawLabelled(serialized, "attentionHeadContribution");
                DrawLabelled(serialized, "attentionAllowBodyTurn");
                DrawLabelled(serialized, "attentionMaxAngleDegrees");
                DrawLabelled(serialized, "attentionMaxDistance");
                DrawLabelled(serialized, "reactionMedianSeconds");
                DrawLabelled(serialized, "reactionSpread");
                DrawLabelled(serialized, "reactionMinSeparationSeconds");
                DrawLabelled(serialized, "attentionDecaySeconds");
                DrawLabelled(serialized, "attentionInterruptionSeconds");
                DrawLabelled(serialized, "attentionLookAway");
                DrawLabelled(serialized, "enableAudienceChecks");
                DrawLabelled(serialized, "audienceCheckIntervalMin");
                DrawLabelled(serialized, "audienceCheckIntervalMax");
                DrawLabelled(serialized, "audienceCheckDuration");

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);
                DrawLabelled(serialized, "enableProxemicRegulation");
                DrawLabelled(serialized, "proxemicCloseDistanceMeters");
                DrawLabelled(serialized, "proxemicIntensity");
            });
            drawSection(new GazeProfileSection(ConvaiGazeProfileInspector.SectionWhileWalking, "While Walking", ConvaiEditorGlyphs.Motion, false, null), () =>
            {
                DrawPurpose(
                    "Where the character looks while it is going somewhere: down the path, with a glance " +
                    "at what it is walking toward every few seconds, settling onto it as it arrives.");

                DrawLabelled(serialized, "enableTravelGaze");
                DrawLabelled(serialized, "enableDestinationGlances");

                ConvaiEditorTheme.GroupCaption("Watching The Path");
                DrawLabelled(serialized, "pathLookAheadMinMeters");
                DrawLabelled(serialized, "pathLookAheadMaxMeters");
                DrawLabelled(serialized, "travelHeadContributionScale");
                DrawLabelled(serialized, "travelEngageSeconds");
                DrawLabelled(serialized, "travelPathPriority");

                ConvaiEditorTheme.GroupCaption("Checking On Where It Is Going");
                DrawLabelled(serialized, "travelGlanceIntervalMin");
                DrawLabelled(serialized, "travelGlanceIntervalMax");
                DrawLabelled(serialized, "companionGlanceIntervalMin");
                DrawLabelled(serialized, "companionGlanceIntervalMax");
                DrawLabelled(serialized, "travelGlanceHoldSeconds");
                DrawLabelled(serialized, "travelGlanceConversationScale");

                ConvaiEditorTheme.GroupCaption("Coming To Rest");
                DrawLabelled(serialized, "arrivalSettleEyeDropDegrees");
                DrawLabelled(serialized, "arrivalSettleSeconds");

                ConvaiEditorTheme.GroupCaption("Arriving");
                DrawLabelled(serialized, "arrivalApproachMeters");
                DrawLabelled(serialized, "arrivalReleaseMeters");
            });
            drawSection(new GazeProfileSection(ConvaiGazeProfileInspector.SectionAdvanced, "Advanced", ConvaiEditorGlyphs.Validation, false, ConvaiEditorTheme.StatusWarn), () =>
            {
                DrawPurpose("Performance for crowded scenes, and the diagnostic detail written to the console.");

                DrawLabelled(serialized, "enableGazeLod");
                DrawLabelled(serialized, "lodFarDistance");
                DrawLabelled(serialized, "lodFarCognitionHz");
                DrawLabelled(serialized, "skipWhenInvisible");

                EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);
                DrawLabelled(serialized, "traceVerbosity");
                DrawLabelled(serialized, "firehoseHz");
            });
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>
        ///     Draws a field with its plain-English label, keeping the authored tooltip. Missing
        ///     fields report loudly rather than silently vanishing — the completeness test relies on
        ///     every name here being real.
        /// </summary>
        private static void DrawLabelled(SerializedObject serialized, string fieldName)
        {
            // By plain name, not by path: the settings live in nested blocks, and which block owns
            // which setting is the profile's business, not this file's.
            SerializedProperty property = GazeProfileSerializedPaths.Find(serialized, fieldName);
            if (property == null)
            {
                ConvaiEditorTheme.WarningBox("Missing Setting", $"ConvaiGazeProfile.{fieldName} was not found.");
                return;
            }

            // Four short, sequential choices read better as segments than as a dropdown.
            if (fieldName == "eyeActuationMode")
            {
                ConvaiEditorTheme.EnumSegments(GazeProfileLabels.For(property), EyeActuationOptions, property);
                return;
            }

            EditorGUILayout.PropertyField(property, GazeProfileLabels.For(property), true);
        }

        /// <summary>
        ///     The one sentence that lets someone find a setting without knowing the module's
        ///     internal decomposition — the thing eleven engineering-named sections could not do.
        /// </summary>
        private static void DrawPurpose(string text) =>
            ConvaiEditorTheme.WrappedLabel(text, ConvaiEditorTheme.SectionSummary);

        private static bool HasStatePolicy(SerializedObject serialized, DialogueState state)
        {
            SerializedProperty list = GazeProfileSerializedPaths.Find(serialized, "statePolicies");
            if (list == null || !list.isArray) return false;

            for (int i = 0; i < list.arraySize; i++)
            {
                SerializedProperty element = list.GetArrayElementAtIndex(i);
                SerializedProperty stateProperty = element.FindPropertyRelative("State");
                if (stateProperty != null && stateProperty.enumValueIndex == (int)state)
                    return true;
            }

            return false;
        }
    }
}
