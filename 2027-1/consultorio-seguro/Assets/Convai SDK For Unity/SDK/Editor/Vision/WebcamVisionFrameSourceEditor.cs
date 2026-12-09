using Convai.Editor.UI;
using Convai.Runtime.Vision.Sources;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Vision
{
    /// <summary>
    ///     Custom inspector for WebcamVisionFrameSource.
    ///     Captures frames from a physical webcam and streams them via the vision pipeline.
    ///     Sections: Webcam Device · Capture Settings, then the template's Live section in Play Mode.
    /// </summary>
    [CustomEditor(typeof(WebcamVisionFrameSource))]
    internal sealed class WebcamVisionFrameSourceEditor : ConvaiVisionBaseEditor
    {
        private static readonly GUIContent ClearDeviceButton = new(
            "Clear", "Clears the device name so the system default webcam is used.");

        private static readonly GUIContent SelectDeviceButton = new(
            "Select", "Uses this webcam as the capture device.");

        private static readonly GUIContent DeviceNameLabel = new(
            "Device Name",
            "The name of the webcam to open, exactly as the OS reports it. " +
            "Leave empty to use the system default camera.");

        private static readonly GUIContent DefaultDeviceHint = new("Empty means the system default camera.");

        private static readonly GUIContent AvailableDevicesCaption = new("Available Devices");

        private static readonly GUIContent NoDevicesHint = new(
            "No devices detected. Connect a webcam or check device permissions.");

        private static readonly GUIContent RequestedResolutionLabel = new(
            "Requested Resolution",
            "Hint to the device driver. " +
            "The webcam may return a different resolution based on what it supports.");

        private static readonly GUIContent FrameRateLabel = new(
            "Frame Rate", "Requested from the device driver; the actual rate depends on the hardware.");

        private static readonly GUIContent IdentifierLabel = new(
            "Identifier",
            "Optional tag to tell this source apart when the scene has more than one Webcam Vision Frame Source. Leave empty if there is only one.");

        /// <summary>Height of one device row; its label is centred in it beside the row's button.</summary>
        private const float DeviceRowHeight = 20f;

        /// <summary>Width of the column the selected device's status dot sits in.</summary>
        private const float DeviceDotColumn = 14f;

        /// <summary>Width of the column the "×" between width and height sits in.</summary>
        private const float ResolutionSeparatorWidth = 14f;

        // Section IDs & icons
        private const string SectionDeviceId = "WebcamDevice";
        private const string SectionCaptureId = "CaptureSettings";

        private SerializedProperty _deviceNameProp;
        private SerializedProperty _fpsProp;
        private SerializedProperty _heightProp;

        // State
        private WebcamVisionFrameSource _source;
        private SerializedProperty _sourceIdProp;
        private SerializedProperty _widthProp;

        /// <summary>
        ///     The webcams the OS reports, read in <see cref="OnRefresh" /> rather than per pass:
        ///     enumerating devices asks the OS every time.
        /// </summary>
        private WebCamDevice[] _devices = System.Array.Empty<WebCamDevice>();

        protected override string EditorStateHostId => "WebcamSourceEditor";

        // Lifecycle

        protected override void OnEnable()
        {
            base.OnEnable();
            _source = (WebcamVisionFrameSource)target;
            _deviceNameProp = serializedObject.FindProperty("_webcamDeviceName");
            _widthProp = serializedObject.FindProperty("_requestedWidth");
            _heightProp = serializedObject.FindProperty("_requestedHeight");
            _fpsProp = serializedObject.FindProperty("_requestedFps");
            _sourceIdProp = serializedObject.FindProperty("_sourceId");
        }

        protected override string Title => "Webcam Vision Frame Source";

        protected override string Subtitle => "Physical webcam frames";

        protected override string Purpose =>
            "Captures a physical webcam and hands the frames to the Vision Publisher, so the character can see what the webcam sees.";

        protected override bool IsActive => _source.IsCapturing;

        private string _deviceSummary;

        protected override void OnRefresh()
        {
            _devices = WebCamTexture.devices;
            _deviceSummary = _devices.Length > 0 ? $"{_devices.Length} Found" : null;
        }

        protected override void DrawBody()
        {
            DrawValidation();
            DrawDeviceSection();
            DrawCaptureSection();
        }

        private void DrawValidation()
        {
#if UNITY_WEBGL
            Theme.InfoBox(
                "Browser Camera Permission",
                "A WebGL build asks the browser for camera access when capture starts. The page must be served over HTTPS or from localhost.");
#elif UNITY_ANDROID
            Theme.InfoBox(
                "Android Camera Permission",
                "The CAMERA permission is requested at runtime. Make sure it is declared in your AndroidManifest.xml.");
#elif UNITY_IOS
            Theme.InfoBox(
                "iOS Camera Permission",
                "NSCameraUsageDescription must be set in Player Settings \u2192 Other Settings.");
#endif

            if (EditorApplication.isPlaying && _devices.Length == 0)
                Theme.WarningBox("No Webcam Detected",
                    "No webcam devices found. Check that a camera is connected and that permissions are granted.");
        }


        private void DrawDeviceSection()
        {
            WebCamDevice[] devices = _devices;

            DrawSection(SectionDeviceId, "Webcam Device", ConvaiEditorGlyphs.Capture, () =>
            {
                EditorGUILayout.PropertyField(_deviceNameProp, DeviceNameLabel);

                if (string.IsNullOrEmpty(_deviceNameProp.stringValue))
                    Theme.FieldCaption(DefaultDeviceHint);

                if (devices.Length > 0)
                {
                    Theme.GroupCaption(AvailableDevicesCaption);

                    for (int i = 0; i < devices.Length; i++)
                    {
                        WebCamDevice d = devices[i];
                        bool isSelected = _deviceNameProp.stringValue == d.name;
                        string facing = d.isFrontFacing ? "Front" : "Back";

                        EditorGUILayout.BeginHorizontal();
                        Rect dot = GUILayoutUtility.GetRect(
                            DeviceDotColumn, DeviceRowHeight, GUILayout.Width(DeviceDotColumn));
                        if (isSelected)
                            Theme.StatusDot(dot, Theme.Accent);

                        // Expands and may shrink, so a long device name is cut off at the button
                        // rather than pushing it out of a narrow Inspector.
                        GUILayout.Label(
                            $"{d.name}  ({facing})",
                            isSelected
                                ? Theme.ReadingValueTinted(Theme.AccentBright)
                                : Theme.ReadingValue,
                            GUILayout.Height(DeviceRowHeight), GUILayout.MinWidth(0f), GUILayout.ExpandWidth(true));

                        GUIContent action = isSelected ? ClearDeviceButton : SelectDeviceButton;
                        float buttonWidth = Theme.GhostButtonWidth(action);
                        Rect buttonRect = GUILayoutUtility.GetRect(
                            buttonWidth, DeviceRowHeight, GUILayout.Width(buttonWidth));
                        if (Theme.GhostButton(buttonRect, action))
                        {
                            _deviceNameProp.stringValue = isSelected ? string.Empty : d.name;
                            serializedObject.ApplyModifiedProperties();
                        }

                        EditorGUILayout.EndHorizontal();
                    }
                }
                else
                {
                    EditorGUILayout.Space(Theme.SpaceXS);
                    Theme.WrappedLabel(NoDevicesHint, Theme.CaptionWrapped);
                }
            }, summary: _deviceSummary);
        }


        private void DrawCaptureSection()
        {
            DrawSection(SectionCaptureId, "Capture Settings", ConvaiEditorGlyphs.Profile, () =>
            {
                DrawResolutionRow();
                EditorGUILayout.PropertyField(_fpsProp, FrameRateLabel);

                // Labelled "Identifier" rather than "Source ID" — clearer for external developers.
                EditorGUILayout.PropertyField(_sourceIdProp, IdentifierLabel);
            });
        }

        /// <summary>
        ///     Width × height on one row, more compact than two separate fields. The two fields split
        ///     the field column between them, so the pair ends on the same right edge as the fields
        ///     below it and shrinks with a narrow Inspector.
        /// </summary>
        private void DrawResolutionRow()
        {
            Rect row = EditorGUI.PrefixLabel(EditorGUILayout.GetControlRect(), RequestedResolutionLabel);
            float fieldWidth = Mathf.Max(0f, (row.width - ResolutionSeparatorWidth) * 0.5f);

            var width = new Rect(row.x, row.y, fieldWidth, row.height);
            var separator = new Rect(width.xMax, row.y, ResolutionSeparatorWidth, row.height);
            var height = new Rect(separator.xMax, row.y, fieldWidth, row.height);

            EditorGUI.PropertyField(width, _widthProp, GUIContent.none);
            GUI.Label(separator, "\u00D7", Theme.CenteredMini(Theme.TextMuted));
            EditorGUI.PropertyField(height, _heightProp, GUIContent.none);
        }

        protected override void DrawLiveRows()
        {
            DrawFrameSourceLiveRows(_source);
            if (string.IsNullOrWhiteSpace(((IVisionFrameSourceStatusProvider)_source).StatusMessage) &&
                !string.IsNullOrEmpty(_source.LastErrorCode))
                Theme.ErrorBox("Capture Failed", $"{_source.LastErrorMessage}  [{_source.LastErrorCode}]");
        }
    }
}
