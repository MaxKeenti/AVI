using Convai.Editor.UI;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Core.Diagnostics;
using Convai.Runtime.Diagnostics;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.BodyAnimation.Editor
{
    /// <summary>
    ///     Live mode: a deeper Play-Mode-only monitor than the inspector's compact strip — layer
    ///     weight bars, a foot-slide meter, dialogue/locomotion state, what became of the last
    ///     action request, and the recent transition log. Driven by the existing non-allocating <see cref="ConvaiBodyAnimationController.CaptureSnapshot(BodyAnimationSnapshot)" />
    ///     overload, reusing one owned <see cref="BodyAnimationSnapshot" /> instance so repeated
    ///     repaints never allocate.
    /// </summary>
    internal sealed partial class ConvaiBodyAnimationEditorWindow
    {
        private const int LiveTransitionTailLength = 24;
        private const float FootSlideWarnThreshold = 0.35f;
        private const float StateCellWidth = 130f;
        private const int StateCellCount = 5;
        private int _stateColumns = StateCellCount;

        private static readonly GUIContent NoLayersBuiltContent = new("No layers are built yet.");

        private readonly BodyAnimationSnapshot _snapshot = new();

        private readonly GUIContent _lastActionRequestContent = new();
        private ConvaiBodyAnimationController _lastActionRequestOwner;
        private int _lastActionRequestSequence = -1;
        private bool _lastActionRequestIsProblem;

        private void DrawLiveMode()
        {
            if (!Target.IsRuntimeBuilt)
            {
                GUILayout.Space(ConvaiEditorTheme.SpaceXL);
                ConvaiEditorTheme.WindowEmptyState("Animation Graph Not Built", BodyAnimationEditorStrings.LiveNotBuiltMessage);
                return;
            }

            Target.CaptureSnapshot(_snapshot);

            GUILayout.Space(ConvaiEditorTheme.SpaceS);
            DrawStateRow();
            GUILayout.Space(ConvaiEditorTheme.SpaceL);
            DrawLayerWeights();
            GUILayout.Space(ConvaiEditorTheme.SpaceL);
            DrawLastActionRequest();
            GUILayout.Space(ConvaiEditorTheme.SpaceL);
            DrawTransitionLog();

        }

        private void DrawLastActionRequest()
        {
            if (ConvaiEditorSections.Begin("ConvaiBodyAnimationEditorWindow.Live", "LiveLastAction", BodyAnimationEditorStrings.LiveLastActionHeader, ConvaiEditorGlyphs.Run, accent: ConvaiEditorTheme.StatusInfo))
            {
                try
                {
                    using var body = ConvaiEditorSections.Body();
                    BodyAnimationActionRequest request = Target.LastActionRequest;
                    if (request.Outcome == BodyAnimationActionRequestOutcome.None)
                    {
                        ConvaiEditorTheme.Paragraph(
                            BodyAnimationEditorStrings.LiveLastActionNone, ConvaiEditorTheme.CaptionWrapped);
                        return;
                    }

                    if (_lastActionRequestOwner != Target || _lastActionRequestSequence != request.Sequence)
                    {
                        _lastActionRequestOwner = Target;
                        _lastActionRequestSequence = request.Sequence;
                        _lastActionRequestContent.text = BodyAnimationEditorStrings.DescribeActionRequest(in request);
                        _lastActionRequestIsProblem = BodyAnimationEditorStrings.IsActionRequestProblem(in request);
                    }

                    if (_lastActionRequestIsProblem)
                        ConvaiEditorTheme.WarningBox("Action Needs Attention", _lastActionRequestContent.text);
                    else
                        using (ConvaiEditorTheme.PanelScope())
                            ConvaiEditorTheme.Paragraph(_lastActionRequestContent, ConvaiEditorTheme.CaptionWrapped);

                }
                finally { ConvaiEditorSections.End(); }
            }
        }

        private void DrawStateRow()
        {
            if (ConvaiEditorSections.Begin("ConvaiBodyAnimationEditorWindow.Live", "LiveState", "Runtime State", ConvaiEditorGlyphs.Live, accent: ConvaiEditorTheme.StatusInfo))
            {
                try
                {
                    using var body = ConvaiEditorSections.Body();
                    // Keep the row count fixed between Layout and Repaint, including during a resize.
                    if (Event.current.type == EventType.Layout)
                    {
                        RectOffset caption = EditorStyles.miniLabel.margin;
                        RectOffset value = EditorStyles.label.margin;
                        _stateColumns = StateColumnCount(ConvaiEditorSections.BodyWidth(ModeBodyWidth),
                            Mathf.Max(caption.left, value.left), Mathf.Max(caption.right, value.right));
                    }
                    for (int first = 0; first < StateCellCount; first += _stateColumns)
                    {
                        EditorGUILayout.BeginHorizontal();
                        try
                        {
                            for (int cell = first; cell < Mathf.Min(first + _stateColumns, StateCellCount); cell++)
                                DrawStateCell(cell);
                        }
                        finally { EditorGUILayout.EndHorizontal(); }
                    }

                }
                finally { ConvaiEditorSections.End(); }
            }
        }

        internal static int StateColumnCount(float bodyWidth, float leftMargin, float rightMargin)
        {
            float gap = Mathf.Max(leftMargin, rightMargin);
            return Mathf.Clamp(Mathf.FloorToInt((bodyWidth - leftMargin - rightMargin + gap) /
                (StateCellWidth + gap)), 1, StateCellCount);
        }

        private void DrawStateCell(int cell)
        {
            switch (cell)
            {
                case 0:
                    ConvaiEditorTheme.LiveCell(
                        ConvaiDialogueStateLabels.RowLabel,
                        ConvaiDialogueStateLabels.Name(_snapshot.DialogueState), ConvaiEditorTheme.AccentBright, StateCellWidth, true);
                    break;
                case 1:
                    string locomotion = string.IsNullOrEmpty(_snapshot.LocomotionState) ? "—" : _snapshot.LocomotionState;
                    ConvaiEditorTheme.LiveCell(
                        BodyAnimationEditorStrings.LiveLocomotionStateLabel,
                        locomotion, ConvaiEditorTheme.StatusInfo, StateCellWidth, true);
                    break;
                case 2:
                    float slide = Mathf.Abs(_snapshot.AgentSpeed - _snapshot.AnimationSpeed);
                    ConvaiEditorTheme.LiveCell(
                        BodyAnimationEditorStrings.LiveFootSlideLabel, $"{slide:0.00} m/s",
                        slide > FootSlideWarnThreshold ? ConvaiEditorTheme.StatusWarn : ConvaiEditorTheme.TextPrimary,
                        StateCellWidth, true);
                    break;
                case 3:
                    ConvaiEditorTheme.LiveCell(
                        BodyAnimationEditorStrings.LiveDesiredSpeedLabel,
                        $"{_snapshot.DesiredSpeed:0.00} m/s", ConvaiEditorTheme.TextPrimary, StateCellWidth);
                    break;
                case 4:
                    ConvaiEditorTheme.LiveCell(
                        BodyAnimationEditorStrings.LiveRemainingDistanceLabel,
                        $"{_snapshot.RemainingDistance:0.00} m", ConvaiEditorTheme.TextPrimary, StateCellWidth);
                    break;
            }
        }

        private void DrawLayerWeights()
        {
            if (ConvaiEditorSections.Begin("ConvaiBodyAnimationEditorWindow.Live", "LiveLayers", BodyAnimationEditorStrings.LiveLayerWeightsHeader, ConvaiEditorGlyphs.Motion, accent: ConvaiEditorTheme.StatusInfo))
            {
                try
                {
                    using var body = ConvaiEditorSections.Body();
                    for (int i = 0; i < _snapshot.Layers.Count; i++)
                    {
                        BodyAnimationLayerSnapshot layer = _snapshot.Layers[i];
                        Rect row = GUILayoutUtility.GetRect(0f, 20f, GUILayout.ExpandWidth(true));

                        var labelRect = new Rect(row.x, row.y, 150f, row.height);
                        GUI.Label(labelRect, $"{layer.Name}  ·  {layer.Clip}", ConvaiEditorTheme.MicroLabel);

                        var barTrack = new Rect(labelRect.xMax + 6f, row.y + 4f, row.width - labelRect.width - 60f, 12f);
                        ConvaiEditorTheme.FillRounded(barTrack, ConvaiEditorTheme.InnerBg, 3f);
                        float weight = Mathf.Clamp01(layer.FinalWeight);
                        var barFill = new Rect(barTrack.x, barTrack.y, barTrack.width * weight, barTrack.height);
                        ConvaiEditorTheme.FillRounded(
                            barFill,
                            layer.Additive ? ConvaiEditorTheme.StatusInfo : ConvaiEditorTheme.Accent, 3f);

                        var valueRect = new Rect(barTrack.xMax + 6f, row.y, 48f, row.height);
                        GUI.Label(valueRect, $"{weight:P0}", ConvaiEditorTheme.MicroLabelRight);
                    }

                    if (_snapshot.Layers.Count == 0)
                        ConvaiEditorTheme.WrappedLabel(NoLayersBuiltContent, ConvaiEditorTheme.CaptionWrapped);

                }
                finally { ConvaiEditorSections.End(); }
            }
        }

        private void DrawTransitionLog()
        {
            if (ConvaiEditorSections.Begin("ConvaiBodyAnimationEditorWindow.Live", "LiveTransitions", BodyAnimationEditorStrings.LiveTransitionLogHeader, ConvaiEditorGlyphs.Routing, accent: ConvaiEditorTheme.StatusInfo))
            {
                try
                {
                    using var body = ConvaiEditorSections.Body();
                    if (_snapshot.RecentTrace.Count == 0)
                    {
                        ConvaiEditorTheme.WrappedLabel(BodyAnimationEditorStrings.LiveTransitionLogEmpty, ConvaiEditorTheme.CaptionWrapped);
                        return;
                    }

                    int first = Mathf.Max(0, _snapshot.RecentTrace.Count - LiveTransitionTailLength);
                    using (ConvaiEditorTheme.PanelScope())
                    {
                        for (int i = _snapshot.RecentTrace.Count - 1; i >= first; i--)
                        {
                            TraceEntry entry = _snapshot.RecentTrace[i];
                            ConvaiEditorTheme.WrappedLabel($"[{entry.Time:0.00}s] {entry.Message}", ConvaiEditorTheme.CaptionWrapped);
                        }
                    }

                }
                finally { ConvaiEditorSections.End(); }
            }
        }
    }
}
