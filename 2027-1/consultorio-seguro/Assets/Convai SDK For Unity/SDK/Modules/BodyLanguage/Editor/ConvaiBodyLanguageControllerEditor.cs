using Convai.Domain.Embodiment.Modules;
using System.Collections.Generic;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Modules.BodyLanguage.Components;
using Convai.Modules.BodyLanguage.Core.Diagnostics;
using Convai.Modules.BodyLanguage.Data;
using Convai.Modules.BodyLanguage.Editor.AI;
using Convai.Runtime.Diagnostics;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Modules.BodyLanguage.Editor
{
    /// <summary>
    ///     Convai inspector for <see cref="ConvaiBodyLanguageController" />. Outside Play mode it
    ///     runs <see cref="BodyLanguageSetupService" /> and reports what this character's rig can and
    ///     cannot do — so a rig that will never move says so before the user presses anything. In
    ///     Play mode it adds the live readout (inert/active, dialogue state, smoothed policy values,
    ///     recent trace tail) sourced from the controller's snapshot.
    /// </summary>
    [CustomEditor(typeof(ConvaiBodyLanguageController))]
    internal sealed class ConvaiBodyLanguageControllerEditor : ConvaiInspectorEditor
    {
        private const int TraceTailLength = 6;

        private const string TitleText = "Body Language";
        private const string SubtitleText = "Posture, breath & gesture";

        private const string PurposeText =
            "Body Animation moves the body; Body Language makes it speak — gesticulation, posture, " +
            "breathing, and embodied listening, per dialogue state.";

        /// <summary>Stable ids for persisted section expansion. Never localise them.</summary>
        private const string SectionProfile = "Profile";
        private System.Action _drawSwitchedOff;
        private const string BodyLanguageBlockedConsequence =
            "Body Language cannot move this character until what is marked Blocked above is resolved.";

        private static readonly GUIContent ProfileSection = new("Profile");
        private static readonly GUIContent SharingSection = new("Sharing This Body");
        private static readonly GUIContent PostureCaption = new("Posture (Target → Current)");
        private static readonly GUIContent BreathCaption = new("Breath");
        private static readonly GUIContent TraceCaption = new("Recent Trace");
        private static readonly GUIContent SwitchedOffCaption = new("Switched Off On This Profile");

        private static readonly GUIContent ModuleLabel = new("Feature");
        private static readonly GUIContent ProfileNameLabel = new("Profile");
        private static readonly GUIContent RigLabel = new("Rig");
        private static readonly GUIContent ProceduralLimbsLabel = new("Procedural Limbs");
        private static readonly GUIContent GesticulationLabel = new("Gesticulation");
        private static readonly GUIContent ListeningPostureLabel = new("Listening Posture");
        private static readonly GUIContent PostureLabel = new("Posture");
        private static readonly GUIContent BreathingLabel = new("Breathing");
        private static readonly GUIContent FidgetsLabel = new("Fidgets");
        private static readonly GUIContent BodySharedWithLabel = new("Body Shared With");
        private static readonly GUIContent HeadMovedByLabel = new("Head Moved By");
        private static readonly GUIContent OpennessLabel = new("Openness");
        private static readonly GUIContent LeanLabel = new("Lean");
        private static readonly GUIContent TensionLabel = new("Tension");
        private static readonly GUIContent MasterWeightLabel = new("Master Weight");
        private static readonly GUIContent ProceduralGestureLabel = new("Procedural Gesture");
        private static readonly GUIContent PhaseWaveformLabel = new("Phase / Waveform");
        private static readonly GUIContent RateDepthLabel = new("Rate / Depth");

        /// <summary>The Module row says what the chip says, in the chip's words.</summary>
        private static readonly string ModuleInactiveText = ConvaiEditorChips.Inactive.Content.text + " (see Console)";

        private readonly BodyLanguageSnapshot _snapshot = new();

        /// <summary>The personality's switches that are off, rebuilt on refresh.</summary>
        private readonly List<BodyLanguageSwitch> _switchedOff = new();

        private SerializedProperty _profileProp;
        private bool _snapshotValid;
        private ConvaiBodyLanguageReport _report;

        protected override string Title => TitleText;
        protected override string Subtitle => SubtitleText;
        protected override string Purpose => PurposeText;

        protected override ConvaiChipFacts? ChipFacts => SetupFacts(_report.IsConfigured, _report.Worst, started: !_snapshotValid || !_snapshot.IsInert);
        protected override ConvaiSetupTone Tone => ConvaiBodyLanguageReport.Tone;
        protected override string TroubleshooterModuleId => ModuleIds.BodyLanguage;

        protected override void OnEnable()
        {
            base.OnEnable();
            _profileProp = serializedObject.FindProperty("profile");
        }

        /// <summary>
        ///     The rig preflight walks the avatar's bone map, far too much work for every repaint of
        ///     a hovered inspector, and a rig does not change between frames.
        /// </summary>
        protected override void OnRefresh()
        {
            var controller = (ConvaiBodyLanguageController)target;
            _report = ConvaiBodyLanguageReport.For(controller);

            _switchedOff.Clear();
            ConvaiBodyLanguageProfile profile = _report.EffectiveProfile;
            if (profile == null) return;

            IReadOnlyList<BodyLanguageSwitch> switches = BodyLanguageSetupService.SwitchesOf(profile);
            for (int i = 0; i < switches.Count; i++)
                if (!switches[i].IsOn)
                    _switchedOff.Add(switches[i]);
        }

        /// <summary>
        ///     Captures the live snapshot once per pass, before the header reads
        ///     <see cref="ChipFacts" /> from it.
        /// </summary>
        protected override void OnBeforeInspectorGUI()
        {
            _snapshotValid = false;
            if (!EditorApplication.isPlaying) return;

            ((ConvaiBodyLanguageController)target).CaptureSnapshot(_snapshot);
            _snapshotValid = true;
        }

        protected override void DrawBody()
        {
            DrawSetupCheck(_report.Preflight.Checks, _drawSwitchedOff ??= DrawSwitchedOff, BodyLanguageBlockedConsequence);
            DrawProfileSection();

            // The card describes a running Body Language; a blocked one moves nothing.
            if (_report.Worst != ConvaiModuleFindingSeverity.Error) DrawSharingCard();
        }

        /// <summary>
        ///     Which personality this character runs on, and the field that changes it.
        /// </summary>
        /// <remarks>
        ///     Was a plain card at the very bottom of the inspector, below two others, with no
        ///     header state — so the single most identifying fact about the component was the last
        ///     thing a user reached and said nothing when collapsed. It is now a section like the
        ///     other four modules', directly under the setup checklist, with the asset's name in the
        ///     header summary.
        ///     <para>
        ///         No ownership notice here, deliberately. Nothing on this inspector writes into the
        ///         profile — it draws the field and reads the switches — and a shared-asset warning
        ///         over controls that cannot write is an alarm about something that cannot happen.
        ///         The notice belongs on <c>ConvaiBodyLanguageProfileEditor</c>, which does write,
        ///         and it is there.
        ///     </para>
        /// </remarks>
        private void DrawProfileSection()
        {
            // Read from the bound property rather than BodyLanguageSetupService: its resolvers
            // build a SerializedObject per call and this runs on every repaint, and
            // ResolveEffectiveProfile never returns null anyway — it hands back a hidden in-memory
            // default, while the header has to be able to say nothing is assigned.
            DrawSection(
                SectionProfile, ProfileSection, Glyphs.Profile,
                () => ConvaiEditorProfileField.Draw(_profileProp, BodyLanguageLabels.ProfileField),
                summary: ConvaiEditorProfileField.Summarize(_profileProp.objectReferenceValue));
        }

        /// <summary>
        ///     Which other Convai modules move this character's body, and what each one changes.
        /// </summary>
        /// <remarks>
        ///     The setup card's "Works with" row summarises this and ends "see below for what each one
        ///     changes" — this is that below. Without it the row promised a detail the Inspector never
        ///     showed, and the only place to read it was an assistant's diagnosis, which a user
        ///     without an AI client connected cannot reach at all. It is the same
        ///     <see cref="BodyLanguageCoordination" /> the diagnosis renders, so the two cannot
        ///     describe one character two ways.
        /// </remarks>
        private void DrawSharingCard()
        {
            DrawSection(SharingSection.text, SharingSection, Glyphs.Contract, () =>
            {
                DrawSharingLine("Head And Neck", _report.Coordination.HeadGestures);
                DrawSharingLine("Gesture Cues", _report.Coordination.GestureCues);
                DrawSharingLine("What Ducks Posture", _report.Coordination.GestureSuppression);
                DrawSharingLine("Speech Rhythm", _report.Coordination.SpeechRhythm);
                DrawSharingLine("Emotion", _report.Coordination.Emotion);
                DrawSharingLine("Effort And Breathing", _report.Coordination.Exertion);

                GUILayout.Space(Theme.SpaceXS);
                Theme.WrappedLabel(BodyLanguageCoordination.RuntimeCaveat, Theme.MutedWrapped);
            });
        }

        private static void DrawSharingLine(string label, string detail)
        {
            GUILayout.Label(label, Theme.RowLabel);
            Theme.WrappedLabel(detail, Theme.MutedWrapped);
            GUILayout.Space(Theme.SpaceXXS);
        }

        /// <summary>
        ///     Behaviors this character's personality has switched off, and what each one costs.
        /// </summary>
        /// <remarks>
        ///     A rig that can move and a character that does not move look identical here, and the
        ///     usual reason is a toggle on the personality rather than anything wrong. The setup
        ///     service owns this list, so the assistant's diagnosis names the same switches in the
        ///     same words — and names them by the label this Inspector draws, which is the only name
        ///     a user can actually go and find.
        /// </remarks>
        private void DrawSwitchedOff()
        {
            if (_switchedOff.Count == 0) return;

            GUILayout.Space(Theme.SpaceXS);
            GUILayout.Label(SwitchedOffCaption, Theme.RowLabel);
            for (int i = 0; i < _switchedOff.Count; i++)
                Theme.WrappedLabel($"{_switchedOff[i].Label} — {_switchedOff[i].ConsequenceWhenOff}.", Theme.MutedWrapped);
        }

        /// <summary>
        ///     Smoothed policy values move every frame; the template repaints the Live section while
        ///     the scene plays, so the readout never freezes on the last event that repainted it.
        /// </summary>
        protected override bool HasLiveRows => true;

        protected override void DrawLiveRows()
        {
            if (!_snapshotValid)
                return;

            DrawStatusRows();
            DrawPostureRows();
            DrawBreathRows();
            DrawTraceRows();
        }

        private void DrawStatusRows()
        {
            Theme.KeyValueRow(
                ModuleLabel, _snapshot.IsInert ? ModuleInactiveText : ConvaiEditorChips.Live.Content.text);
            Theme.KeyValueRow(ConvaiDialogueStateLabels.RowContent, ConvaiDialogueStateLabels.Name(_snapshot.DialogueState));
            Theme.KeyValueRow(ProfileNameLabel, _snapshot.ProfileName);
            Theme.KeyValueRow(RigLabel,
                $"spine {(_snapshot.HasSpine ? "ok" : "missing")}  chest {(_snapshot.HasChest ? "ok" : "-")}  " +
                $"upper chest {(_snapshot.HasUpperChest ? "ok" : "-")}  shoulders {(_snapshot.HasShoulders ? "ok" : "-")}");
            Theme.KeyValueRow(ProceduralLimbsLabel,
                $"arms {(_snapshot.HasProceduralArmChain ? "ok" : "unavailable")}  " +
                $"fingers {(_snapshot.HasProceduralFingerChain ? "ok" : "wrist-only")}");

            if (!_snapshot.HasProceduralArmChain)
                Theme.WarningBox(
                    "Procedural Gestures Unavailable",
                    "The procedural semantic gesture fallback requires a Humanoid Animator with bilateral " +
                    "upper arms, lower arms, and hands. Authored gestures remain unaffected.");

            if (!_snapshot.HasChest)
                Theme.InfoBox(
                    "Chest Unresolved",
                    "Breathing and posture safely redistribute to Spine, but torso realism is reduced.");

            Theme.KeyValueRow(GesticulationLabel,
                _snapshot.ActivePolicy.GesticulationEnabled
                    ? $"on, intensity {_snapshot.ActivePolicy.GesticulationIntensity:0.00}"
                    : "off");
            Theme.KeyValueRow(ListeningPostureLabel,
                _snapshot.ActivePolicy.ListeningPostureEnabled
                    ? $"on, lean-in {_snapshot.ActivePolicy.ListeningLeanIn:0.00}"
                    : "off");
            Theme.KeyValueRow(PostureLabel,
                $"openness {_snapshot.ActivePolicy.PostureOpennessBias:+0.00;-0.00}  " +
                $"lean {_snapshot.ActivePolicy.SagittalLeanBias:+0.00;-0.00}  " +
                $"drift {_snapshot.ActivePolicy.AmbientDrift:0.00}");
            Theme.KeyValueRow(BreathingLabel,
                $"{_snapshot.ActivePolicy.BreathRateCpm:0.0} cpm  depth {_snapshot.ActivePolicy.BreathDepth:0.00}  " +
                $"irregularity {_snapshot.ActivePolicy.BreathIrregularity:0.00}");
            Theme.KeyValueRow(FidgetsLabel,
                _snapshot.ActivePolicy.FidgetsEnabled
                    ? $"on, rate {_snapshot.ActivePolicy.FidgetRate:0.00}"
                    : "off");

            Theme.KeyValueRow(BodySharedWithLabel, DescribeLiveSharing());
            Theme.KeyValueRow(HeadMovedByLabel,
                _snapshot.HeadGestureConsumerCount > 0
                    ? "Gaze"
                    : "Body Language itself");
        }

        /// <summary>
        ///     What another module is taking from this character's body at this instant — the live
        ///     counterpart to the Sharing This Body card, which describes what each peer *can* take.
        ///     Stated as behaviour rather than as the suppression level's name, because the name is
        ///     the one thing a user cannot act on.
        /// </summary>
        private string DescribeLiveSharing()
        {
            string state = _snapshot.GesticulationSuppression switch
            {
                GestureSuppression.FullBody =>
                    "another feature is using the whole body — posture and breathing have faded out",
                GestureSuppression.UpperBody =>
                    "another feature is using the upper body — posture and gesticulation are reduced, " +
                    "head-beats and breathing continue",
                _ => "nothing is reducing this character's motion"
            };

            return _snapshot.UsingMotionBudget
                ? $"{state} (upper body {_snapshot.UpperBodyOccupancy:P0} occupied)"
                : state;
        }

        private void DrawPostureRows()
        {
            Theme.GroupCaption(PostureCaption);

            Theme.KeyValueRow(OpennessLabel,
                $"{_snapshot.PostureOpennessTarget:+0.00;-0.00} → {_snapshot.PostureOpennessCurrent:+0.00;-0.00}");
            Theme.KeyValueRow(LeanLabel,
                $"{_snapshot.PostureLeanTarget:+0.00;-0.00} → {_snapshot.PostureLeanCurrent:+0.00;-0.00}");
            Theme.KeyValueRow(TensionLabel,
                $"{_snapshot.PostureTensionTarget:+0.00;-0.00} → {_snapshot.PostureTensionCurrent:+0.00;-0.00}");
            Theme.KeyValueRow(MasterWeightLabel, $"{_snapshot.MasterWeight:0.00}");
            Theme.KeyValueRow(ProceduralGestureLabel,
                _snapshot.ProceduralGestureFallbackActive ? "active" : "inactive");
        }

        private void DrawBreathRows()
        {
            Theme.GroupCaption(BreathCaption);

            Theme.KeyValueRow(PhaseWaveformLabel,
                $"{_snapshot.BreathPhase:0.00} rad / {_snapshot.BreathWaveform:+0.00;-0.00}");
            Theme.KeyValueRow(RateDepthLabel,
                $"{_snapshot.BreathRateCpm:0.0} cpm / {_snapshot.BreathDepth:0.00}");
        }

        private void DrawTraceRows()
        {
            if (_snapshot.RecentTrace.Count == 0)
                return;

            Theme.GroupCaption(TraceCaption);

            int first = Mathf.Max(0, _snapshot.RecentTrace.Count - TraceTailLength);
            for (int i = first; i < _snapshot.RecentTrace.Count; i++)
            {
                TraceEntry entry = _snapshot.RecentTrace[i];
                GUILayout.Label($"[{entry.Time:0.0}s] {entry.Message}", Theme.MicroLabel);
            }
        }
    }
}
