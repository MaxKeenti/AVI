using Convai.Modules.Vision;
using Convai.Editor.AI;
using Convai.Editor.UI;
using Convai.Runtime.Vision.Publishing;
using Convai.Runtime.Vision.Sources;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Vision
{
    /// <summary>
    ///     Custom inspector for ConvaiVisionPublisher.
    ///     Sections: Frame Source · Publish Policy, then the template's Live section in Play Mode.
    /// </summary>
    [CustomEditor(typeof(ConvaiVisionPublisher))]
    internal sealed class ConvaiVisionPublisherEditor : ConvaiVisionBaseEditor
    {
        private static readonly GUIContent SourceLabel = new(
            "Source",
            "The component that provides video frames: a Camera Vision Frame Source (game camera), a " +
            "Webcam Vision Frame Source (physical webcam), a Quest Vision Frame Source (Quest passthrough) " +
            "or your own IVisionFrameSource. " +
            "A WebGL build publishes it as well, unless WebGL Publishes is set to Game View; with no frame " +
            "source it publishes the game view, UI included.");

        private static readonly GUIContent WebGLBuildsCaption = new("WebGL Builds");

        private static readonly GUIContent WebGLPublishesLabel = new("WebGL Publishes", "Only WebGL builds use this. Other platforms and Play Mode in the Editor always publish the frame source. Frame Source: the frame source's picture, or the game view when there is no frame source. Game View: the whole game view, UI included; the frame source is not started. A frame source that implements IVisionPageCanvasSource is always published from its page canvas.");

        private static readonly GUIContent WebGLPublishesScope = new(
            "Only WebGL builds use this. Other platforms and Play Mode in the Editor always publish the frame source.");

        private static readonly GUIContent TrackNameLabel = new(
            "Track Name",
            "Name of the published video track as it appears in the conversation room. " +
            "Only needs to change if you publish multiple tracks simultaneously.");

        private static readonly GUIContent ModeLabel = new(
            "Publish Mode", "Controls when and how video is sent to the conversation room.");

        private static readonly GUIContent TransportCapsCaption = new(
            "Upload Limits (0 = No Limit)");

        private static readonly GUIContent NoSourceConnected = new("No frame source connected.");

        private static readonly GUIContent MaxPublishFpsLabel = new(
            "Max Publish FPS",
            "Hard upper limit on the published frame rate. " +
            "The publish mode may already set a lower target — this only adds a ceiling. " +
            "Set to 0 to leave it uncapped.");

        private static readonly GUIContent MaxBitrateLabel = new(
            "Max Bitrate (bps)",
            "Hard upper limit on the published bitrate in bits per second. " +
            "The publish mode may already set a lower target — this only adds a ceiling. " +
            "Set to 0 to leave it uncapped.");

        // Section IDs & icons
        private const string SectionSourceId = "FrameSource";
        private const string SectionPolicyId = "PublishPolicy";

        private SerializedProperty _bitrateProp;
        private SerializedProperty _fpsProp;

        private SerializedProperty _frameSourceProp;

        // State
        private ConvaiVisionPublisher _publisher;
        private SerializedProperty _publishPolicyProp;

        private SerializedProperty _videoTrackNameProp;

        private SerializedProperty _webGLPublishSourceProp;

        /// <summary>
        ///     The frame source components on this object and its children, gathered in
        ///     <see cref="OnRefresh" /> rather than walked on every pass.
        /// </summary>
        private List<MonoBehaviour> _localSources = new();

        protected override string EditorStateHostId => "PublisherEditor";

        // Lifecycle

        protected override void OnEnable()
        {
            base.OnEnable();
            _publisher = (ConvaiVisionPublisher)target;
            _frameSourceProp = serializedObject.FindProperty("_frameSourceComponent");
            _publishPolicyProp = serializedObject.FindProperty("_publishPolicy");
            _videoTrackNameProp = serializedObject.FindProperty("videoTrackName");
            _webGLPublishSourceProp = serializedObject.FindProperty("_webGLPublishSource");
            _fpsProp = serializedObject.FindProperty("publishFrameRateOverride");
            _bitrateProp = serializedObject.FindProperty("publishBitrateOverride");
        }

        protected override string Title => "Vision Publisher";

        protected override string Subtitle => "Streams what the character sees";

        protected override string Purpose =>
            "Streams a frame source's pictures into the conversation room, so the character can talk about what it sees.";

        protected override bool IsActive => _publisher.IsPublishing;

        /// <summary>
        ///     A missing frame source, the one warning <see cref="DrawValidation" /> shows. A WebGL
        ///     build publishes the game view without one, so it is a warning only off WebGL.
        /// </summary>
        protected override ConvaiModuleFindingSeverity SetupSeverity =>
            EditorUserBuildSettings.activeBuildTarget != BuildTarget.WebGL &&
            _frameSourceProp.objectReferenceValue == null
                ? ConvaiModuleFindingSeverity.Warning
                : ConvaiModuleFindingSeverity.Ok;

        protected override void OnRefresh() => _localSources = FindLocalFrameSources();

        protected override void DrawBody()
        {
            DrawValidation();
            DrawFrameSourceSection();
            DrawPublishPolicySection();
        }

        private void DrawValidation()
        {
            // A WebGL build can publish the game view in place of a frame source, and does when it has none:
            // say which picture it will be for this assignment, in place of the checks that only hold for the
            // other platforms.
            if (EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL)
            {
                MonoBehaviour assigned = AssignedFrameSource(_frameSourceProp.objectReferenceValue as MonoBehaviour);
                MonoBehaviour frameSource = WebGLFrameSource(assigned, _localSources, _publisher.gameObject);
                (string title, string message) = WebGLNotice(
                    assigned, frameSource, (VisionWebGLPublishSource)_webGLPublishSourceProp.enumValueIndex);
                // A source that was only found is offered for assignment: exactly the one the build would take.
                if (assigned == null && frameSource != null)
                    Theme.InfoBox(title, message, "Assign", () => AssignSource(frameSource));
                else
                    Theme.InfoBox(title, message);
                return;
            }

            // _publisher.FrameSource is a runtime backing field — null until Play.
            // Read the serialized property instead so the check works in editor mode.
            if (_frameSourceProp.objectReferenceValue == null)
            {
                Theme.WarningBox(
                    "Frame Source Required",
                    "Assign a Camera Vision Frame Source, Webcam Vision Frame Source or Quest Vision Frame Source so the Vision Publisher knows what to stream.",
                    "Auto-Find", AutoFindSource);
            }

            List<MonoBehaviour> localSources = _localSources;
            if (localSources.Count > 1)
            {
                string assignedLabel = _frameSourceProp.objectReferenceValue is MonoBehaviour assignedBehaviour
                    ? DescribeFrameSource(assignedBehaviour)
                    : "none";
                Theme.InfoBox(
                    "More Than One Frame Source Here",
                    $"{localSources.Count} local frame sources were found; '{assignedLabel}' is the assigned one. " +
                    "Keeping the assignment explicit avoids ambiguity.");
            }
        }


        private void DrawFrameSourceSection()
        {
            DrawSection(SectionSourceId, "Frame Source", ConvaiEditorGlyphs.Profile, () =>
            {
                EditorGUILayout.PropertyField(_frameSourceProp, SourceLabel);

                Object assigned = _frameSourceProp.objectReferenceValue;
                if (assigned != null)
                {
                    EditorGUILayout.Space(Theme.SpaceXXS);
                    if (assigned is MonoBehaviour assignedBehaviour)
                    {
                        Theme.FieldCaption($"Connected: {DescribeFrameSource(assignedBehaviour)}");
                    }
                }

                EditorGUILayout.Space(Theme.SpaceXS);

                EditorGUILayout.PropertyField(_videoTrackNameProp, TrackNameLabel);

                // What only a WebGL build reads is set apart and says so, on every build target.
                Theme.GroupCaption(WebGLBuildsCaption);
                EditorGUILayout.PropertyField(_webGLPublishSourceProp, WebGLPublishesLabel);
                Theme.FieldCaption(WebGLPublishesScope);
            });
        }


        private void DrawPublishPolicySection()
        {
            DrawSection(SectionPolicyId, "Publishing", ConvaiEditorGlyphs.Routing, () =>
            {
                EditorGUILayout.PropertyField(_publishPolicyProp, ModeLabel);

                var policy = (VisionPublishPolicy)_publishPolicyProp.enumValueIndex;
                EditorGUILayout.Space(Theme.SpaceXXS);
                Theme.FieldCaption(GetPolicyDescription(policy));

                // Transport caps
                // These are OPTIONAL upper limits applied on top of whichever policy is active.
                // They do not replace the policy – the policy still decides the base behaviour.
                // Setting a cap to 0 means "no cap; let the policy decide."
                // They are shown for every policy including Manual, because caps still apply
                // when EnablePublishing(true) is called from code in Manual mode.
                Theme.GroupCaption(TransportCapsCaption);

                _fpsProp.intValue = EditorGUILayout.IntSlider(MaxPublishFpsLabel, _fpsProp.intValue, 0, 30);
                _bitrateProp.intValue = EditorGUILayout.IntField(MaxBitrateLabel, _bitrateProp.intValue);
            });
        }

        protected override void DrawLiveRows()
        {
            if (_publisher.FrameSource is not { } src)
            {
                Theme.WrappedLabel(NoSourceConnected, Theme.MutedWrapped);
                return;
            }

            EditorGUILayout.BeginHorizontal();
            Theme.LiveCell("Source",
                src is MonoBehaviour behaviour ? behaviour.name : src.GetType().Name,
                Theme.TextPrimary, LiveCellWidth);
            Theme.LiveCell("Capturing", src.IsCapturing ? "Yes" : "No",
                src.IsCapturing ? Theme.AccentBright : Theme.TextPrimary, LiveCellWidth, src.IsCapturing);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(Theme.SpaceXS);

            DrawFrameSourceLiveRows(src);

            if (src is MonoBehaviour sourceBehaviour)
            {
                EditorGUILayout.Space(Theme.SpaceS);
                Theme.WrappedLabel(
                    $"Live Source: {DescribeFrameSource(sourceBehaviour)}",
                    Theme.CaptionWrapped);
            }
        }

        // Helpers

        /// <summary>
        ///     The assigned component as the publisher takes it: one that is no frame source is not used, and the
        ///     publisher looks for a source as if nothing were assigned.
        /// </summary>
        internal static MonoBehaviour AssignedFrameSource(MonoBehaviour assigned) =>
            assigned is IVisionFrameSource ? assigned : null;

        /// <summary>
        ///     The frame source a WebGL build takes, as the publisher resolves it in the player: an assigned
        ///     frame source decides alone; without one the first page canvas source found locally, then a
        ///     CameraVisionFrameSource on the publisher's own object, then the first source found locally.
        ///     Null when there is none.
        /// </summary>
        internal static MonoBehaviour WebGLFrameSource(
            MonoBehaviour assigned, IReadOnlyList<MonoBehaviour> localSources, GameObject publisherObject)
        {
            if (AssignedFrameSource(assigned) != null)
                return assigned;

            for (int i = 0; i < localSources.Count; i++)
            {
                if (localSources[i] is IVisionPageCanvasSource)
                    return localSources[i];
            }

            for (int i = 0; i < localSources.Count; i++)
            {
                if (localSources[i] is CameraVisionFrameSource && localSources[i].gameObject == publisherObject)
                    return localSources[i];
            }

            return localSources.Count > 0 ? localSources[0] : null;
        }

        /// <summary>
        ///     What the inspector says about a WebGL build for this assignment and setting.
        ///     <paramref name="assigned" /> is the assigned frame source, null when the publisher finds
        ///     <paramref name="frameSource" /> itself.
        /// </summary>
        internal static (string Title, string Message) WebGLNotice(
            MonoBehaviour assigned, MonoBehaviour frameSource, VisionWebGLPublishSource webGLPublishSource)
        {
            if (frameSource is IVisionPageCanvasSource)
            {
                return ("WebGL Publishes A Page Canvas",
                    assigned != null
                        ? "A WebGL build publishes the page canvas that this frame source names, not the game " +
                          "view. WebGL Publishes does not apply to a page canvas source."
                        : "Source is empty, so a WebGL build uses the first page canvas source on this object or " +
                          "its children. WebGL Publishes does not apply to it. Found: " +
                          $"{DescribeFrameSource(frameSource)}");
            }

            if (frameSource == null)
            {
                return ("No Frame Source: WebGL Publishes The Game View",
                    "Without a frame source a WebGL build publishes the whole game view, UI included. " +
                    "Add a Camera Vision Frame Source to publish a camera's picture instead. " +
                    "Play Mode in the Editor publishes nothing without a frame source.");
            }

            if (webGLPublishSource == VisionWebGLPublishSource.GameView)
            {
                return ("WebGL Publishes The Game View",
                    "A WebGL build publishes the whole game view, UI included, and does not start the frame " +
                    "source. Play Mode in the Editor still publishes the frame source. To publish it in a WebGL " +
                    "build too, set WebGL Publishes to Frame Source.");
            }

            // Only a camera's picture can be said to leave the screen's UI out.
            string overlay = frameSource is CameraVisionFrameSource ? " Screen Space - Overlay UI is not in it." : string.Empty;
            return ("WebGL Publishes The Frame Source",
                assigned != null
                    ? "A WebGL build publishes this frame source's picture, as other platforms do." + overlay
                    : "Source is empty, so a WebGL build uses the frame source on this object or its children." +
                      overlay + $" Found: {DescribeFrameSource(frameSource)}");
        }

        private void AssignSource(MonoBehaviour frameSource)
        {
            EditorApplication.delayCall += () =>
            {
                if (this == null || _publisher == null || frameSource == null) return;
                serializedObject.Update();
                if (_frameSourceProp.objectReferenceValue != null) return;
                _frameSourceProp.objectReferenceValue = frameSource;
                serializedObject.ApplyModifiedProperties();
                InvalidateRefresh();
                Repaint();
            };
        }

        private void AutoFindSource()
        {
            EditorApplication.delayCall += () =>
            {
                if (this == null || _publisher == null) return;
                serializedObject.Update();
                if (_frameSourceProp.objectReferenceValue != null) return;
                MonoBehaviour found = _publisher.GetComponentInChildren<IVisionFrameSource>(true) as MonoBehaviour
                                      ?? _publisher.GetComponentInParent<IVisionFrameSource>() as MonoBehaviour;
                if (found == null) return;
                _frameSourceProp.objectReferenceValue = found;
                serializedObject.ApplyModifiedProperties();
                InvalidateRefresh();
                Repaint();
            };
        }

        private List<MonoBehaviour> FindLocalFrameSources()
        {
            var sources = new List<MonoBehaviour>();
            MonoBehaviour[] behaviours = _publisher.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < behaviours.Length; i++)
            {
                if (behaviours[i] is IVisionFrameSource)
                    sources.Add(behaviours[i]);
            }

            return sources;
        }

        private static string DescribeFrameSource(MonoBehaviour behaviour)
        {
            if (behaviour is not IVisionFrameSource source)
                return behaviour.name;

            string sourceId = string.IsNullOrWhiteSpace(source.SourceId) ? "None" : source.SourceId;
            return $"{GetHierarchyPath(behaviour.transform)} [{sourceId}] ({behaviour.GetType().Name})";
        }

        private static string GetHierarchyPath(Transform transform)
        {
            if (transform == null)
                return "(unknown)";

            string path = transform.name;
            Transform current = transform.parent;
            while (current != null)
            {
                path = $"{current.name}/{path}";
                current = current.parent;
            }

            return path;
        }

        private static string GetPolicyDescription(VisionPublishPolicy policy) => policy switch
        {
            VisionPublishPolicy.AutoCompatible =>
                "Publishes continuously using a balanced transport budget. " +
                "Automatically stays compatible with the backend. Best default for most projects.",
            VisionPublishPolicy.HighResponsiveness =>
                "Publishes continuously with higher visual fidelity and lower latency. " +
                "Uses more bandwidth and GPU — suitable for high-quality demo scenarios.",
            VisionPublishPolicy.LowOverhead =>
                "Publishes continuously with reduced CPU, GPU, and network usage. " +
                "Best for performance-constrained devices or background vision tasks.",
            VisionPublishPolicy.Manual =>
                "Does NOT publish automatically. " +
                "Call EnablePublishing(true) from code when you want streaming to start. " +
                "Useful when you need full control over when the video track is active.",
            _ => "Unknown mode."
        };
    }
}
