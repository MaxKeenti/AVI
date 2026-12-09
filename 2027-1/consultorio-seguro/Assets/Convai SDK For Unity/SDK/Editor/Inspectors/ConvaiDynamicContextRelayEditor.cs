using Convai.Editor.UI;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Runtime.Components;
using Convai.Runtime.DynamicContext;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai inspector for <see cref="ConvaiDynamicContextRelay" /> — lets a scene author wire
    ///     Unity events (button clicks, triggers, animation events) to update one character's dynamic
    ///     context without writing code.
    /// </summary>
    [CustomEditor(typeof(ConvaiDynamicContextRelay))]
    internal sealed class ConvaiDynamicContextRelayEditor : ConvaiInspectorEditor
    {
        private SerializedProperty _character;
        private SerializedProperty _autoResolveCharacter;

        protected override string Title => "Dynamic Context Updater";
        protected override string Subtitle => "Unity events to context";

        protected override string Purpose =>
            "Lets Unity events call into one character's dynamic context — set a state value, add an " +
            "event, or point its attention at something — without writing code.";

        protected override string EditorStateHostId => "ConvaiDynamicContextRelayEditor";

        protected override ConvaiChipFacts? ChipFacts =>
            SetupFacts(_warning == null, ConvaiModuleFindingSeverity.Ok);

        /// <summary>Why no character receives the updates, or null when one does; computed on refresh.</summary>
        private string _warning;

        protected override void OnEnable()
        {
            base.OnEnable();
            _character = serializedObject.FindProperty("_character");
            _autoResolveCharacter = serializedObject.FindProperty("_autoResolveCharacter");
        }

        protected override void OnRefresh()
        {
            if (_character.objectReferenceValue != null)
                _warning = null;
            else if (!_autoResolveCharacter.boolValue)
                _warning = "Assign a Convai Character or enable Auto Resolve Character.";
            else
                _warning = ((ConvaiDynamicContextRelay)target).GetComponent<ConvaiCharacter>() != null
                    ? null
                    : "No Convai Character found on this GameObject. Assign one or disable Auto Resolve Character.";
        }

        /// <summary>
        ///     The box Character Events shows over the same problem, in the same place: under the
        ///     Target fields, so the Not Set Up chip says why.
        /// </summary>
        protected override void DrawGeneratedSectionEnd(string sectionId)
        {
            if (sectionId == "Target" && _warning != null) ConvaiEditorTheme.WarningBox("Not Wired Up Yet", _warning);
        }
    }
}
