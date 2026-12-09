using System;
using System.Collections.Generic;
using Convai.Editor.UI;
using Convai.Editor.Ownership;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Core.Diagnostics;
using Convai.Modules.Gaze.Data;
using Convai.Modules.Gaze.Providers;
using Convai.Runtime.Diagnostics;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.Gaze.Editor
{
    internal sealed partial class ConvaiGazeEditorWindow
    {
        /// <summary>One segment per <see cref="GazeAnchorAimMode" /> value, in declaration order.</summary>
        private static readonly GUIContent[] AimPointOptions =
        {
            new("Automatic", "A camera's exact position, lifted to eye line on any other anchor."),
            new("Exact", "The anchor's exact world position."),
            new("Offset", "The Aim Offset below, authored in the anchor's own space.")
        };

        /// <summary>One segment per <see cref="GazeFocusFidelity" /> value, in declaration order.</summary>
        private static readonly GUIContent[] FocusStyleOptions =
        {
            new("Relaxed", "Keeps subtle eye life and head gestures while focused. Right for dialogue characters."),
            new("Locked", "Suppresses look-aways while focused. Blinks and body turns remain.")
        };

        private const string SectionHostId = "GazeEditor";
        private Action _drawTargets, _drawAdvanced, _drawRightNow, _drawAngles, _drawRecent;
        private readonly GazeSnapshot _snapshot = new();
        private SerializedObject _feelSerialized;
        private Action<GazeProfileSection, Action> _drawFeelSection;

        // ------------------------------------------------------------------ feel

        /// <summary>Edits the selected character's full profile through the shared ownership path.</summary>
        private void DrawFeelMode()
        {
            GUILayout.Space(ConvaiEditorTheme.SpaceL);
            SerializedObject serialized = ControllerSerialized;
            SerializedProperty profileProperty = serialized.FindProperty("profile");
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(profileProperty, GazeEditorStrings.GazeProfileField);
            if (EditorGUI.EndChangeCheck()) serialized.ApplyModifiedProperties();
            var profile = profileProperty?.objectReferenceValue as ConvaiGazeProfile;
            if (profile == null)
            {
                GazePersonality.DrawNoProfile(Target);
                return;
            }
            if (_feelSerialized == null || _feelSerialized.targetObject != profile)
            {
                ReleaseFeelSerialized();
                _feelSerialized = new SerializedObject(profile);
            }
            using var edit = ConvaiOwnedEdit.Begin(_feelSerialized, Target, GazePersonality.Copier);
            using var readOnly = new EditorGUI.DisabledScope(!edit.CanEdit);
            bool changedBefore = GUI.changed;
            GazeProfileSections.DrawAll(edit.Serialized, profile, Target, _drawFeelSection ??= DrawFeelSection);
            GUI.changed = changedBefore;
        }

        private void DrawFeelSection(GazeProfileSection section, Action body) =>
            ConvaiEditorSections.Draw("ConvaiGazeEditorWindow.Feel", section.Id, section.Title, section.Glyph, body,
                defaultExpanded: section.ExpandedByDefault, accent: section.Accent);

        /// <summary>Releases the cached view when its profile changes or the window closes.</summary>
        private void ReleaseFeelSerialized()
        {
            _feelSerialized?.Dispose();
            _feelSerialized = null;
        }

        // ------------------------------------------------------------------ targets

        /// <summary>
        ///     Scene-wide: everything a character can decide to look at, plus the advanced
        ///     targeting fields evicted from the component inspector so its common path stays two
        ///     controls.
        /// </summary>
        private void DrawTargetsMode()
        {
            ConvaiEditorSections.Draw(SectionHostId, "Targets", GazeEditorStrings.TargetsTitle,
                ConvaiEditorGlyphs.Visibility, _drawTargets ??= DrawTargetsBody);
            ConvaiEditorSections.Draw(SectionHostId, "AdvancedTargeting", GazeEditorStrings.TargetsAdvancedTitle,
                ConvaiEditorGlyphs.Contract, _drawAdvanced ??= DrawAdvancedTargeting);
        }

        private void DrawTargetsBody()
        {
            DrawText(GazeEditorStrings.TargetsBody);
            GUILayout.Space(ConvaiEditorTheme.SpaceS);

            if (_targetRows.Count == 0) DrawText(GazeEditorStrings.TargetsEmpty);
            else
                for (int i = 0; i < _targetRows.Count; i++)
                    DrawTargetRow(_targetRows[i]);

            GUILayout.Space(ConvaiEditorTheme.SpaceM);
            DrawAddTargetButton();

            GUILayout.Space(ConvaiEditorTheme.SpaceXL);
        }

        /// <summary>One row of the Targets list: anything in the scene a character can decide to look at.</summary>
        private readonly struct GazeTargetRow
        {
            public GazeTargetRow(GameObject owner, string state)
            {
                Owner = owner;
                State = state;
            }

            public readonly GameObject Owner;

            /// <summary>Plain-English status, including which of the two target components it is.</summary>
            public readonly string State;
        }

        private readonly List<GazeTargetRow> _targetRows = new(8);

        /// <summary>
        ///     Rebuilds the scene's target list on the window's refresh rather than inside the draw
        ///     call.
        /// </summary>
        private void RefreshTargetRows()
        {
            _targetRows.Clear();

            ConvaiGazeTarget[] targets = ConvaiObjectFind.All<ConvaiGazeTarget>(FindObjectsInactive.Include);
            for (int i = 0; i < targets.Length; i++)
            {
                if (targets[i] == null) continue;
                _targetRows.Add(new GazeTargetRow(
                    targets[i].gameObject,
                    targets[i].isActiveAndEnabled ? "noticed while idle" : "disabled"));
            }
        }

        private static void DrawTargetRow(GazeTargetRow row)
        {
            if (row.Owner == null) return;

            const float gap = ConvaiEditorTheme.SpaceS;
            Rect rect = GUILayoutUtility.GetRect(0f, 20f, GUILayout.ExpandWidth(true));
            rect.xMin += ConvaiEditorTheme.ContentInset;
            ButtonScratch.text = row.Owner.name;
            // The state is measured too, so a long object name narrows its button rather than
            // pushing the state caption into a sliver where it wraps out of this 20px row.
            float stateWidth = ConvaiEditorTextMetrics.Width(ConvaiEditorTheme.CaptionWrapped, row.State);
            float buttonWidth = Mathf.Min(
                ConvaiEditorTheme.GhostButtonWidth(ButtonScratch), Mathf.Max(0f, rect.width - gap - stateWidth));

            if (ConvaiEditorTheme.GhostButton(new Rect(rect.x, rect.y, buttonWidth, rect.height), ButtonScratch))
            {
                GameObject owner = row.Owner;
                EditorApplication.delayCall += () =>
                {
                    if (owner == null) return;
                    EditorGUIUtility.PingObject(owner);
                    Selection.activeGameObject = owner;
                };
            }

            float stateX = rect.x + buttonWidth + gap;
            GUI.Label(
                new Rect(stateX, rect.y, Mathf.Max(0f, rect.xMax - stateX), rect.height),
                row.State, ConvaiEditorTheme.CaptionWrapped);
            GUILayout.Space(ConvaiEditorTheme.SpaceXXS);
        }

        private void DrawAddTargetButton()
        {
            GameObject selected = Selection.activeGameObject;
            bool canAdd = selected != null && selected.GetComponent<ConvaiGazeTarget>() == null;

            using (new EditorGUI.DisabledScope(!canAdd))
            {
                // Disabled under its own label; the reason goes in the caption below.
                ButtonScratch.text = canAdd
                    ? $"{GazeEditorStrings.TargetsAddButton} ({selected.name})"
                    : GazeEditorStrings.TargetsAddButton;

                // Inset like the text and fields around it, so the button shares their edges.
                Rect rect = GUILayoutUtility.GetRect(0f, 24f, GUILayout.ExpandWidth(true));
                rect.xMin += ConvaiEditorTheme.ContentInset;
                rect.xMax -= ConvaiEditorTheme.ContentInset;
                if (ConvaiEditorTheme.GhostButton(rect, ButtonScratch))
                {
                    GameObject picked = selected;
                    EditorApplication.delayCall += () =>
                    {
                        if (picked != null && picked.GetComponent<ConvaiGazeTarget>() == null)
                            Undo.AddComponent<ConvaiGazeTarget>(picked);
                    };
                }
            }

            if (!canAdd)
                ConvaiEditorTheme.FieldCaption(selected == null
                    ? "Select an object in the scene first."
                    : $"'{selected.name}' is already marked.");
        }

        /// <summary>
        ///     The controls the component inspector deliberately does not show. They exist for
        ///     split-screen, cutscene rigs, kiosks and presenters — roughly one project in ten —
        ///     and putting them on the first-run surface is what made that surface unreadable.
        /// </summary>
        private void DrawAdvancedTargeting()
        {
            DrawText(GazeEditorStrings.TargetsAdvancedBody);
            GUILayout.Space(ConvaiEditorTheme.SpaceXS);

            SerializedObject serialized = ControllerSerialized;

            DrawAdvancedField(serialized, "autoCreatePlayerAnchor", GazeEditorStrings.CreatePlayerAnchorAutomatically);
            DrawAnchorAim();
            ConvaiEditorTheme.EnumSegments(GazeEditorStrings.FocusStyle, FocusStyleOptions, serialized.FindProperty("focusFidelity"));
            DrawAdvancedField(serialized, "allowScriptedOverridesDuringExactFocus", GazeEditorStrings.LetScriptsOverrideLockedFocus);
            DrawAdvancedField(serialized, "lockBlocksGlances", GazeEditorStrings.IgnoreGlancesWhileFocused);
            DrawAdvancedField(serialized, "gazeRaySourceComponent", GazeEditorStrings.PlayerGazeRaySource);

            if (!serialized.ApplyModifiedProperties()) return;

            if (UnityEngine.Application.isPlaying)
            {
                // Play-mode edits go through the runtime properties so the live solve re-targets
                // immediately instead of on the next enable.
                Target.FocusFidelity = (GazeFocusFidelity)serialized
                    .FindProperty("focusFidelity").intValue;
                Target.AllowScriptedOverridesDuringExactFocus = serialized
                    .FindProperty("allowScriptedOverridesDuringExactFocus").boolValue;
                Target.LockBlocksGlances = serialized.FindProperty("lockBlocksGlances").boolValue;
            }
        }

        /// <summary>
        ///     Aim point and offset, which belong to the character's Gaze Player Anchor rather than
        ///     the Gaze component. With no anchor yet, choosing a non-default aim adds one.
        /// </summary>
        private void DrawAnchorAim()
        {
            PlayerAnchorTargetProvider provider = GazeSetupService.FindPlayerAnchor(Target);
            if (provider == null)
            {
                var chosen = (GazeAnchorAimMode)ConvaiEditorTheme.LabeledSegments(
                    GazeEditorStrings.AimPoint, AimPointOptions, (int)GazeAnchorAimMode.Auto);
                if (chosen == GazeAnchorAimMode.Auto) return;

                if (UnityEngine.Application.isPlaying)
                {
                    Target.PlayerAnchorAimMode = chosen;
                    return;
                }

                provider = GazeSetupService.EnsurePlayerAnchor(Target);
                if (provider == null) return;
                Undo.RecordObject(provider, "Set Gaze Aim Point");
                provider.AimMode = chosen;
                return;
            }

            var serialized = new SerializedObject(provider);
            // Read before the segments draw: a click changes the mode mid-event, and the offset row
            // appearing in that same event would ask the layout for a rect it never reserved.
            SerializedProperty aimMode = serialized.FindProperty("aimMode");
            bool aimsAtOffset = aimMode.enumValueIndex == (int)GazeAnchorAimMode.LocalOffset;

            ConvaiEditorTheme.EnumSegments(GazeEditorStrings.AimPoint, AimPointOptions, aimMode);
            // The anchor reads the offset only in the offset mode, so it is noise in the other two.
            if (aimsAtOffset)
                DrawAdvancedField(serialized, "localAimOffset", GazeEditorStrings.AimOffset);

            serialized.ApplyModifiedProperties();
        }

        private static void DrawAdvancedField(
            SerializedObject serialized, string fieldName, GUIContent label)
        {
            SerializedProperty property = serialized.FindProperty(fieldName);
            if (property == null) return;
            EditorGUILayout.PropertyField(property, label, true);
        }

        // ------------------------------------------------------------------ live

        private static readonly GUIContent LookingAtLabel = new(GazeEditorStrings.LiveLookingAt);
        private static readonly GUIContent CommittedLabel = new(GazeEditorStrings.LiveHowCommitted);
        private static readonly GUIContent EyesLabel = new(GazeEditorStrings.LiveEyes);
        private static readonly GUIContent BlinkLabel = new(GazeEditorStrings.LiveBlink);
        private static readonly GUIContent TurningLabel = new(GazeEditorStrings.LiveBodyTurning);
        private static readonly GUIContent OffTargetLabel = new(GazeEditorStrings.LiveOffTarget);
        private static readonly GUIContent PlayerLabel = new(GazeEditorStrings.LivePlayer);
        private static readonly GUIContent HeadLabel = new(GazeEditorStrings.LiveHead);
        private static readonly GUIContent ChestLabel = new(GazeEditorStrings.LiveChest);
        private static readonly GUIContent LeftEyeLabel = new(GazeEditorStrings.LiveLeftEye);
        private static readonly GUIContent RightEyeLabel = new(GazeEditorStrings.LiveRightEye);

        private void DrawLiveMode()
        {
            Target.CaptureSnapshot(_snapshot);

            ConvaiEditorSections.Draw(SectionHostId, "LiveRightNow", "Right Now", ConvaiEditorGlyphs.Live,
                _drawRightNow ??= DrawRightNow, accent: ConvaiEditorTheme.StatusInfo);
            ConvaiEditorSections.Draw(SectionHostId, "LiveAngles", "Angles", ConvaiEditorGlyphs.Range,
                _drawAngles ??= DrawAngles, accent: ConvaiEditorTheme.StatusInfo);
            if (_snapshot.RecentTrace.Count > 0)
                ConvaiEditorSections.Draw(SectionHostId, "LiveRecent", "What Just Happened", ConvaiEditorGlyphs.Routing,
                    _drawRecent ??= DrawRecent, accent: ConvaiEditorTheme.StatusInfo);
        }

        private void DrawRightNow()
        {
            ConvaiEditorTheme.KeyValueRow(LookingAtLabel, _snapshot.Reading.Target != null
                ? _snapshot.Reading.Target.name
                : _snapshot.Reading.TargetKind.ToString());
            ConvaiEditorTheme.KeyValueRow(ConvaiDialogueStateLabels.RowContent, ConvaiDialogueStateLabels.Name(_snapshot.DialogueState));
            ConvaiEditorTheme.KeyValueRow(CommittedLabel, _snapshot.Reading.Engagement.ToString("0.00"));
            ConvaiEditorTheme.KeyValueRow(EyesLabel, _snapshot.EyePhase);
            ConvaiEditorTheme.KeyValueRow(BlinkLabel, _snapshot.BlinkWeight.ToString("0.00"));
            ConvaiEditorTheme.KeyValueRow(TurningLabel, _snapshot.IsReorienting ? GazeEditorStrings.LiveYes : GazeEditorStrings.LiveNo);

            if (!float.IsNaN(_snapshot.AimErrorDegrees))
                ConvaiEditorTheme.KeyValueRow(OffTargetLabel, $"{_snapshot.AimErrorDegrees:0.0}°");
            if (_snapshot.PlayerAttention >= 0f)
                ConvaiEditorTheme.KeyValueRow(PlayerLabel, _snapshot.PlayerLooking ? "looking at it" : "looking away");

            // A whole line rather than a reading row: the useful part is which gate turned the
            // speaker away, a sentence that does not fit a fixed-height value column.
            ConvaiEditorTheme.Paragraph(
                $"Following the conversation: {_snapshot.SpeakerAttention}", ConvaiEditorTheme.CaptionWrapped);

        }

        private void DrawAngles()
        {
            ConvaiEditorTheme.KeyValueRow(HeadLabel, $"{_snapshot.HeadAngles.x:0.0}° / {_snapshot.HeadAngles.y:0.0}°");
            ConvaiEditorTheme.KeyValueRow(ChestLabel, $"{_snapshot.TorsoAngles.x:0.0}° / {_snapshot.TorsoAngles.y:0.0}°");
            ConvaiEditorTheme.KeyValueRow(LeftEyeLabel, $"{_snapshot.LeftEyeAngles.x:0.0}° / {_snapshot.LeftEyeAngles.y:0.0}°");
            ConvaiEditorTheme.KeyValueRow(RightEyeLabel, $"{_snapshot.RightEyeAngles.x:0.0}° / {_snapshot.RightEyeAngles.y:0.0}°");

        }

        private void DrawRecent()
        {
            for (int i = 0; i < _snapshot.RecentTrace.Count; i++)
            {
                TraceEntry entry = _snapshot.RecentTrace[i];
                GUILayout.Label($"[{entry.Time:0.0}s] {entry.Message}", ConvaiEditorTheme.MicroLabel);
            }
        }
    }
}
