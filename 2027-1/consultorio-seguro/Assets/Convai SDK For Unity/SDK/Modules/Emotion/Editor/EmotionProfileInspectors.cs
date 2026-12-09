using System;
using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Modules.Emotion.Profiles;
using Convai.Modules.Emotion.Taxonomy;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.Emotion.Editor
{
    /// <summary>
    ///     Inspector for <see cref="ConvaiEmotionProfile" />. Renders the shared section table from
    ///     <see cref="EmotionConfigSections" />, so every one of the asset's settings has a named,
    ///     plain-worded home — and so this inspector and the Emotion editor window can never drift
    ///     apart.
    /// </summary>
    /// <remarks>
    ///     What this replaces: thirteen sections, eleven of them expanded on open, titled with the
    ///     module's internal vocabulary — Response Shaping, Blending &amp; Hysteresis, Per-Emotion
    ///     Dynamics — over field labels Unity derived straight from identifiers like
    ///     <c>lerpSpeed</c> and <c>complementBlendScale</c>.
    /// </remarks>
    [CustomEditor(typeof(ConvaiEmotionProfile))]
    internal sealed class EmotionProfileInspector : ConvaiEmbodimentProfileEditorBase<ConvaiEmotionProfile>
    {
        // Unknown-label findings, recomputed only when the asset changes rather than on every
        // idle repaint.
        private readonly List<EmotionProfileValidation.Finding> _labelFindings = new();
        private bool _labelFindingsDirty = true;

        protected override string HeaderTitle => "Emotion Profile";
        protected override string HeaderSubtitle => "Emotional temperament";

        protected override ConvaiSetupTone Tone => ConvaiEmotionReport.Tone;
        protected override ConvaiChipFacts? ChipFacts => SetupFacts(true,
            _labelFindings.Count == 0 ? ConvaiModuleFindingSeverity.Ok : ConvaiModuleFindingSeverity.Warning);

        protected override string Purpose =>
            "Holds a character's emotional temperament only, with no blendshapes named, so the same " +
            "profile works on every supported face rig and can be shared by characters that " +
            "should feel alike.";

        protected override void OnEnable()
        {
            base.OnEnable();
            _labelFindingsDirty = true;
            Undo.undoRedoPerformed += MarkLabelFindingsDirty;
        }

        protected override void OnDisable()
        {
            Undo.undoRedoPerformed -= MarkLabelFindingsDirty;
            base.OnDisable();
        }

        private void MarkLabelFindingsDirty() => _labelFindingsDirty = true;

        /// <summary>Validates in the template's refresh, before the header chip reads the findings.</summary>
        protected override void OnRefresh()
        {
            if (!_labelFindingsDirty) return;

            EmotionProfileValidation.Validate(Profile, _labelFindings);
            _labelFindingsDirty = false;
        }

        protected override void DrawProfileInspector()
        {

            EmotionConfigDrawer.DrawAllSections(serializedObject, Profile, null, DrawConfigSection);

            DrawUnknownLabelWarnings();

            // An edit this frame invalidates the cached findings for the next refresh — the
            // just-applied values are not visible on Profile until ApplyModifiedProperties runs
            // right after this method returns.
            if (GUI.changed || serializedObject.hasModifiedProperties)
            {
                _labelFindingsDirty = true;
                InvalidateRefresh();
            }
        }

        /// <summary>Draws one section of the emotion config table in this inspector's Convai editor frame.</summary>
        private void DrawConfigSection(EmotionConfigSection section, Action drawFields) =>
            DrawSection(section.Id, section.Title, EmotionConfigDrawer.GlyphFor(section.Id), drawFields,
                section.ExpandedByDefault);

        /// <summary>
        ///     One warning box listing every unknown emotion label the asset carries, with a
        ///     did-you-mean suggestion when one is close enough.
        /// </summary>
        private void DrawUnknownLabelWarnings()
        {
            const int maxListed = 4;
            if (_labelFindings.Count == 0) return;

            var body = new System.Text.StringBuilder();
            for (int i = 0; i < _labelFindings.Count && i < maxListed; i++)
            {
                EmotionProfileValidation.Finding finding = _labelFindings[i];
                if (body.Length > 0) body.Append(' ');
                body.Append(string.IsNullOrEmpty(finding.Suggestion)
                    ? $"This character's vocabulary has no emotion called '{finding.Label}'."
                    : $"This character's vocabulary has no emotion called '{finding.Label}' — did you mean '{finding.Suggestion}'?");
            }

            if (_labelFindings.Count > maxListed)
                body.Append($" And {_labelFindings.Count - maxListed} more.");

            ConvaiEditorTheme.WarningBox("Unknown Emotions", body.ToString());
        }
    }

    [CustomEditor(typeof(EmotionTaxonomyAsset))]
    internal sealed class EmotionTaxonomyAssetInspector : ConvaiEmbodimentProfileEditorBase<EmotionTaxonomyAsset>
    {
        internal const string SectionEntries = "Entries";
        private readonly ConvaiSetupFinding[] _checks = new ConvaiSetupFinding[1];
        private ConvaiModuleFindingSeverity _worst;

        protected override string HeaderTitle => "Emotion Vocabulary";
        protected override string HeaderSubtitle => "Emotion labels and aliases";

        protected override ConvaiSetupTone Tone => ConvaiEmotionReport.Tone;
        protected override ConvaiChipFacts? ChipFacts => SetupFacts(true, _worst);
        protected override string Purpose =>
            "The emotion names a character's Emotion Profile can use, and the other words that mean the same emotion.";

        protected override void OnRefresh()
        {
            int count = ArraySize("entries");
            _worst = count == 0 ? ConvaiModuleFindingSeverity.Warning : ConvaiModuleFindingSeverity.Ok;
            _checks[0] = new ConvaiSetupFinding("entries", _worst, "Entries",
                count == 0 ? "none — at runtime only Neutral exists" : $"{count} entries");
        }

        protected override void DrawProfileInspector()
        {
            DrawSection(SectionEntries, "Entries", ConvaiEditorGlyphs.Content, () => DrawProperty("entries"));

            DrawSetupCheck(_checks);
        }
    }
}
