using Convai.Editor.UI;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Runtime.SceneMetadata;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.SceneMetadata
{
    /// <summary>
    ///     Convai inspector for <see cref="ConvaiWorldObject" /> — lets a scene author describe one
    ///     object in plain language so Convai Characters know it exists and can talk about it, and
    ///     optionally expose live property values as dynamic context.
    /// </summary>
    [CustomEditor(typeof(ConvaiWorldObject))]
    internal sealed class ConvaiWorldObjectEditor : ConvaiInspectorEditor
    {
        protected override string Title => "World Object";
        protected override string Subtitle => "Describes one scene object";

        protected override string Purpose =>
            "Describes this object in plain language so Convai Characters know it exists and can " +
            "talk about it, and optionally tracks live property values that characters can react to.";

        protected override string EditorStateHostId => "ConvaiWorldObjectEditor";

        protected override ConvaiChipFacts? ChipFacts =>
            SetupFacts(((ConvaiWorldObject)target).IsValid, ConvaiModuleFindingSeverity.Ok, started: ((ConvaiWorldObject)target).IsRegistered);

        protected override void DrawHeaderExtras()
        {
            var metadata = (ConvaiWorldObject)target;
            if (metadata.ObjectName.Length > ConvaiWorldObject.MaxNameLength || metadata.ObjectDescription.Length > ConvaiWorldObject.MaxDescriptionLength)
                ConvaiEditorTheme.WarningBox(
                    "Text Over The Authoring Limit",
                    $"New authoring uses up to {ConvaiWorldObject.MaxNameLength} UTF-16 units for names and {ConvaiWorldObject.MaxDescriptionLength} for descriptions. Existing text is preserved.");
        }

    }
}
