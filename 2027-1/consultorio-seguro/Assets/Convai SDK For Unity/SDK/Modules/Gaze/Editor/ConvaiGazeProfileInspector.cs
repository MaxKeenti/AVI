using Convai.Domain.Embodiment.Semantics;
using Convai.Editor.Inspectors;
using Convai.Editor.Inspectors.Framework;
using Convai.Modules.Gaze.Data;
using UnityEditor;
using UnityEngine;
using Convai.Editor.UI;

namespace Convai.Modules.Gaze.Editor
{
    /// <summary>
    ///     The Gaze Profile asset inspector: three plain-language dials and a personality row over
    ///     six intention-named sections, replacing eleven engineering-named ones.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Two things changed here and both were defects rather than polish. The sections used
    ///         to mirror the solver's internal decomposition — TARGETING, STATE POLICIES, HEAD &amp;
    ///         TORSO, EYES, BLINK &amp; LIDS, BODY TURN, IDLE LIFE, … — so answering "how do I make
    ///         him look at me more?" required knowing that the answer is spread across three of
    ///         them. And every field rendered with Unity's derived label, which put
    ///         <c>Saccade Duration Per Degree</c> and <c>Synthetic Interpupillary Distance</c> on a
    ///         customer-facing surface, against the project's own naming rule. Both are fixed by
    ///         <see cref="GazeProfileLabels" /> and <see cref="GazeProfileSections" />.
    ///     </para>
    ///     <para>
    ///         Every serialized field still appears exactly once — verified by
    ///         <c>GazeProfileInspectorCompletenessTests</c>, so a field added to the profile and
    ///         forgotten here fails the build rather than becoming invisible.
    ///     </para>
    /// </remarks>
    [CustomEditor(typeof(ConvaiGazeProfile))]
    internal sealed class ConvaiGazeProfileInspector : ConvaiEmbodimentProfileEditorBase<ConvaiGazeProfile>
    {
        internal const string SectionPersonality = "Personality";
        internal const string SectionWhoItLooksAt = "WhoItLooksAt";
        internal const string SectionHeadAndBody = "HeadAndBody";
        internal const string SectionEyesAndBlinking = "EyesAndBlinking";
        internal const string SectionReactions = "Reactions";
        internal const string SectionWhileWalking = "WhileWalking";
        internal const string SectionAdvanced = "Advanced";

        protected override string HeaderTitle => "Gaze Profile";
        protected override string Purpose =>
            "How a character looks around: how it holds eye contact, how often it glances away, and how its eyes and head move. " +
            "Several characters can share one profile.";

        protected override string HeaderSubtitle => "How a character looks around";

        private System.Action<GazeProfileSection, System.Action> _drawSection;

        protected override void DrawProfileInspector() =>
            GazeProfileSections.DrawAll(serializedObject, Profile, null, _drawSection ??= DrawProfileSection);

        private void DrawProfileSection(GazeProfileSection section, System.Action body) =>
            DrawSection(section.Id, section.Title, section.Glyph, body,
                defaultExpanded: section.ExpandedByDefault, accent: section.Accent);
    }
}
