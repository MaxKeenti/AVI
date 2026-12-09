using System;
﻿using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.ConfigurationWindow;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Runtime.Components;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai editor for <see cref="ConvaiPlayer" />: the local player's identity, a rolling
    ///     validation report on the scene's player setup, and the effective values in Play mode.
    /// </summary>
    [CustomEditor(typeof(ConvaiPlayer))]
    internal sealed class ConvaiPlayerEditor : ConvaiInspectorEditor
    {
        private Action _drawSetupCheckActions;

        private const string TitleText = "Convai Player";
        private const string SubtitleText = "Local player identity";

        /// <remarks>
        ///     It used to send the reader to "ConvaiManager" for the conversation mode. That is the
        ///     class name, not the component's name, and it is the wrong component besides: whether
        ///     the player talks hands free or push to talk is a Convai Room Manager setting.
        /// </remarks>
        private const string PurposeText =
            "Names the person playing, so transcripts and the conversation know who is speaking. " +
            "How the player talks — hands free or push to talk — is set on the Convai Room Manager.";

        private const string SectionIdentityId = "Identity";

        private static readonly GUIContent IdentitySection = new("Identity");

        private static readonly GUIContent ProjectSettingsButton = new(
            "Open Settings", "Opens " + ConvaiEditorMenu.SettingsPage + ".");

        private static readonly GUIContent RecheckButton = new(
            "Recheck", "Re-run the checks above against the scene as it stands now.");

        private static readonly GUIContent EffectiveNameLabel = new(
            "Player Name", "The name this player is actually using right now.");

        private static readonly GUIContent EffectiveIdLabel = new(
            "Player ID", "The local identity transcripts use. A rename keeps it.");

        private static readonly GUIContent EffectiveColorLabel = new(
            "Name Tag Color", "The color this player is drawn in right now.");

        /// <summary>The Validation checks, rebuilt by <see cref="OnRefresh" />.</summary>
        private readonly List<ConvaiSetupFinding> _checks = new();

        private ConvaiModuleFindingSeverity _worst;
        private SerializedProperty _nameTagColorProp;
        private ConvaiPlayer _player;
        private SerializedProperty _playerIdProp;
        private SerializedProperty _playerNameProp;

        protected override string Title => TitleText;
        protected override string Subtitle => SubtitleText;
        protected override string Purpose => PurposeText;

        /// <summary>The player's setup status, from the Validation checks.</summary>
        protected override ConvaiChipFacts? ChipFacts =>
            SetupFacts(true, _worst);

        protected override void OnEnable()
        {
            base.OnEnable();
            _drawSetupCheckActions = DrawSetupCheckActions;

            _player = (ConvaiPlayer)target;
            _playerNameProp = serializedObject.FindProperty("_playerName");
            _playerIdProp = serializedObject.FindProperty("_playerId");
            _nameTagColorProp = serializedObject.FindProperty("_nameTagColor");
        }

        /// <summary>The scene report behind the checks is heavy, so it is read at most twice a second.</summary>
        protected override double RefreshIntervalSeconds => 0.5d;

        /// <summary>
        ///     Re-reads the scene report and rebuilds the checks. Product names, not class names: a
        ///     reader looking for "ConvaiManager" in the Add Component menu does not find it; they are
        ///     looking for Convai Manager.
        /// </summary>
        protected override void OnRefresh()
        {
            _checks.Clear();
            if (_playerNameProp == null)
            {
                _worst = ConvaiModuleFindingSeverity.Ok;
                return;
            }

            ConvaiSceneSetupApi.ValidationReport report = ConvaiSceneSetupApi.ValidateCurrentScene();
            bool nameMissing = (_playerNameProp.stringValue?.Trim() ?? string.Empty).Length == 0;
            bool managerMissing = report.TryGetFinding(
                ConvaiSceneSetupApi.ManagerMissingFindingId, out ConvaiSetupFinding managerFinding);
            bool severalPlayers = report.TryGetFinding(
                ConvaiSceneSetupApi.PlayerMultipleFindingId, out ConvaiSetupFinding playersFinding);

            _checks.Add(new ConvaiSetupFinding(
                "player.name",
                nameMissing ? ConvaiModuleFindingSeverity.Warning : ConvaiModuleFindingSeverity.Ok,
                "Player Name",
                nameMissing
                    ? "Set Player Name. It is what transcripts and the Console call this person, and " +
                      "an unnamed player is hard to follow in either."
                    : null));

            _checks.Add(new ConvaiSetupFinding(
                ConvaiSceneSetupApi.ManagerMissingFindingId,
                managerMissing ? managerFinding.Severity : ConvaiModuleFindingSeverity.Ok,
                "Convai Manager",
                managerMissing
                    ? "Add a Convai Manager. It starts Convai for the scene, and without one this " +
                      "player never joins a conversation."
                    : null));

            _checks.Add(new ConvaiSetupFinding(
                ConvaiSceneSetupApi.PlayerMultipleFindingId,
                severalPlayers ? playersFinding.Severity : ConvaiModuleFindingSeverity.Ok,
                "Conversation Player",
                severalPlayers ? playersFinding.Message : null));

            _worst = ConvaiSetupStatus.Worst(_checks);
        }

        protected override void DrawBody()
        {
            // The identity fields are the whole point of this inspector; without them there is nothing
            // bespoke left to draw, so fall through to the attribute-driven renderer rather than
            // showing an empty page.
            if (_playerNameProp == null || _playerIdProp == null || _nameTagColorProp == null)
            {
                DrawGeneratedSections();
                return;
            }

            DrawIdentitySection();
            DrawSetupCheck(_checks, _drawSetupCheckActions);
        }

        /// <remarks>
        ///     A player's name and id can be set from code while the game runs, which is the only
        ///     reason the Live section exists.
        /// </remarks>
        protected override bool HasLiveRows => true;

        /// <remarks>
        ///     Readings, not disabled fields. Three greyed-out text boxes are the shape of a form
        ///     somebody has switched off, and a reader tries to type in them; these are the same
        ///     two-column readout every other Convai inspector reports a running scene with. The
        ///     colour is drawn as a swatch because a colour is the one value a name cannot carry.
        /// </remarks>
        protected override void DrawLiveRows()
        {
            string liveName = _player.PlayerName;
            string liveId = _player.PlayerId;

            Theme.KeyValueRow(
                EffectiveNameLabel,
                string.IsNullOrWhiteSpace(liveName) ? "Not set" : liveName,
                string.IsNullOrWhiteSpace(liveName) ? Theme.StatusWarn : Theme.TextPrimary);

            Theme.KeyValueRow(EffectiveIdLabel, liveId);

            DrawColorRow(EffectiveColorLabel, _player.NameTagColor);
        }

        /// <summary>A reading whose value is a colour swatch rather than text.</summary>
        private static void DrawColorRow(GUIContent label, Color color)
        {
            Rect row = GUILayoutUtility.GetRect(0f, Theme.ReadingRowHeight, GUILayout.ExpandWidth(true));
            float x = row.x + Theme.ContentInset;
            float keyWidth = Mathf.Min(Theme.ReadingLabelWidth, Mathf.Max(0f, row.width - Theme.ContentInset));

            GUI.Label(new Rect(x, row.y, keyWidth, row.height), label, Theme.ReadingLabel);

            var swatch = new Rect(x + keyWidth, row.y + 3f, 44f, row.height - 6f);
            Theme.FillRounded(swatch, color, 3f);
            Theme.StrokeRounded(swatch, Theme.CardBorder, 3f);
        }

        private void DrawIdentitySection()
        {
            DrawSection(SectionIdentityId, IdentitySection, Glyphs.Identity, () =>
            {
                EditorGUILayout.PropertyField(_playerNameProp, ConvaiInspectorContent.PlayerName);

                EditorGUILayout.PropertyField(_playerIdProp, ConvaiInspectorContent.PlayerId);
                EditorGUILayout.PropertyField(_nameTagColorProp, ConvaiInspectorContent.PlayerNameTagColor);
            });
        }

        /// <summary>Additional information and actions shown below the setup checks.</summary>
        private void DrawSetupCheckActions()
        {
            string playerId = _playerIdProp.stringValue?.Trim() ?? string.Empty;
            Theme.WrappedLabel(
                playerId.Length == 0
                    ? "Player ID is empty. It is set once from Player Name when the player is first used, " +
                      "and keeps that value when the name changes."
                    : $"Transcripts use the ID '{playerId}'. Renaming the player " +
                      "keeps the ID. It is local to this scene, not the end-user ID sent to Convai.",
                Theme.MutedWrapped);

            GUILayout.Space(Theme.SpaceXS);

            int clicked = Theme.GhostButtonRow(RecheckButton, ProjectSettingsButton);
            if (clicked == 0)
                InvalidateRefresh();
            else if (clicked == 1)
                ConvaiConfigurationWindowEditor.OpenSettingsWindow();
        }
    }
}
