using Convai.Modules.Emotion.Components;
using System;
using System.Collections.Generic;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Ownership;
using Convai.Editor.UI;
using Convai.Modules.Emotion.Profiles;
using Convai.Runtime.Embodiment;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.Emotion.Editor
{
    internal sealed partial class ConvaiEmotionEditorWindow
    {
        /// <summary>Namespaces this window's section fold state.</summary>
        private const string SectionHostId = "EmotionEditor";
        private Action _drawFaceMapping, _drawAuthoredExpressions, _drawRightNow, _drawLiveScores;

        // ------------------------------------------------------------------ shared scaffolding

        /// <summary>
        ///     The mode's one-paragraph intro. The caller adds the 6 px gap after it, except before a
        ///     message box, which brings its own.
        /// </summary>
        private static void DrawModeIntro(string text)
        {
            GUILayout.Space(ConvaiEditorTheme.SpaceM);
            ConvaiEditorTheme.WrappedLabel(text, ConvaiEditorTheme.BodyWrapped);
        }

        /// <summary>
        ///     Draws one section of the shared emotion config table through the section module —
        ///     the same section card the profile inspector draws, so the two surfaces that render this
        ///     table look identical.
        /// </summary>
        private static void DrawConfigSection(EmotionConfigSection section, Action drawFields) =>
            ConvaiEditorSections.Draw(
                SectionHostId, section.Id, section.Title, EmotionConfigDrawer.GlyphFor(section.Id), drawFields,
                section.ExpandedByDefault);

        /// <summary>
        ///     Draws the "this character has no personality asset" state, and reports whether the
        ///     caller should stop. Modes that edit profile fields have nothing to show without one.
        /// </summary>
        private bool RequireProfile(out ConvaiEmotionProfile profile)
        {
            profile = EmotionSetupService.ResolveAssignedProfile(Target);
            if (profile != null) return true;

            EmotionPersonality.DrawNoProfile(Target);
            return false;
        }

        // ------------------------------------------------------------------ setup

        private Action _drawCharacterType;
        private Action _runCharacterSetup;
        private CharacterDemeanor _setupCharacterType = CharacterDemeanor.Warm;
        private static readonly GUIContent SetUpButton = new("Set Up Emotions", "Creates and assigns an Emotion Profile for this character.");

        private void DrawSetupMode()
        {
            DrawSetupBody(_report.Preflight.Checks, _report.Findings, _report.IsConfigured,
                EmotionEditorStrings.SetupBlockedConsequence, SetUpButton,
                _runCharacterSetup ??= RunCharacterSetup, _drawCharacterType ??= DrawCharacterType);
        }

        private void RunCharacterSetup() => RunSetup(Target, _setupCharacterType, TargetsRechecked);
        private void DrawCharacterType() => _setupCharacterType = DrawCharacterTypePicker(_setupCharacterType);

        // ------------------------------------------------------------------ feel

        /// <summary>
        ///     Every setting, rendered from the same <see cref="EmotionConfigSections" /> table the
        ///     profile-asset inspector uses, so the two surfaces can never drift apart.
        /// </summary>
        private void DrawFeelMode()
        {
            DrawModeIntro(EmotionEditorStrings.FeelIntro);
            if (!RequireProfile(out ConvaiEmotionProfile profile)) return;
            GUILayout.Space(ConvaiEditorTheme.SpaceS);

            // Same promise the inspector makes: a character still on a personality the SDK ships
            // gets its own copy the moment anything here changes.
            using var edit = ConvaiOwnedEdit.Begin(profile, Target, EmotionPersonality.Copier);
            using var readOnly = new EditorGUI.DisabledScope(!edit.CanEdit);


            EmotionConfigDrawer.DrawAllSections(edit.Serialized, profile, Target, DrawConfigSection);
        }

        // ------------------------------------------------------------------ expressions

        /// <summary>
        ///     The content surface: the authored recipes, and — the reason this mode exists — the
        ///     mapping actually resolved against this character's own mesh.
        /// </summary>
        /// <remarks>
        ///     Removing the manual blendshape slot list took away the one place a user could see
        ///     what drives their face. Showing the resolved mapping puts that back, without
        ///     reintroducing an authoring surface that has to be maintained per rig.
        /// </remarks>
        private void DrawExpressionsMode()
        {
            DrawModeIntro(EmotionEditorStrings.ExpressionsIntro);
            if (!RequireProfile(out ConvaiEmotionProfile profile)) return;
            GUILayout.Space(ConvaiEditorTheme.SpaceS);

            ConvaiEditorSections.Draw(SectionHostId, "FaceMapping", "This Character's Face", ConvaiEditorGlyphs.Identity,
                _drawFaceMapping ??= DrawResolvedFaceMapping);
            ConvaiEditorSections.Draw(SectionHostId, "AuthoredExpressions", "Authored Expressions", ConvaiEditorGlyphs.Content,
                _drawAuthoredExpressions ??= DrawAuthoredExpressions);
        }

        private void DrawAuthoredExpressions()
        {
            ConvaiEmotionProfile profile = EmotionSetupService.ResolveAssignedProfile(Target);
            if (profile == null) return;

            using var edit = ConvaiOwnedEdit.Begin(profile, Target, EmotionPersonality.Copier);
            using var readOnly = new EditorGUI.DisabledScope(!edit.CanEdit);

            SerializedObject serialized = edit.Serialized;
            SerializedProperty recipes = serialized.FindProperty("expressionRecipes");
            if (recipes.arraySize == 0)
            {
                ConvaiEditorTheme.WrappedLabel(
                    "None authored, so Convai's built-in expressions are used. Add one only to " +
                    "art-direct a specific emotion for this character.",
                    ConvaiEditorTheme.CaptionWrapped);
            }

            EditorGUILayout.PropertyField(recipes, EmotionConfigLabels.For(recipes), true);

            GUILayout.Space(ConvaiEditorTheme.SpaceM);
            SerializedProperty material = serialized.FindProperty("materialBinding");
            EditorGUILayout.PropertyField(material, EmotionConfigLabels.For(material), true);
        }

        /// <summary>
        ///     What Convai resolved on this character's actual face, so the mapping is verifiable
        ///     rather than a black box.
        /// </summary>
        private void DrawResolvedFaceMapping()
        {

            string conventionText = _report.Preflight.Convention == RigConvention.Unknown
                ? "Not recognized"
                : $"{EmotionSetupService.DescribeConvention(_report.Preflight.Convention)} " +
                  $"({Mathf.RoundToInt(_report.Preflight.ConventionConfidence * 100f)}% match)";

            ConvaiEditorTheme.KeyValueRow(NamingConventionLabel, conventionText);
            ConvaiEditorTheme.KeyValueRow(ShapesAvailableLabel, _report.Preflight.ResolvedShapeCount.ToString());

            if (_report.Preflight.Convention == RigConvention.Unknown)
            {
                ConvaiEditorTheme.WrappedLabel(
                    "Convai could not match these blendshape names to a convention it knows, so most " +
                    "expressions have nothing to drive. Assign a Custom Rig Convention Map to map them " +
                    "yourself.",
                    ConvaiEditorTheme.CaptionWrapped);
                return;
            }

            List<SkinnedMeshRenderer> meshes = EmotionSetupService.ResolveFaceMeshes(Target);
            if (meshes.Count == 0) return;

            ConvaiEditorTheme.GroupCaption("Meshes");
            for (int i = 0; i < meshes.Count; i++)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(ConvaiEditorTheme.SpaceL);
                    ConvaiEditorTheme.WrappedLabel($"{meshes[i].name} · {meshes[i].sharedMesh.blendShapeCount} shapes",
                        ConvaiEditorTheme.CaptionWrapped);
                }
            }
        }

        // ------------------------------------------------------------------ live

        private void DrawLiveMode()
        {
            DrawModeIntro("What this character is feeling right now.");
            GUILayout.Space(ConvaiEditorTheme.SpaceS);
            DrawTimelineLink();

            ConvaiEditorSections.Draw(SectionHostId, "LiveRightNow", "Right Now", ConvaiEditorGlyphs.Live,
                _drawRightNow ??= DrawRightNow, accent: ConvaiEditorTheme.StatusInfo);
            ConvaiEditorSections.Draw(SectionHostId, "LiveScores", "Everything It Is Feeling", ConvaiEditorGlyphs.Blink,
                _drawLiveScores ??= DrawLiveScores, accent: ConvaiEditorTheme.StatusInfo);
        }

        private void DrawLiveScores() => DrawScoreBars(Target.Current);

        private void DrawRightNow()
        {
            EmotionReading reading = Target.Current;
            ConvaiEditorTheme.KeyValueRow(FeelingLabel, reading.IsNeutral ? "—" : reading.DominantLabel);
            ConvaiEditorTheme.KeyValueRow(StrengthLabel, reading.DominantScore.ToString("0.00"));
            ConvaiEditorTheme.KeyValueRow(HeldForLabel, $"{reading.DominantHoldSeconds:0.0}s");
            ConvaiEditorTheme.KeyValueRow(RestingMoodLabel,
                reading.MoodScore > 0.01f
                    ? $"{reading.MoodLabel} ({reading.MoodScore:0.00})"
                    : "neutral");

        }

        /// <summary>
        ///     The way into the emotion timeline, offered here because Live mode has already
        ///     answered the question the timeline cannot answer for itself: which character. It
        ///     used to be a top-level Convai menu row, which put a profiler in front of users who
        ///     had not set a character up yet.
        /// </summary>
        private void DrawTimelineLink()
        {
            if (ConvaiEditorTheme.GhostButtonRow(TimelineLinkContent) == 0)
            {
                ConvaiEmotionController target = Target;
                EditorApplication.delayCall += () => { if (target != null) ConvaiEmotionTimelineWindow.Open(target); };
            }
            GUILayout.Space(ConvaiEditorTheme.SpaceS);
        }

        private static readonly GUIContent TimelineLinkContent = new(
            "Open Emotion Timeline",
            "Charts this character's feelings, resting mood and transitions over time while you play.");

        private static readonly GUIContent NamingConventionLabel = new("Rig Type");
        private static readonly GUIContent ShapesAvailableLabel = new(EmotionEditorStrings.ShapesAvailable);
        private static readonly GUIContent FeelingLabel = new(EmotionEditorStrings.LiveFeeling);
        private static readonly GUIContent StrengthLabel = new(EmotionEditorStrings.LiveStrength);
        private static readonly GUIContent HeldForLabel = new(EmotionEditorStrings.LiveHeldFor);
        private static readonly GUIContent RestingMoodLabel = new(EmotionEditorStrings.LiveMood);

        /// <summary>One bar per emotion carrying a non-zero score, strongest first is not needed —
        /// vocabulary order is stable and therefore easier to read frame to frame.</summary>
        private static void DrawScoreBars(EmotionReading reading)
        {
            if (reading.AllScores == null || reading.AllScores.Count == 0)
            {
                ConvaiEditorTheme.WrappedLabel("Nothing yet.", ConvaiEditorTheme.CaptionWrapped);
                return;
            }

            foreach (KeyValuePair<string, float> entry in reading.AllScores)
            {
                if (entry.Value <= 0.001f) continue;

                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(entry.Key, GUILayout.Width(110f));
                    Rect bar = GUILayoutUtility.GetRect(0f, 14f, GUILayout.ExpandWidth(true));
                    bar.height = 10f;
                    bar.y += 2f;
                    ConvaiEditorTheme.FillRounded(bar, ConvaiEditorTheme.CardBg, 3f);
                    var filled = new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(entry.Value), bar.height);
                    ConvaiEditorTheme.FillRounded(filled, ConvaiEditorTheme.Accent, 3f);
                    GUILayout.Label(entry.Value.ToString("0.00"), GUILayout.Width(44f));
                }
            }
        }
    }
}
