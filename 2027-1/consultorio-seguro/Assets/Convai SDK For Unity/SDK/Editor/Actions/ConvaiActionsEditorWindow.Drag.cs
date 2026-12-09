using static Convai.Editor.Actions.ConvaiActionsAuthoring;
using System.Collections.Generic;
using Convai.Domain.Types;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Actions
{
    /// <summary>
    ///     Dragging actions in the left pane: one gesture that both files an action under a category
    ///     and places it where it was dropped.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Two drop targets, drawn differently and never both live. Between two rows draws an
    ///         insertion line and lands the action at that position, taking that section's category.
    ///         On a header it draws a tinted plate and lands the action at the end of that group.
    ///     </para>
    ///     <para>
    ///         One drag is one undo entry, and a drop that changes nothing records none at all.
    ///     </para>
    /// </remarks>
    internal sealed partial class ConvaiActionsEditorWindow
    {
        private const string DragDataKey = "Convai.ActionsEditor.DraggedActions";
        private const string DragTitle = "Move Actions";

        /// <summary>How far the pointer must travel before a click on a row becomes a drag.</summary>
        private const float DragThreshold = 4f;

        private readonly List<ConvaiActionRow> _draggedRows = new();
        private Vector2 _dragCandidateStart;
        private ConvaiActionDefinition _dragCandidate;

        /// <summary>True while this window is the source of the in-flight drag.</summary>
        private bool IsDraggingRows =>
            _draggedRows.Count > 0 && ReferenceEquals(DragAndDrop.GetGenericData(DragDataKey), this);

        // ── Source ─────────────────────────────────────────────────────────────

        /// <summary>
        ///     Turns a press-and-move on a row card into a drag of the whole selection (or of just
        ///     that row when it is not part of the selection).
        /// </summary>
        private void HandleRowDragSource(ConvaiActionRow row, Rect card)
        {
            Event current = Event.current;
            switch (current.type)
            {
                case EventType.MouseDown when current.button == 0 && card.Contains(current.mousePosition):
                    _dragCandidate = row.Definition;
                    _dragCandidateStart = current.mousePosition;
                    break;

                case EventType.MouseDrag when _dragCandidate != null &&
                                              ReferenceEquals(_dragCandidate, row.Definition) &&
                                              Vector2.Distance(current.mousePosition, _dragCandidateStart) > DragThreshold:
                    BeginRowDrag(row);
                    current.Use();
                    break;

                case EventType.MouseUp:
                    _dragCandidate = null;
                    break;
            }
        }

        private void BeginRowDrag(ConvaiActionRow row)
        {
            _draggedRows.Clear();

            // Dragging a row that is part of a multi-selection carries the whole selection, in the
            // order it is displayed in; dragging any other row carries just that row.
            if (IsRowSelected(row.Definition) && HasMultiSelection)
                CollectSelectedRowsInOrder(_draggedRows);

            if (_draggedRows.Count == 0)
                _draggedRows.Add(row);

            DragAndDrop.PrepareStartDrag();
            DragAndDrop.SetGenericData(DragDataKey, this);
            DragAndDrop.objectReferences = new Object[0];
            DragAndDrop.StartDrag(_draggedRows.Count == 1 ? _draggedRows[0].DisplayName : DragTitle);
            _dragCandidate = null;
        }

        private void EndRowDrag()
        {
            _draggedRows.Clear();
            _dragCandidate = null;
            DragAndDrop.SetGenericData(DragDataKey, null);
        }

        // ── Drop: between rows ─────────────────────────────────────────────────

        /// <summary>
        ///     Handles a drop onto one row card: the top half means "before this action", the bottom
        ///     half "after it", and either way the dragged actions take this row's category.
        /// </summary>
        private void HandleRowDropTarget(ConvaiActionConfigSource source, ConvaiActionRow row, Rect card)
        {
            if (!IsDraggingRows || !card.Contains(Event.current.mousePosition))
                return;

            bool after = Event.current.mousePosition.y > card.center.y;
            bool allowed = CanDropOn(row);

            switch (Event.current.type)
            {
                case EventType.DragUpdated:
                    DragAndDrop.visualMode = allowed ? DragAndDropVisualMode.Move : DragAndDropVisualMode.Rejected;
                    if (allowed)
                        DrawInsertionLine(card, after);
                    Event.current.Use();
                    break;

                case EventType.Repaint when allowed:
                    DrawInsertionLine(card, after);
                    break;

                case EventType.DragPerform:
                    DragAndDrop.AcceptDrag();
                    if (allowed)
                        DropRows(source, row.Definition, after,
                            ConvaiActionCategory.Normalize(row.Definition?.Category));
                    EndRowDrag();
                    Event.current.Use();
                    break;

                case EventType.DragExited:
                    EndRowDrag();
                    break;
            }
        }

        /// <summary>Handles a drop onto a category header: the actions land at the end of that group.</summary>
        private void HandleHeaderDropTarget(ConvaiActionConfigSource source, ConvaiActionGroup group, Rect header)
        {
            if (!IsDraggingRows || group.Kind != ConvaiActionGroupKind.Category ||
                !header.Contains(Event.current.mousePosition))
                return;

            bool allowed = _draggedRows.Count > 0;

            switch (Event.current.type)
            {
                case EventType.DragUpdated:
                    DragAndDrop.visualMode = allowed ? DragAndDropVisualMode.Move : DragAndDropVisualMode.Rejected;
                    if (allowed)
                        DrawHeaderDropPlate(header);
                    Event.current.Use();
                    break;

                case EventType.Repaint when allowed:
                    DrawHeaderDropPlate(header);
                    break;

                case EventType.DragPerform:
                    DragAndDrop.AcceptDrag();
                    if (allowed)
                        DropOnCategory(source, group.CategoryName);
                    EndRowDrag();
                    Event.current.Use();
                    break;

                case EventType.DragExited:
                    EndRowDrag();
                    break;
            }
        }

        /// <summary>Whether the carried rows may land on this one: never onto one of themselves.</summary>
        private bool CanDropOn(ConvaiActionRow target)
        {
            for (int i = 0; i < _draggedRows.Count; i++)
            {
                if (ReferenceEquals(_draggedRows[i].Definition, target.Definition))
                    return false; // Dropping a row onto itself is a no-op, not a move.
            }

            return true;
        }

        private static void DrawInsertionLine(Rect card, bool after)
        {
            var line = new Rect(card.x + 2f, after ? card.yMax - 1f : card.y - 1f, card.width - 4f, 2f);
            Theme.FillRounded(line, Theme.Accent, 1f);
        }

        private static void DrawHeaderDropPlate(Rect header)
        {
            Theme.FillRounded(header, Theme.Fade(Theme.Accent, 0.18f), 4f);
            Theme.StrokeRounded(header, Theme.Fade(Theme.Accent, 0.7f), 4f);
        }

        // ── Drop: the write ────────────────────────────────────────────────────

        private void DropOnCategory(ConvaiActionConfigSource source, string category)
        {
            IReadOnlyList<ConvaiActionDefinition> owned = source.Definitions;

            // "End of this group" is expressed as an anchor rather than an index, so the arithmetic
            // stays in one place — the one that already knows what removing the moved rows does.
            ConvaiActionDefinition anchor = ConvaiActionsGrouping.FindLastInCategory(owned, category);
            DropRows(source, anchor, true, category);
        }

        /// <summary>
        ///     Applies one drag: re-files the carried rows under <paramref name="category" /> and moves
        ///     them next to <paramref name="anchor" />, as a single undo entry. A drop that would change
        ///     nothing writes nothing.
        /// </summary>
        private void DropRows(
            ConvaiActionConfigSource source,
            ConvaiActionDefinition anchor,
            bool after,
            string category)
        {
            if (!ConvaiActionsAuthoring.DropRows(source, _draggedRows, anchor, after, category)) return;

            InvalidateAutomaticGroupAxis();
            ApplyAutomaticGroupAxis(source);
            ExpandGroup(ConvaiActionsGrouping.BuildCategoryGroupKey(category));
            Repaint();
        }


    }
}
