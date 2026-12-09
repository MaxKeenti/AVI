using System.Reflection;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using Convai.Runtime.Vision.Sources;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Vision
{
    /// <summary>
    ///     Custom inspector for QuestVisionFrameSource.
    ///     Captures frames from the Meta Quest passthrough camera and streams them via the vision pipeline.
    ///     Sections: Quest Camera Access · Capture Settings, then the template's Live section in Play Mode.
    /// </summary>
    [CustomEditor(typeof(QuestVisionFrameSource))]
    internal sealed class QuestVisionFrameSourceEditor : ConvaiVisionBaseEditor
    {
        private static readonly GUIContent PassthroughLabel = new("Passthrough Camera Access",
            "Optional explicit PassthroughCameraAccess component. Leave empty to auto-find one in the scene.");
        private static readonly GUIContent WidthLabel = new("Max Output Width", "Maximum output width. 0 keeps the source texture width.");
        private static readonly GUIContent HeightLabel = new("Max Output Height", "Maximum output height. 0 keeps the source texture height.");
        private static readonly GUIContent FrameRateLabel = new("Frame Rate", "Target capture rate used by publishers.");
        private static readonly GUIContent FlipYLabel = new("Flip Y", "Flips the Quest camera texture vertically so the published RenderTexture is top-down.");
        private static readonly GUIContent IdentifierLabel = new("Identifier", "Unique identifier for this source.");
        private SerializedProperty _widthProp, _heightProp, _frameRateProp, _flipYProp, _sourceIdProp;

        // State
        private QuestVisionFrameSource _source;
        private SerializedProperty _passthroughProp;
        private bool _foundAutomatically;
        private bool _hasReadableSource;

        protected override double RefreshIntervalSeconds => 0.5d;
        protected override bool IsConfigured => _hasReadableSource;
        protected override ConvaiModuleFindingSeverity SetupSeverity => _hasReadableSource
            ? ConvaiModuleFindingSeverity.Ok : ConvaiModuleFindingSeverity.Warning;

        protected override string EditorStateHostId => "QuestSourceEditor";

        // Lifecycle

        protected override void OnEnable()
        {
            base.OnEnable();
            _source = (QuestVisionFrameSource)target;
            _passthroughProp = serializedObject.FindProperty("_passthroughCameraAccess");
            _widthProp = serializedObject.FindProperty("_maxOutputWidth");
            _heightProp = serializedObject.FindProperty("_maxOutputHeight");
            _frameRateProp = serializedObject.FindProperty("_targetFrameRate");
            _flipYProp = serializedObject.FindProperty("_flipY");
            _sourceIdProp = serializedObject.FindProperty("_sourceId");
        }

        protected override string Title => "Quest Vision Frame Source";

        protected override string Subtitle => "Quest passthrough camera frames";

        protected override string Purpose =>
            "Captures the Meta Quest passthrough camera and hands the frames to the Vision Publisher, so the character can see the player's room.";

        protected override bool IsActive => _source.IsCapturing;

        protected override void DrawBody()
        {
            DrawSection("QuestCameraAccess", "Quest Camera Access", ConvaiEditorGlyphs.Capture, () =>
            {
                EditorGUILayout.PropertyField(_passthroughProp, PassthroughLabel);
                DrawValidation();
            });
            DrawSection("CaptureSettings", "Capture Settings", ConvaiEditorGlyphs.Profile, () =>
            {
                EditorGUILayout.PropertyField(_widthProp, WidthLabel);
                EditorGUILayout.PropertyField(_heightProp, HeightLabel);
                EditorGUILayout.PropertyField(_frameRateProp, FrameRateLabel);
                EditorGUILayout.PropertyField(_flipYProp, FlipYLabel);
                EditorGUILayout.PropertyField(_sourceIdProp, IdentifierLabel);
            });
        }

        private void DrawValidation()
        {
            if (_source == null) return;

            if (!_hasReadableSource)
                Theme.WarningBox("Passthrough Camera Access Required",
                    "Add or enable a readable PassthroughCameraAccess component from the Meta XR SDK, or assign one above. " +
                    "Capture cannot start until one is available.");
            else if (_foundAutomatically)
                ConvaiSetupStatus.FoundAutomatically(
                    "No Passthrough Camera Access is assigned, so this source looks for one in the scene when capture starts.");
        }

        protected override void OnRefresh()
        {
            var assigned = _passthroughProp.objectReferenceValue as MonoBehaviour;
            _foundAutomatically = assigned == null;
            _hasReadableSource = HasReadableSource(assigned);
        }

        // Resolved once per domain reload; null when the Meta XR SDK is not in the project.
        private static System.Type _passthroughType;
        private static bool _passthroughTypeResolved;

        /// <summary>
        ///     Whether the source has a component it can read frames from: the assigned one, or an
        ///     active <c>PassthroughCameraAccess</c> in a loaded scene.
        /// </summary>
        /// <remarks>
        ///     The runtime also waits for that camera to be playing, which only happens on the
        ///     headset, so a correctly set-up scene would never pass that test in the Editor. It is
        ///     left out here.
        /// </remarks>
        internal static bool HasReadableSource(MonoBehaviour assigned)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
            if (assigned != null) return assigned.GetType().GetMethod("GetTexture", flags) != null;

            System.Type type = PassthroughType();
            if (type == null || type.GetMethod("GetTexture", flags) == null) return false;

            foreach (Object candidate in FindObjectsByType(type, FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (candidate is MonoBehaviour { isActiveAndEnabled: true }) return true;
            return false;
        }

        private static System.Type PassthroughType()
        {
            if (_passthroughTypeResolved) return _passthroughType;
            _passthroughTypeResolved = true;
            foreach (System.Type type in TypeCache.GetTypesDerivedFrom<MonoBehaviour>())
            {
                if (type.Name != "PassthroughCameraAccess") continue;
                _passthroughType = type;
                break;
            }

            return _passthroughType;
        }

        protected override void DrawLiveRows() => DrawFrameSourceLiveRows(_source);
    }
}
