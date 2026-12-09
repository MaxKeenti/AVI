using Convai.Domain.Embodiment.Modules;
using System;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Core;
using Convai.Modules.Gaze.Core.Diagnostics;
using Convai.Modules.Gaze.Data;
using Convai.Modules.Gaze.Editor;
using Convai.Modules.Gaze.Providers;
using Convai.Runtime.Diagnostics;
using UnityEditor;
using UnityEngine;
using Convai.Editor.Ownership;
using Convai.Editor.UI;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Modules.Gaze.Editor
{
    /// <summary>
    ///     The Gaze component's inspector, and the module's primary product surface.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>The design decision that shapes everything here.</b> Gaze already works with no
    ///         configuration: it resolves the head, neck and eye bones from the avatar, creates a
    ///         player anchor on the main camera, and runs on SDK defaults with no profile asset.
    ///         Add the component, press Play, and the character looks at you.
    ///     </para>
    ///     <para>
    ///         The previous inspector never said so. It opened five expanded sections and led with
    ///         eight controls named <i>Player Anchor Override</i>, <i>Aim Point</i>, <i>Local Aim
    ///         Offset</i>, <i>Focus Fidelity</i>, <i>Allow Scripted Overrides</i>, <i>Lock Blocks
    ///         Glances</i> and <i>Auto Create Player Anchor</i>, plus a paragraph about priority
    ///         tiers and interest budgets. It read like a system that must be configured before it
    ///         will do anything.
    ///     </para>
    ///     <para>
    ///         So this surface's job is the opposite of Body Animation's, whose inspector had to
    ///         <em>get the module working</em>. This one has to <b>prove it is already working and
    ///         hand over the one dial that matters</b>. Only a rig it cannot drive produces a
    ///         "not working" state; everything else is a suggestion, not a warning.
    ///     </para>
    ///     <para>
    ///         Deliberately narrow. The full profile surface, scene-wide target authoring, the rig
    ///         report and the six advanced targeting fields live in
    ///         <see cref="ConvaiGazeEditorWindow" />, reached from the footer link. Cramming those in
    ///         here is what made the previous version unusable.
    ///     </para>
    /// </remarks>
    [CustomEditor(typeof(ConvaiGazeController))]
    internal sealed class ConvaiGazeControllerEditor : ConvaiInspectorEditor
    {
        private const string SectionPersonality = "Personality";
        private const string SectionWhoItWatches = "WhoItWatches";
        private const int TraceTailLength = 5;

        /// <summary>The assigned Gaze Profile, editable even when the character uses SDK defaults.</summary>
        private SerializedProperty _profile;
        private SerializedProperty _eyeContactMode;
        private SerializedProperty _attendToSpeaker;

        private readonly GazeSnapshot _snapshot = new();
        private ConvaiGazeReport _report;

        /// <summary>The personality asset's serialized view, rebuilt only when the asset changes.</summary>
        private SerializedObject _profileSerialized;

        protected override void OnEnable()
        {
            base.OnEnable();
            _profile = serializedObject.FindProperty("profile");
            _eyeContactMode = serializedObject.FindProperty("eyeContactMode");
            _attendToSpeaker = serializedObject.FindProperty("attendToSpeaker");
        }

        protected override string Title => "Gaze";

        protected override string Subtitle => "Eye & head contact";

        protected override string Purpose =>
            "Aims the character's eyes, head and body at whoever it is talking to — with idle " +
            "life, blinking, nodding, and full-body turns for anything far off to the side. " +
            "No setup beyond adding this component.";

        protected override ConvaiChipFacts? ChipFacts => _report.ChipFacts;
        protected override ConvaiSetupTone Tone => ConvaiGazeReport.Tone;
        protected override string TroubleshooterModuleId => ModuleIds.Gaze;

        /// <summary>Whether the controller started: enabled, on an active GameObject.</summary>
        private bool IsRunning => ((ConvaiGazeController)target).isActiveAndEnabled;

        /// <summary>
        ///     The preflight — component scans, an avatar walk, a camera lookup — on the template's
        ///     throttled refresh. None of what it inspects can change faster than a user can act.
        /// </summary>
        protected override void OnRefresh()
        {
            _report = ConvaiGazeReport.For((ConvaiGazeController)target);
        }

        /// <summary>
        ///     A character whose rig cannot drive gaze, or whose controller never started, has nothing
        ///     live to show.
        /// </summary>
        protected override bool HasLiveRows => _report.Preflight.IsFunctional && IsRunning;

        protected override void DrawBody()
        {
            var controller = (ConvaiGazeController)target;

            if (!_report.Preflight.IsFunctional)
                DrawSetupCheck(_report.Preflight.Checks, blockerConsequence: GazeEditorStrings.SetupBlockedConsequence);
            else
            {
                RunAfterPass(ConvaiSetupChecklist.DrawRows(_report.Preflight.Checks, Tone, issuesOnly: true));
                DrawPersonalitySection(controller);
                DrawWhoItWatchesSection(controller);
            }
        }

        // ------------------------------------------------------------------ personality

        private void DrawPersonalitySection(ConvaiGazeController controller)
        {
            DrawSection(SectionPersonality, "Personality", ConvaiEditorGlyphs.Profile, () =>
            {
                ConvaiEditorProfileField.Draw(_profile, GazeEditorStrings.GazeProfileField);

                // Re-read after the field: the user may have just assigned or cleared it, and the
                // dials below must not be drawn against the previous asset for a frame.
                var profile = _profile.objectReferenceValue as ConvaiGazeProfile;
                using (ConvaiPersonalityBlockScope block = GazePersonality.BeginBlock(profile, controller))
                {
                    if (!block.HasAsset) return;
                    if (_profileSerialized == null || _profileSerialized.targetObject != profile)
                    {
                        _profileSerialized?.Dispose();
                        _profileSerialized = new SerializedObject(profile);
                    }
                    GazePersonality.DrawDials(profile, _profileSerialized, controller);
                }
            },
            // Read from the bound property, not GazeSetupService.ResolveAssignedProfile: the
            // service builds a SerializedObject per call, and this runs on every repaint of a
            // surface that repaints continuously in Play Mode. Gaze has no preset indirection, so
            // both read the same field.
            summary: ConvaiEditorProfileField.Summarize(
                _profile.objectReferenceValue,
                GazePersonality.IsCustomized(_profile.objectReferenceValue as ConvaiGazeProfile)));
        }

        // ------------------------------------------------------------------ who it watches

        /// <summary>
        ///     Two controls. Everything the previous version showed here — auto-create, aim point,
        ///     aim offset, focus fidelity, scripted overrides, glance blocking, the live provider
        ///     list and the arbitration paragraph — is in the editor window's Targets tab, where
        ///     the roughly one project in ten that needs it can find it.
        /// </summary>
        private void DrawWhoItWatchesSection(ConvaiGazeController controller)
        {
            DrawSection(SectionWhoItWatches, "Who It Looks At", ConvaiEditorGlyphs.Discovery, () =>
            {
                // The value lives on the character's Gaze Player Anchor; assigning one in Edit Mode
                // adds that component so the choice is saved with the scene.
                PlayerAnchorTargetProvider provider = GazeSetupService.FindPlayerAnchor(controller);
                Transform explicitAnchor = provider != null ? provider.ExplicitAnchor : null;
                EditorGUI.BeginChangeCheck();
                var assigned = (Transform)EditorGUILayout.ObjectField(new GUIContent(
                    "Who Is The Player?",
                    "Leave empty and the character watches the main camera — right for almost every " +
                    "project. Set this for split-screen, multiplayer, or a cutscene rig. Saved on the " +
                    "character's Player Anchor."), explicitAnchor, typeof(Transform), true);
                if (EditorGUI.EndChangeCheck())
                {
                    GazeSetupService.SetPlayerAnchor(controller, assigned);
                    explicitAnchor = assigned;
                }

                DrawResolvedAnchorHint(explicitAnchor);
                EditorGUILayout.Space(Theme.SpaceXXS);
                DrawEyeContactPopup(controller);
                EditorGUILayout.Space(Theme.SpaceXXS);
                DrawAttendToSpeakerField(controller);
            });
        }

        /// <summary>
        ///     What an empty "Who Is The Player?" field actually resolves to. Without this the field
        ///     is ambiguous — empty could read as "broken" as easily as "the main camera".
        /// </summary>
        private void DrawResolvedAnchorHint(Transform explicitAnchor)
        {
            string resolved;
            if (explicitAnchor != null)
            {
                resolved = $"→ {explicitAnchor.name}";
            }
            else
            {
                Transform view = GazeSetupService.ResolveSceneView(out _, out string label);
                resolved = view != null
                    ? $"→ {view.name} ({label})"
                    : "→ no camera found yet — the main camera will be used once one exists";
            }

            // A caption like the ones under the other fields here: one fixed 14px line in the field
            // column cut the no-camera sentence off at a normal Inspector width.
            Theme.FieldCaption(resolved);
        }

        /// <summary>
        ///     The eye-contact mode as four plain-English choices with a sentence each, drawn
        ///     through a display-name table so the serialized enum is untouched — renaming it would
        ///     be a breaking public API change for no user benefit. Segments rather than a popup,
        ///     so every choice is visible; the display order differs from the enum's, so this maps
        ///     through <see cref="EyeContactOrder" /> instead of drawing the enum directly.
        /// </summary>
        private void DrawEyeContactPopup(ConvaiGazeController controller)
        {
            var current = (GazeEyeContactMode)_eyeContactMode.enumValueIndex;
            int index = Array.IndexOf(EyeContactOrder, current);
            if (index < 0) index = 0;

            EditorGUI.BeginChangeCheck();
            int next = Theme.LabeledSegments(GazeEditorStrings.EyeContactStyle, EyeContactLabels, index, _eyeContactMode);
            if (EditorGUI.EndChangeCheck())
            {
                _eyeContactMode.enumValueIndex = (int)EyeContactOrder[next];
                serializedObject.ApplyModifiedProperties();
                if (EditorApplication.isPlaying) controller.EyeContactMode = EyeContactOrder[next];
            }

            Theme.FieldCaption(EyeContactDescriptions[next]);
        }

        /// <summary>
        ///     Whether the character follows other people's turns. Drawn as segments named after
        ///     the enum's four values (they already read as English) with a sentence under it,
        ///     because the difference between the modes is a scene decision rather than a strength.
        /// </summary>
        private void DrawAttendToSpeakerField(ConvaiGazeController controller)
        {
            EditorGUI.BeginChangeCheck();
            Theme.EnumSegments(FollowsConversationLabel, AttendToSpeakerOptions, _attendToSpeaker);
            if (EditorGUI.EndChangeCheck() && EditorApplication.isPlaying)
            {
                serializedObject.ApplyModifiedProperties();
                controller.AttendToSpeaker = (GazeSpeakerAttention)_attendToSpeaker.intValue;
            }

            Theme.FieldCaption(AttendToSpeakerDescription(_attendToSpeaker.intValue));
        }

        private static readonly GUIContent FollowsConversationLabel = new(
            "Follows The Conversation",
            "Whether this character turns to whoever else is speaking, while it is not in its own turn.");

        /// <summary>One segment per <see cref="GazeSpeakerAttention" /> value, in declaration order.</summary>
        private static readonly GUIContent[] AttendToSpeakerOptions =
        {
            new("Off", "Follows only its own conversation."),
            new("Player", "Turns to you while you speak; ignores other characters' turns."),
            new("Characters", "Turns to other characters that are speaking; ignores your turn."),
            new("Anyone", "Turns to whoever is talking, you or another character.")
        };

        private static string AttendToSpeakerDescription(int value) => (GazeSpeakerAttention)value switch
        {
            GazeSpeakerAttention.Off =>
                "Never turns to anyone else's turn — its gaze follows only its own conversation.",
            GazeSpeakerAttention.Player =>
                "Turns to you while you speak, and ignores other characters' turns.",
            GazeSpeakerAttention.Characters =>
                "Turns to another character that is speaking, and does not react to your own turn.",
            _ =>
                "Turns to whoever is talking, you or another character — and stands aside while it " +
                "is the one being spoken to."
        };

        private static readonly GazeEyeContactMode[] EyeContactOrder =
        {
            GazeEyeContactMode.Natural,
            GazeEyeContactMode.SpeakingFocus,
            GazeEyeContactMode.ConversationLock,
            GazeEyeContactMode.AlwaysLock
        };

        /// <summary>Short segment names in <see cref="EyeContactOrder" />; the tooltip keeps the full meaning.</summary>
        private static readonly GUIContent[] EyeContactLabels =
        {
            new("Natural", "Natural. Looks at you, glances away naturally — like a person."),
            new("Focused", "Focused while speaking. Locks on while it talks, natural the rest of the time."),
            new("Held",
                "Holds eye contact in conversation. Never looks away mid-conversation, and still has a " +
                "life of its own when idle."),
            new("Always",
                "Always holds eye contact. Stares at the player at all times, including idle — for " +
                "kiosks and presenters.")
        };

        private static readonly string[] EyeContactDescriptions =
        {
            "Looks at you, glances away naturally — like a person.",
            "Locks on while it talks, natural the rest of the time.",
            "Never looks away mid-conversation. Still has a life of its own when idle.",
            "Stares at the player at all times, including idle. For kiosks and presenters."
        };

        // ------------------------------------------------------------------ live

        protected override void DrawLiveRows()
        {
            ((ConvaiGazeController)target).CaptureSnapshot(_snapshot);

            string targetName = _snapshot.Reading.Target != null
                ? _snapshot.Reading.Target.name
                : _snapshot.Reading.TargetKind == GazeTargetKind.None
                    ? "nothing"
                    : _snapshot.Reading.TargetKind.ToString();

            using (new EditorGUILayout.HorizontalScope())
            {
                Theme.LiveCell(GazeEditorStrings.LiveLookingAt, targetName, Theme.AccentBright, 130f);
                Theme.LiveCell(ConvaiDialogueStateLabels.RowLabel, ConvaiDialogueStateLabels.Name(_snapshot.DialogueState), Theme.StatusInfo, 110f);
                Theme.LiveCell(GazeEditorStrings.LiveHowCommitted, _snapshot.Reading.Engagement.ToString("0.00"),
                    Theme.TextPrimary, 100f);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                Theme.LiveCell(GazeEditorStrings.LiveEyes, _snapshot.EyePhase, Theme.TextPrimary, 130f);
                Theme.LiveCell(GazeEditorStrings.LiveBlink, _snapshot.BlinkWeight.ToString("0.00"), Theme.TextPrimary, 110f);
                Theme.LiveCell(GazeEditorStrings.LiveBodyTurning, _snapshot.IsReorienting ? GazeEditorStrings.LiveYes : GazeEditorStrings.LiveNo,
                    _snapshot.IsReorienting ? Theme.StatusWarn : Theme.TextPrimary, 100f);
            }

            // How far off the target the eyes actually are, composed. Worth its own row
            // because it is the one question anyone watching a close-up asks out loud, and
            // until it had a number the answer was an argument.
            using (new EditorGUILayout.HorizontalScope())
            {
                bool measurable = !float.IsNaN(_snapshot.AimErrorDegrees);
                Theme.LiveCell(
                    GazeEditorStrings.LiveOffTarget,
                    measurable ? $"{_snapshot.AimErrorDegrees:0.0}°" : "—",
                    !measurable ? Theme.TextPrimary
                        : _snapshot.AimErrorDegrees > 3f ? Theme.StatusWarn : Theme.TextPrimary,
                    130f);
                Theme.LiveCell(
                    GazeEditorStrings.LiveLookingAtAFace,
                    _snapshot.TargetHasFace ? GazeEditorStrings.LiveYes : GazeEditorStrings.LiveNo,
                    Theme.TextPrimary, 110f);
                Theme.LiveCell(GazeEditorStrings.LiveLook, _snapshot.LookNature, Theme.TextPrimary, 100f);
            }

            // Conversation attention gets a whole line rather than a cell: when a character
            // is NOT following the speaker, the useful information is which gate turned the
            // speaker away, and that does not fit in a value column.
            Theme.Paragraph(
                $"Following the conversation: {_snapshot.SpeakerAttention}",
                Theme.MicroLabel);

            if (_snapshot.RecentTrace.Count > 0)
            {
                EditorGUILayout.Space(Theme.SpaceXS);
                int first = Mathf.Max(0, _snapshot.RecentTrace.Count - TraceTailLength);
                for (int i = first; i < _snapshot.RecentTrace.Count; i++)
                {
                    TraceEntry entry = _snapshot.RecentTrace[i];
                    GUILayout.Label($"[{entry.Time:0.0}s] {entry.Message}", Theme.MicroLabel);
                }
            }
        }

        // ------------------------------------------------------------------ footer

        private static readonly GUIContent OpenGazeEditorButton = new(
            "Open Gaze Editor",
            "The full personality surface, scene-wide target authoring, the optional components and the " +
            "advanced targeting fields.");

        protected override void DrawFooter()
        {
            if (!_report.Preflight.IsFunctional) return;

            var controller = (ConvaiGazeController)target;
            EditorGUILayout.Space(Theme.SpaceS);
            // The only documented route to the deeper surface. The full personality surface,
            // scene-wide target authoring, the optional extras and the advanced targeting fields live
            // there, never here.
            if (Theme.GhostButtonLayout(OpenGazeEditorButton))
                ConvaiGazeEditorWindow.ShowFor(controller);
        }
    }

    /// <summary>
    ///     Scene-view gaze gizmos for the selected character.
    /// </summary>
    /// <remarks>
    ///     Draws in Edit Mode too. The module's hardest-to-discover requirement — the head bone's
    ///     local +Z must be the character's visual forward — used to be verifiable only by pressing
    ///     Play and watching the character stare sideways. The rest-forward ray makes it visible
    ///     while authoring, alongside the line to whoever this character treats as the player.
    /// </remarks>
    internal static class ConvaiGazeGizmoDrawer
    {
        // Gizmo colours carry the same meanings as the inspector's, so they come from the same
        // tokens: brand green = what it is looking at, info blue = the head chain, warn amber = the
        // player anchor.
        private static Color TargetColor => Theme.Fade(Theme.Accent, 0.9f);
        private static Color HeadColor => Theme.Fade(Theme.StatusInfo, 0.75f);
        private static Color AnchorColor => Theme.Fade(Theme.StatusWarn, 0.6f);

        /// <summary>
        ///     Resolved head bone and player anchor for the character the gizmo last drew.
        /// </summary>
        /// <remarks>
        ///     Both resolves are expensive relative to a gizmo callback — a full
        ///     <c>GetComponentsInChildren&lt;Transform&gt;</c> walk and a <see cref="SerializedObject" />
        ///     construction — and this runs on every Scene view repaint, which is continuous while
        ///     the user is orbiting. Neither answer can change without a selection change or an
        ///     inspector edit, so a short-lived cache is exact rather than approximate.
        /// </remarks>
        private const double EditTimeResolveIntervalSeconds = 0.5d;

        private static ConvaiGazeController _cachedController;
        private static Transform _cachedHead;
        private static Transform _cachedAnchor;
        private static double _nextEditTimeResolve;

        [DrawGizmo(GizmoType.Selected | GizmoType.Active, typeof(ConvaiGazeController))]
        private static void DrawGazeGizmos(ConvaiGazeController controller, GizmoType gizmoType)
        {
            if (UnityEngine.Application.isPlaying) DrawRuntimeGizmos(controller);
            else DrawEditTimeGizmos(controller);
        }

        /// <summary>Refreshes the edit-time cache when it is stale or aimed at another character.</summary>
        private static void EnsureEditTimeCache(ConvaiGazeController controller)
        {
            if (_cachedController == controller &&
                EditorApplication.timeSinceStartup < _nextEditTimeResolve)
                return;

            _cachedController = controller;
            _nextEditTimeResolve = EditorApplication.timeSinceStartup + EditTimeResolveIntervalSeconds;
            _cachedHead = ConvaiRigBoneResolver.Resolve(GazeSetupService.ResolveRoot(controller)).Head;
            _cachedAnchor = ResolveEditTimeAnchor(controller);
        }

        private static void DrawRuntimeGizmos(ConvaiGazeController controller)
        {
            var chain = controller.Chain;
            if (chain == null || !chain.IsBound || !chain.HasHeadChain) return;

            Vector3 headPivot = chain.HeadPivotPosition;
            Vector3 headForward = chain.CurrentEyeRestForward;
            if (headForward.sqrMagnitude > 1e-6f)
            {
                Gizmos.color = HeadColor;
                Gizmos.DrawRay(headPivot, headForward.normalized * 0.6f);
            }

            GazeReading reading = controller.Current;
            if (reading.TargetKind == GazeTargetKind.None) return;

            Gizmos.color = TargetColor;
            Gizmos.DrawLine(chain.EyeCenterPosition, reading.WorldPoint);
            Gizmos.DrawWireSphere(reading.WorldPoint, 0.05f);
        }

        /// <summary>
        ///     Edit-time: the head pivot, the direction the head believes is forward, and a line to
        ///     whoever this character treats as the player. All three are questions a user
        ///     otherwise has to guess at.
        /// </summary>
        private static void DrawEditTimeGizmos(ConvaiGazeController controller)
        {
            EnsureEditTimeCache(controller);

            Transform head = _cachedHead;
            if (head == null) return;

            Gizmos.color = HeadColor;
            Gizmos.DrawWireSphere(head.position, 0.03f);
            Gizmos.DrawRay(head.position, head.forward * 0.5f);

            Transform anchor = _cachedAnchor;
            if (anchor == null) return;

            Gizmos.color = AnchorColor;
            Gizmos.DrawLine(head.position, anchor.position);
            Gizmos.DrawWireCube(anchor.position, Vector3.one * 0.06f);
        }

        private static Transform ResolveEditTimeAnchor(ConvaiGazeController controller)
        {
            PlayerAnchorTargetProvider provider = GazeSetupService.FindPlayerAnchor(controller);
            if (provider != null && provider.ExplicitAnchor != null) return provider.ExplicitAnchor;
            return GazeSetupService.ResolveSceneView(out _, out _);
        }
    }
}
