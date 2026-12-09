using Convai.Editor.UI;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Runtime.UI;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai inspector for <see cref="ConvaiTranscriptDisplay" /> — a character-local convenience
    ///     that shows the character's latest transcript entry or current caption in a TextMeshPro label.
    /// </summary>
    [CustomEditor(typeof(ConvaiTranscriptDisplay))]
    internal sealed class ConvaiTranscriptDisplayEditor : ConvaiInspectorEditor
    {
        private SerializedProperty _transcriptText;

        protected override string Title => "Transcript Display";
        protected override string Subtitle => "Latest line in a label";

        protected override string Purpose =>
            "Shows this character's latest transcript entry (History) or current caption (Captions) in a " +
            "TextMeshPro label, read from ConvaiManager.Transcripts.";

        protected override string EditorStateHostId => "ConvaiTranscriptDisplayEditor";

        protected override ConvaiChipFacts? ChipFacts =>
            SetupFacts(HasTranscriptText, ConvaiModuleFindingSeverity.Ok);

        protected override void OnEnable()
        {
            base.OnEnable();
            _transcriptText = serializedObject.FindProperty("_transcriptText");
        }

        private bool HasTranscriptText => _transcriptText.objectReferenceValue != null;

        /// <summary>Says why the chip reads Not Set Up, under the field that sets it up.</summary>
        protected override void DrawGeneratedSectionEnd(string sectionId)
        {
            if (sectionId == "UI Reference" && !HasTranscriptText)
                ConvaiEditorTheme.WarningBox("Not Wired Up Yet", "Assign a Transcript Text for this component to write to.");
        }
    }
}
