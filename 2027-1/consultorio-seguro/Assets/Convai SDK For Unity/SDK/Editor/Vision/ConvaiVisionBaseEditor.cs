using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Runtime.Vision.Sources;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Vision
{
    /// <summary>
    ///     Shared base for the Vision module's custom editors. The Convai header, section cards,
    ///     message boxes, live cells and the Live section all come from
    ///     <see cref="ConvaiInspectorEditor" />; this base adds what the four Vision inspectors share:
    ///     the chip, the Live section's tint and the frame-source Live grid.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This class used to carry a complete second implementation of frame the SDK already had:
    ///         its own header renderer, its own info/warning/error boxes, its own live cells, five
    ///         <see cref="GUIStyle" /> allocations and three hardcoded status colours. It even generated
    ///         a circle <see cref="Texture2D" /> at runtime for its status dot — which
    ///         <see cref="Theme.StatusDot" /> draws on the GPU with no texture at all — and
    ///         destroyed it in <c>OnDisable</c>.
    ///     </para>
    ///     <para>
    ///         <b>The chip.</b> Out of Play Mode it reports the setup checks the inspector shows
    ///         (<see cref="SetupSeverity" />); in Play Mode it reports whether the component is
    ///         producing frames (<see cref="IsActive" />). It used to read <c>Ready</c> in Edit Mode
    ///         whatever the setup.
    ///     </para>
    ///     <para>
    ///         <b>Accessibility.</b> This is <c>internal</c>, like every other Convai editor base. It was
    ///         previously <c>public</c>, which was an oversight rather than a decision — and a public
    ///         type cannot derive from the internal shared base, so it was also the one thing blocking
    ///         Vision from joining the design system.
    ///     </para>
    /// </remarks>
    internal abstract class ConvaiVisionBaseEditor : ConvaiInspectorEditor
    {
        /// <summary>Fixed width for live-status grid columns, so values stay aligned as they change.</summary>
        protected const float LiveCellWidth = 110f;

        /// <summary>Whether the running component is producing frames right now. Read in Play Mode only.</summary>
        protected abstract bool IsActive { get; }

        /// <summary>
        ///     The worst of the setup checks this inspector shows in Edit Mode. Drives the Edit Mode
        ///     chip, so it must agree with the boxes the body draws.
        /// </summary>
        protected virtual ConvaiModuleFindingSeverity SetupSeverity => ConvaiModuleFindingSeverity.Ok;

        protected virtual bool IsConfigured => true;

        protected sealed override ConvaiChipFacts? ChipFacts => SetupFacts(IsConfigured, SetupSeverity, busy: IsActive);

        protected sealed override bool HasLiveRows => true;

        /// <summary>
        ///     Faintly accent-tinted while the component is producing frames, plain card surface
        ///     otherwise. The tint is what makes "this is live right now" readable at a glance without
        ///     reading the values.
        /// </summary>
        protected sealed override Color? LiveBackground => IsActive ? Theme.Tint(Theme.Accent) : null;

        /// <summary>Resolution, Frame Rate, Frames, readiness, identifier and optional source status.</summary>
        protected void DrawFrameSourceLiveRows(IVisionFrameSource source)
        {
            if (source == null) return;
            var statusProvider = source as IVisionFrameSourceStatusProvider;

            EditorGUILayout.BeginHorizontal();
            Theme.LiveCell("Resolution",
                $"{source.FrameDimensions.Width}×{source.FrameDimensions.Height}", Theme.TextPrimary, LiveCellWidth);
            Theme.LiveCell("Frame Rate", $"{source.TargetFrameRate:F0}", Theme.TextPrimary, LiveCellWidth);
            Theme.LiveCell("Frames", $"{source.FrameCount}", Theme.TextPrimary, LiveCellWidth);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(Theme.SpaceXS);

            EditorGUILayout.BeginHorizontal();
            Theme.LiveCell("Frame Ready", source.IsFrameReady ? "Yes" : "No",
                source.IsFrameReady ? Theme.AccentBright : Theme.TextPrimary, LiveCellWidth, source.IsFrameReady);
            string id = string.IsNullOrEmpty(source.SourceId) ? "None" : source.SourceId;
            Theme.LiveCell("Identifier", id, Theme.TextPrimary, LiveCellWidth);
            EditorGUILayout.EndHorizontal();

            if (statusProvider == null) return;

            EditorGUILayout.Space(Theme.SpaceXS);
            EditorGUILayout.BeginHorizontal();
            Theme.LiveCell("State", StateWord(statusProvider.State), Theme.TextPrimary, LiveCellWidth);
            Theme.LiveCell("Error", ErrorWord(statusProvider.ErrorKind), Theme.TextPrimary, LiveCellWidth);
            EditorGUILayout.EndHorizontal();

            if (!string.IsNullOrWhiteSpace(statusProvider.StatusMessage))
            {
                EditorGUILayout.Space(Theme.SpaceS);
                Theme.WrappedLabel(statusProvider.StatusMessage, Theme.CaptionWrapped);
            }
        }

        /// <summary>The readable word for a source state.</summary>
        internal static string StateWord(VisionSourceState state) => state switch
        {
            VisionSourceState.Idle => "Idle",
            VisionSourceState.AwaitingPermission => "Awaiting Permission",
            VisionSourceState.Starting => "Starting",
            VisionSourceState.Ready => "Ready",
            VisionSourceState.Degraded => "Degraded",
            VisionSourceState.Stopped => "Stopped",
            VisionSourceState.Failed => "Failed",
            _ => "Unknown"
        };

        /// <summary>The readable word for a source error.</summary>
        internal static string ErrorWord(VisionSourceErrorKind kind) => kind switch
        {
            VisionSourceErrorKind.None => "None",
            VisionSourceErrorKind.Timeout => "Timed Out",
            VisionSourceErrorKind.PermissionDenied => "Permission Denied",
            VisionSourceErrorKind.UnsupportedPlatform => "Unsupported Platform",
            VisionSourceErrorKind.DeviceUnavailable => "Device Unavailable",
            VisionSourceErrorKind.InvalidConfiguration => "Invalid Configuration",
            _ => "Unknown"
        };
    }
}
