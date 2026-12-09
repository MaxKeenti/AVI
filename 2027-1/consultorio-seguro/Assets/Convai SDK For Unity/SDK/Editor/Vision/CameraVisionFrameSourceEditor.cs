using Convai.Editor.Diagnostics;
using Convai.Editor.AI;
using Convai.Editor.UI;
using Convai.Runtime.Vision.Sources;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Vision
{
    /// <summary>
    ///     Custom inspector for CameraVisionFrameSource.
    ///     Captures frames from a Unity Camera and streams them via the vision pipeline.
    ///     Sections: Camera Setup · Capture Settings · Capture Debugging, then the template's Live section in
    ///     Play Mode.
    /// </summary>
    [CustomEditor(typeof(CameraVisionFrameSource))]
    internal sealed class CameraVisionFrameSourceEditor : ConvaiVisionBaseEditor
    {
        // Section IDs & icons
        private const string SectionCaptureId = "CaptureSettings";
        private const string SectionCameraId = "CameraSetup";
        private const string SectionAdvancedId = "Advanced";

        private static readonly GUIContent PresetCaption = new(
            "Preset",
            "Resolution and frame rate profile for capture. Choose Custom to enter exact values.");

        /// <summary>One option per <c>CameraVisionFrameSource.CapturePreset</c> value, in declaration order.</summary>
        private static readonly GUIContent[] PresetOptions =
        {
            new("Low Overhead"),
            new("Balanced"),
            new("High Detail"),
            new("Custom")
        };

        private static readonly GUIContent TargetCameraLabel = new(
            "Target Camera",
            "The Unity Camera whose output will be captured and streamed. " +
            "If left empty, this source uses the camera on this GameObject, then the scene's main camera.");

        private static readonly GUIContent CaptureStrategyLabel = new(
            "Capture Method",
            "Chosen automatically. Use the Capture Debugging section only for SDK debugging.");

        private static readonly GUIContent WillCaptureAtLabel = new(
            "Will Capture At", "Derived from the width, height, and FPS values above.");

        private static readonly GUIContent IdentifierLabel = new(
            "Identifier",
            "Optional tag to tell this source apart when the scene has more than one Camera Vision Frame Source. Leave empty if there is only one.");

        private static readonly GUIContent WidthLabel = new("Width", "Capture width in pixels.");
        private static readonly GUIContent HeightLabel = new("Height", "Capture height in pixels.");
        private static readonly GUIContent FrameRateLabel = new("Frame Rate", "Target capture frame rate, in frames per second.");
        private static readonly GUIContent CaptureMethodOverrideLabel = new("Capture Method Override", "Forces how frames are captured internally. Only change this if Convai support asks you to, to help diagnose a capture issue.");

        private SerializedProperty _cameraProp;
        private SerializedProperty _captureModeProp;
        private SerializedProperty _fpsProp;
        private SerializedProperty _heightProp;

        private SerializedProperty _presetProp;

        // State
        private CameraVisionFrameSource _source;
        private SerializedProperty _sourceIdProp;
        private SerializedProperty _widthProp;

        protected override string EditorStateHostId => "CameraSourceEditor";

        // Lifecycle

        protected override void OnEnable()
        {
            base.OnEnable();
            _source = (CameraVisionFrameSource)target;
            _requestCameraAssignment = RequestCameraAssignment;
            _presetProp = serializedObject.FindProperty("_capturePreset");
            _widthProp = serializedObject.FindProperty("_captureWidth");
            _heightProp = serializedObject.FindProperty("_captureHeight");
            _fpsProp = serializedObject.FindProperty("_targetFps");
            _captureModeProp = serializedObject.FindProperty("_cameraCaptureMode");
            _cameraProp = serializedObject.FindProperty("_targetCamera");
            _sourceIdProp = serializedObject.FindProperty("_sourceId");
        }

        protected override string Title => "Camera Vision Frame Source";

        protected override string Subtitle => "Game camera frames";

        protected override string Purpose =>
            "Captures what a Unity camera renders and hands the frames to the Vision Publisher, so the character can see the game.";

        private Camera _automaticCamera;
        private string _cameraNote;
        private string _assignCameraLabel;
        private System.Action _requestCameraAssignment;

        protected override bool IsConfigured => _cameraProp.objectReferenceValue != null || _automaticCamera != null;

        protected override void OnRefresh()
        {
            _automaticCamera = _cameraProp.objectReferenceValue == null ? ResolveAutomaticCamera() : null;
            _assignCameraLabel = null;
            if (_automaticCamera != null && _automaticCamera.gameObject.scene == _source.gameObject.scene)
                _assignCameraLabel = _automaticCamera.CompareTag("MainCamera") ? "Use Main Camera" : "Assign Camera";
            if (_automaticCamera != null)
                _cameraNote = $"No camera is assigned, so this source captures '{_automaticCamera.name}' when it starts.";
        }

        private Camera ResolveAutomaticCamera()
        {
            Camera local = _source.GetComponent<Camera>();
            if (local != null || EditorUtility.IsPersistent(_source)) return local;
            return Camera.main;
        }

        protected override bool IsActive => _source.IsCapturing;

        /// <summary>A warning for each box <see cref="DrawValidation" /> shows as one.</summary>
        protected override ConvaiModuleFindingSeverity SetupSeverity
        {
            get
            {
                // intValue, not enumValueIndex: the enum's values have a gap.
                var captureMode = (CameraVisionFrameSource.CameraCaptureMode)_captureModeProp.intValue;
                bool overridden = captureMode == CameraVisionFrameSource.CameraCaptureMode.ExplicitRender ||
                                  captureMode == CameraVisionFrameSource.CameraCaptureMode.BuiltInHooks;
                return overridden
                    ? ConvaiModuleFindingSeverity.Warning
                    : ConvaiModuleFindingSeverity.Ok;
            }
        }

        protected override void DrawBody()
        {
            DrawValidation();
            DrawCameraSection();
            DrawCaptureSection();
            DrawAdvancedSection();
        }

        private void DrawValidation()
        {
            // intValue, not enumValueIndex: the enum's values have a gap.
            var captureMode = (CameraVisionFrameSource.CameraCaptureMode)_captureModeProp.intValue;

            if (captureMode == CameraVisionFrameSource.CameraCaptureMode.ExplicitRender)
            {
                Theme.WarningBox(
                    "Capture Method Override Active",
                    "Explicit Render. This path adds a bounded extra Camera.Render() at capture FPS.");
            }
            else if (captureMode == CameraVisionFrameSource.CameraCaptureMode.BuiltInHooks)
            {
                Theme.WarningBox(
                    "Capture Method Override Active",
                    "Built-in render hooks. Works only on the built-in renderer, where Auto already uses them.");
            }
            else if (GraphicsSettings.currentRenderPipeline != null &&
                     captureMode == CameraVisionFrameSource.CameraCaptureMode.Auto)
            {
                Theme.InfoBox(
                    "URP / HDRP Detected",
                    "Auto mode uses Explicit Render on this pipeline. " +
                    "This adds a bounded extra Camera.Render() at capture FPS.");
            }

            if (_cameraProp.objectReferenceValue != null) return;
            if (_automaticCamera == null)
                Theme.WarningBox("No Camera Found", "Assign a Target Camera, add a Camera to this GameObject, or tag an active camera MainCamera.");
            else
                ConvaiSetupStatus.FoundAutomatically(_cameraNote, _assignCameraLabel,
                    _assignCameraLabel != null ? _requestCameraAssignment : null);
        }

        private void RequestCameraAssignment()
        {
            Camera candidate = _automaticCamera;
            EditorApplication.delayCall += () =>
            {
                if (!this || !_source || !candidate) return;
                serializedObject.Update();
                if (_cameraProp.objectReferenceValue == null && candidate == ResolveAutomaticCamera() &&
                    candidate.gameObject.scene == _source.gameObject.scene)
                {
                    _cameraProp.objectReferenceValue = candidate;
                    serializedObject.ApplyModifiedProperties();
                }
                InvalidateRefresh();
                Repaint();
            };
        }

        // Capture Settings section

        private void DrawCaptureSection()
        {
            DrawSection(SectionCaptureId, "Capture Settings", ConvaiEditorGlyphs.Profile, () =>
            {
                var captureMode = (CameraVisionFrameSource.CameraCaptureMode)_captureModeProp.intValue;
                Theme.KeyValueRow(
                    CaptureStrategyLabel, GetCaptureStrategySummary(captureMode),
                    labelWidth: EditorGUIUtility.labelWidth);
                Theme.FieldCaption(GetCaptureStrategyDescription(captureMode));

                // The explanation under the picker covers the description AND the resolution for
                // named presets, so there is never a need to show the same numbers a second time.
                // The rest of this pass keeps the index it started with, so a click cannot add or
                // remove the Custom fields between the layout and the event that reported it.
                int presetIndex = _presetProp.enumValueIndex;
                int clicked = Theme.PresetPicker(
                    PresetCaption, PresetOptions, presetIndex, GetPresetDescription(presetIndex));
                if (clicked >= 0)
                    _presetProp.enumValueIndex = clicked;

                bool isCustom = presetIndex == 3; // CapturePreset.Custom

                // Custom fields + confirmation — shown only when the Custom preset is selected.
                // Hiding rather than disabling keeps the layout clean.
                if (isCustom)
                {
                    EditorGUILayout.Space(Theme.SpaceXS);
                    _widthProp.intValue = EditorGUILayout.IntField(
                        WidthLabel,
                        _widthProp.intValue);
                    _heightProp.intValue = EditorGUILayout.IntField(
                        HeightLabel,
                        _heightProp.intValue);
                    _fpsProp.intValue = EditorGUILayout.IntField(
                        FrameRateLabel,
                        _fpsProp.intValue);

                    // Only for Custom: confirm the numbers the user typed are what they expect.
                    EditorGUILayout.Space(Theme.SpaceXS);
                    (int w, int h, int fps) = GetEffectiveCapture(presetIndex);
                    Theme.KeyValueRow(
                        WillCaptureAtLabel, $"{w}\u00D7{h}  @  {fps} fps", labelWidth: EditorGUIUtility.labelWidth);
                }
                EditorGUILayout.PropertyField(_sourceIdProp, IdentifierLabel);
            });
        }

        private void DrawAdvancedSection()
        {
            DrawSection(SectionAdvancedId, "Capture Debugging", ConvaiEditorGlyphs.Contract, () =>
            {
                Theme.WarningBox(
                    "For SDK Debugging Only",
                    "These controls expose the internal capture methods. Most projects should leave the capture method on Auto.");

                _captureModeProp.enumValueIndex = EditorGUILayout.Popup(
                    CaptureMethodOverrideLabel,
                    _captureModeProp.enumValueIndex,
                    _captureModeProp.enumDisplayNames);
            }, defaultExpanded: false);
        }


        private void DrawCameraSection()
        {
            DrawSection(SectionCameraId, "Camera Setup", ConvaiEditorGlyphs.Capture, () =>
            {
                EditorGUILayout.PropertyField(_cameraProp, TargetCameraLabel);

            });
        }

        protected override void DrawLiveRows() => DrawFrameSourceLiveRows(_source);

        // Helpers

        /// <summary>
        ///     Computes capture dimensions from the serialized property values only.
        ///     Never reads _source.EffectiveWidth/Height/Fps — those are runtime fields
        ///     uninitialised in editor mode and always return Low Overhead defaults.
        /// </summary>
        private (int w, int h, int fps) GetEffectiveCapture(int preset) => preset switch
        {
            0 => (640, 480, 10),
            1 => (1280, 720, 15),
            2 => (1920, 1080, 30),
            3 => (_widthProp.intValue, _heightProp.intValue, _fpsProp.intValue),
            _ => (640, 480, 10)
        };

        private static string GetPresetDescription(int index) => index switch
        {
            0 =>
                "Low Overhead \u2014 640\u00D7480 @ 10 fps\nMinimizes GPU and network load. Good for background vision or mobile.",
            1 =>
                "Balanced \u2014 1280\u00D7720 @ 15 fps\nGood image quality at moderate resource cost. Recommended starting point.",
            2 =>
                "High Detail \u2014 1920\u00D71080 @ 30 fps\nMaximum quality. Needs more bandwidth and GPU — use on capable hardware.",
            3 => "Custom\nEnter exact width, height, and FPS in the fields below.",
            _ => string.Empty
        };

        /// <summary>
        ///     The short name of the method frames are captured with. It fits the value column at any
        ///     Inspector width; whether it was chosen or forced goes in the caption under it.
        /// </summary>
        private static string GetCaptureStrategySummary(CameraVisionFrameSource.CameraCaptureMode captureMode)
        {
            bool renderHooks = captureMode == CameraVisionFrameSource.CameraCaptureMode.BuiltInHooks ||
                               (captureMode == CameraVisionFrameSource.CameraCaptureMode.Auto &&
                                GraphicsSettings.currentRenderPipeline == null);
            return renderHooks ? "Render Hooks" : "Explicit Render";
        }

        private static string GetCaptureStrategyDescription(CameraVisionFrameSource.CameraCaptureMode captureMode)
        {
            if (captureMode == CameraVisionFrameSource.CameraCaptureMode.Auto)
            {
                return GraphicsSettings.currentRenderPipeline == null
                    ? "Recommended. Built-in renderer projects use render-hook capture by default."
                    : "Recommended. URP / HDRP projects render the camera once more for each captured frame.";
            }

            return "A capture method override is active. This is an internal debugging tool, not a normal project-level tuning control.";
        }
    }
}
