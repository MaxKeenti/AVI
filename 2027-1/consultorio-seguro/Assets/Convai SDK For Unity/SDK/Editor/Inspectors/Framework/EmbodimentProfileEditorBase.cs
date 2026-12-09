using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Inspectors.Framework
{
    /// <summary>
    ///     Shared base for the embodiment profile/config asset inspectors: the Convai header plus the
    ///     small property helpers each one repeats.
    /// </summary>
    internal abstract class ConvaiEmbodimentProfileEditorBase<TProfile> : ConvaiInspectorEditor
        where TProfile : UnityEngine.Object
    {
        protected TProfile Profile => (TProfile)target;

        protected virtual string HeaderSubtitle => "Settings for character behavior";

        protected sealed override string Title => HeaderTitle;
        protected sealed override string Subtitle => HeaderSubtitle;

        /// <summary>Profile inspectors are hand-authored; the generic field renderer never runs.</summary>
        protected sealed override void DrawBody() => DrawProfileInspector();

        protected abstract string HeaderTitle { get; }
        protected abstract void DrawProfileInspector();

        protected void DrawProperties(params SerializedProperty[] properties)
        {
            if (properties == null) return;

            for (int i = 0; i < properties.Length; i++)
            {
                SerializedProperty property = properties[i];
                if (property != null)
                    EditorGUILayout.PropertyField(property, true);
            }
        }

        protected void DrawProperty(string propertyName, string label = null, bool includeChildren = true)
        {
            SerializedProperty property = serializedObject.FindProperty(propertyName);
            if (property == null)
            {
                ConvaiEditorTheme.WarningBox("Missing Serialized Field", $"{typeof(TProfile).Name}.{propertyName} was not found.");
                return;
            }

            if (string.IsNullOrWhiteSpace(label))
                EditorGUILayout.PropertyField(property, includeChildren);
            else
                EditorGUILayout.PropertyField(property, new GUIContent(label), includeChildren);
        }

        protected SerializedProperty Find(string propertyName) => serializedObject.FindProperty(propertyName);

        protected int ArraySize(string propertyName)
        {
            SerializedProperty property = serializedObject.FindProperty(propertyName);
            return property != null && property.isArray ? property.arraySize : 0;
        }
    }
}
