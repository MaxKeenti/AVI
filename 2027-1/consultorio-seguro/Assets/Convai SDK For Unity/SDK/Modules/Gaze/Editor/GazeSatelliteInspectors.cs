using Convai.Editor.Diagnostics;
using Convai.Editor.AI;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Providers;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Modules.Gaze.Editor
{
    /// <summary>
    ///     Shared frame for the nine optional gaze components.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         All nine are <c>public</c>, all nine carry an Add Component entry, and until now not
    ///         one had a custom inspector — so the component a user adds to a painting to make
    ///         characters glance at it presented as four raw fields, one of whose tooltips read
    ///         "Priority tier. The player anchor publishes at 10 — keep below it…". Every other
    ///         Convai component in the SDK wears the Convai styling; these were the gap.
    ///     </para>
    ///     <para>
    ///         Each subclass says what its component does in one paragraph, the header's purpose
    ///         line, then draws its fields with plain-English labels. Nothing here changes serialized data — this is display
    ///         only, exactly like the profile's label table.
    ///     </para>
    /// </remarks>
    internal abstract class GazeSatelliteInspector : ConvaiInspectorEditor
    {
        /// <summary>Product name shown in the header — never the class name.</summary>
        protected abstract string DisplayTitle { get; }

        /// <summary>One short phrase under the title.</summary>
        protected abstract string DisplaySubtitle { get; }

        /// <summary>The paragraph that answers "what is this and do I need it?".</summary>
        protected abstract string WhatThisDoes { get; }

        protected sealed override string Title => DisplayTitle;
        protected sealed override string Subtitle => DisplaySubtitle;

        /// <summary>
        ///     The "what is this and do I need it?" paragraph, above whatever body the subclass draws.
        /// </summary>
        protected sealed override string Purpose => WhatThisDoes;

        protected override ConvaiChipFacts? ChipFacts => SetupFacts(true, ConvaiModuleFindingSeverity.Ok);

        /// <summary>Draws a serialized field with an explicit plain-English label.</summary>
        protected void DrawField(string fieldName, string label, string tooltip)
        {
            SerializedProperty property = serializedObject.FindProperty(fieldName);
            if (property == null)
            {
                Theme.WarningBox("Missing Setting", $"{target.GetType().Name}.{fieldName} was not found.");
                return;
            }

            EditorGUILayout.PropertyField(property, new GUIContent(label, tooltip), true);
        }
    }

    // ---------------------------------------------------------------------- gaze target

    /// <summary>
    ///     The "make characters notice this object" component, and the one with the most
    ///     user contact of the nine.
    /// </summary>
    /// <remarks>
    ///     Its <c>priority</c> field is an int the tooltip asked the user to compare against 10.
    ///     That is arbiter vocabulary; what the user actually wants to express is "should this beat
    ///     the player or not?", so it is drawn as one checkbox with the raw value still reachable
    ///     under Advanced for anyone building a finer-grained hierarchy.
    /// </remarks>
    [CustomEditor(typeof(ConvaiGazeTarget))]
    internal sealed class ConvaiGazeTargetInspector : GazeSatelliteInspector
    {
        /// <summary>The priority the player anchor publishes at — the threshold "more important" crosses.</summary>
        private const int PlayerPriority = 10;

        private const int AbovePlayerPriority = 15;
        private const int BelowPlayerPriority = 5;

        private const string SectionAdvanced = "GazeTargetAdvanced";

        /// <summary>
        ///     Where a left toggle's label starts, so the hint lines up under the label rather than
        ///     under the checkbox. A position set by Unity's toggle, not a gap on the spacing scale.
        /// </summary>
        private const float ToggleLabelIndent = 18f;

        protected override string DisplayTitle => "Gaze Target";
        protected override string DisplaySubtitle => "Something worth looking at";

        protected override string WhatThisDoes =>
            "Convai characters nearby will glance at this object while they are idle. During a " +
            "conversation the player still wins, unless you mark it as more important below. On a " +
            "World Object it follows the object's gaze setting and name.";

        /// <summary><see cref="DrawTargetFields" />, bound once so a repaint allocates no delegate.</summary>
        private System.Action _drawTargetFields;

        protected override void DrawBody()
        {
            // A card with a section body and no header, so these rows get the card's label column
            // rather than Unity's narrower default and start where every section's rows start.
            using (Theme.CardScope())
                DrawSectionBody(_drawTargetFields ??= DrawTargetFields);

            DrawSection(SectionAdvanced, "Priority", ConvaiEditorGlyphs.Contract, () =>
            {
                DrawField("priority", "Priority",
                    "The raw tier. The player publishes at 10; anything higher outranks the player. " +
                    "Set this directly only if you are building a finer hierarchy than the checkbox above.");
            }, defaultExpanded: false);
        }

        private void DrawTargetFields()
        {
            DrawField("baseRelevance", "How Interesting",
                "How strongly this pulls a character's attention compared with other things nearby.");
            DrawField("maxDistance", "Noticed Within (m)",
                "Meters. Beyond this the object is not a candidate at all.");
            DrawField("fullRelevanceDistance", "Fully Interesting Under (m)",
                "Meters. Closer than this, interest is at its maximum.");
            DrawField("aimOffset", "Aim At",
                "Local offset from this transform to the exact point the eyes aim at — the top of a " +
                "painting rather than its center, for example. On a World Object, zero aims at the " +
                "center of what it draws.");

            EditorGUILayout.Space(Theme.SpaceXS);
            DrawImportanceToggle();
        }

        /// <summary>
        ///     The int-as-checkbox. Reading it as "> player" rather than "== 15" means a
        ///     hand-authored 12 still shows as ticked, instead of the control silently disagreeing
        ///     with the value beneath it.
        /// </summary>
        private void DrawImportanceToggle()
        {
            SerializedProperty priority = serializedObject.FindProperty("priority");
            if (priority == null) return;

            bool current = priority.intValue > PlayerPriority;

            EditorGUI.BeginChangeCheck();
            bool next = EditorGUILayout.ToggleLeft(
                new GUIContent("More Important Than The Player",
                    "Characters will look here even in the middle of a conversation."),
                current);
            if (EditorGUI.EndChangeCheck())
                priority.intValue = next ? AbovePlayerPriority : BelowPlayerPriority;

            // Under the toggle's own label rather than in the field column: a left toggle has no
            // field column. Laid out at its text's height, not in a fixed 14px row that clipped it.
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(ToggleLabelIndent);
                Theme.Paragraph(
                    next ? "Interrupts conversation." : "Waits until the character is idle.", Theme.CaptionWrapped);
            }
        }
    }

    // ---------------------------------------------------------------------- player anchor

    [CustomEditor(typeof(PlayerAnchorTargetProvider))]
    internal sealed class PlayerAnchorTargetProviderInspector : GazeSatelliteInspector
    {
        protected override string DisplayTitle => "Player Anchor";
        protected override string DisplaySubtitle => "Where the player is";

        protected override string WhatThisDoes =>
            "Most projects never add this by hand — the Gaze component creates one automatically " +
            "and points it at the main camera. Add it yourself only to control the anchor's own " +
            "settings, or when you turned automatic creation off.";

        // Body: the base's Convai per-field section renderer. This component has no field that
        // needs bespoke wording, so re-labelling them by hand would only risk drift.
    }

    // ---------------------------------------------------------------------- character gaze

    [CustomEditor(typeof(CharacterGazeTargetProvider))]
    internal sealed class CharacterGazeTargetProviderInspector : GazeSatelliteInspector
    {
        protected override string DisplayTitle => "Looks At Other Characters";
        protected override string DisplaySubtitle => "Character-to-character eye contact";

        protected override string WhatThisDoes =>
            "For scenes with more than one Convai character. Every gaze character already looks at " +
            "whoever is speaking and exchanges occasional glances when idle; this changes how, or " +
            "turns either side off. The player still outranks other characters during a conversation.";

        // Body: the base's Convai per-field section renderer. This component has no field that
        // needs bespoke wording, so re-labelling them by hand would only risk drift.
    }

    // ---------------------------------------------------------------------- attention sensor

    [CustomEditor(typeof(PlayerAttentionSensor))]
    internal sealed class PlayerAttentionSensorInspector : GazeSatelliteInspector
    {
        protected override string DisplayTitle => "Notices When You Look";
        protected override string DisplaySubtitle => "Detects the player's attention";

        protected override string WhatThisDoes =>
            "Tells the character whether you are looking at it. It reacts sooner when you are, and " +
            "the answer is reported to the backend so the conversation can use it. Works from the " +
            "main camera on desktop; XR eye tracking plugs in without an XR package.";

        protected override bool HasLiveRows => true;

        protected override void DrawLiveRows()
        {
            var sensor = (PlayerAttentionSensor)target;
            using (new EditorGUILayout.HorizontalScope())
            {
                Theme.LiveCell(GazeEditorStrings.LivePlayer,
                    sensor.IsPlayerLooking ? "looking at it" : "looking away",
                    sensor.IsPlayerLooking ? Theme.AccentBright : Theme.TextPrimary, 150f);
                Theme.LiveCell("Confidence", sensor.PlayerAttention.ToString("0.00"), Theme.StatusInfo, 110f);
            }
        }
    }

    // ---------------------------------------------------------------------- joint attention

    [CustomEditor(typeof(GazeJointAttention))]
    internal sealed class GazeJointAttentionInspector : GazeSatelliteInspector
    {
        protected override string DisplayTitle => "Notices What You Look At";
        protected override string DisplaySubtitle => "Follows the player's attention";

        protected override string WhatThisDoes =>
            "When you look at a marked object for a moment, the character notices and glances there " +
            "too — the \"I see what caught your eye\" beat. Needs objects marked with Gaze Target, " +
            "and works best alongside \"Notices When You Look\".";

        // Body: the base's Convai per-field section renderer. This component has no field that
        // needs bespoke wording, so re-labelling them by hand would only risk drift.
    }

    // ---------------------------------------------------------------------- referential glances

    [CustomEditor(typeof(GazeReferentialGlances))]
    internal sealed class GazeReferentialGlancesInspector : GazeSatelliteInspector
    {
        protected override string DisplayTitle => "Looks At What It Mentions";
        protected override string DisplaySubtitle => "Glances at objects it names";

        protected override string WhatThisDoes =>
            "When the character says the name of an object in the scene — \"take a look at the " +
            "painting\" — it glances at that object. Needs the objects marked with Gaze Target so " +
            "there is a name to match.";

        // Body: the base's Convai per-field section renderer. This component has no field that
        // needs bespoke wording, so re-labelling them by hand would only risk drift.
    }

    // ---------------------------------------------------------------------- dynamic context bridge

    [CustomEditor(typeof(GazeDynamicContextBridge))]
    internal sealed class GazeDynamicContextBridgeInspector : GazeSatelliteInspector
    {
        protected override string DisplayTitle => "Talks About What It Sees";
        protected override string DisplaySubtitle => "Shares what it watches";

        protected override string WhatThisDoes =>
            "Tells the backend which object currently has the character's attention, so \"it\" and " +
            "\"that\" in conversation resolve to the thing it is actually looking at.";

        /// <summary><see cref="DrawThresholdField" />, bound once so a repaint allocates no delegate.</summary>
        private System.Action _drawThresholdField;

        /// <summary>A card with a section body and no header, like the Gaze Target's top card.</summary>
        protected override void DrawBody()
        {
            using (Theme.CardScope())
                DrawSectionBody(_drawThresholdField ??= DrawThresholdField);
        }

        private void DrawThresholdField() =>
            DrawField("_engagementThreshold", "Report Only When Committed",
                "How strongly the character must be looking at something before its name is sent. " +
                "Higher means only deliberate looks are reported.");
    }

    // ---------------------------------------------------------------------- pupil driver

    [CustomEditor(typeof(ConvaiEyePupilDriver))]
    internal sealed class ConvaiEyePupilDriverInspector : GazeSatelliteInspector
    {
        protected override string DisplayTitle => "Pupil Response";
        protected override string DisplaySubtitle => "Pupils widen with excitement";

        protected override string WhatThisDoes =>
            "Close-up and VR polish: the pupils dilate as the character's arousal rises. Needs eye " +
            "materials that expose a pupil-scale property — without one this component does nothing " +
            "and says so in the console.";

        private int _drivable;
        private bool _explicit;
        private string _note;

        protected override ConvaiChipFacts? ChipFacts => SetupFacts(_drivable > 0, ConvaiModuleFindingSeverity.Ok);

        protected override void OnRefresh()
        {
            _drivable = ((ConvaiEyePupilDriver)target).CountDrivableRenderers();
            _explicit = serializedObject.FindProperty("renderers").arraySize > 0;
            string property = serializedObject.FindProperty("shaderPropertyName").stringValue;
            if (_drivable == 0)
            {
                string subject = _explicit ? "No assigned renderer" : "No renderer under this character";
                _note = $"{subject} has a material with '{property}', so the pupils will not move. " +
                        "Assign the eye renderers, or set Shader Property Name to your eye shader's pupil property.";
            }
            else if (!_explicit)
            {
                string renderers = _drivable == 1 ? "renderer" : "renderers";
                _note = $"No renderers are assigned, so Pupil Response drives the {_drivable} {renderers} " +
                        $"under this character whose material has '{property}'.";
            }
        }

        protected override void DrawGeneratedSectionEnd(string sectionId)
        {
            if (sectionId != ConvaiInspectorSectionLayout.DefaultSectionName) return;
            if (_drivable == 0) Theme.WarningBox("No Pupil Material Found", _note);
            else if (!_explicit) ConvaiSetupStatus.FoundAutomatically(_note);
        }
    }

    // ---------------------------------------------------------------------- attention requests

    /// <summary>
    ///     Explains the leftover component on characters saved before Gaze stopped adding it.
    /// </summary>
    [CustomEditor(typeof(GazeAttentionRequests))]
    internal sealed class GazeAttentionRequestsInspector : GazeSatelliteInspector
    {
        protected override string DisplayTitle => "Attention Requests";
        protected override string DisplaySubtitle => "Legacy gaze requests";

        protected override string WhatThisDoes =>
            "Gaze no longer adds or uses this component, and nothing reads it. You can remove it; " +
            "the character's eye contact and glances keep working.";

        protected override ConvaiChipFacts? ChipFacts => null;

        // Body: none. A component with no settings should not draw an empty section just to have one.
        protected override void DrawBody()
        {
        }
    }
}
