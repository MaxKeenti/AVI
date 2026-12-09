using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Editor.UI;
using Convai.Runtime.SceneMetadata;
using Convai.Runtime.SceneTagging;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.SceneTagging
{
    /// <summary>Review mode: toolbar, object list pane, detail pane, overview pane and the Apply footer.</summary>
    internal sealed partial class SceneTaggerWindow
    {
        private const float RowHeight = 62f, RowThumb = 34f, ImageSize = 300f;

        /// <summary>Drops the filter picker so it sits centred on the taller search field beside it.</summary>
        private const float FilterPickerTopNudge = 1f;

        private static readonly GUIContent ReviewSearchPlaceholder = new("Search objects, notes, errors");
        private static readonly GUIContent[] FilterOptions = { new("All"), new("Ready"), new(ConvaiEditorChips.NeedsAttention.Content.text), new("Applied"), new("Checked") };
        private static readonly GUIContent BulkMenu = new(Theme.MoreLabel, "More tools: batch operations on checked rows and the Hierarchy selection.");
        private static readonly GUIContent IncludeToggle = new("", "Include this object when applying.");
        private static readonly GUIContent CheckToggle = new("", "Check for batch operations.");
        private static readonly GUIContent ObjectsTile = new("Objects"), ReadyTile = new("Ready"), AttentionTile = new(ConvaiEditorChips.ToFixLabel), AppliedTile = new("Applied");
        private static readonly GUIContent CaptureHeader = new("Capture"), TextHeader = new("Approved Text"), PositionsHeader = new("Standing Positions");
        private static readonly GUIContent AnalyzeSaved = new("Analyze Saved Image", "Send this object's saved image to Convai Vision again. No new capture is taken.");
        private static readonly GUIContent Recapture = new("Auto Recapture & Analyze", "Capture a fresh image of this object automatically, then analyze it.");
        private static readonly GUIContent EditView = new("Edit View", "Orbit, pan and zoom an isolated preview to choose a better image. Camera moves make no Vision request.");
        private static readonly GUIContent ResetView = new("Reset View", "Discard the camera changes and return to the saved image's view."), UseView = new("Use View"), UseAndAnalyze = new("Use & Analyze");
        private static readonly GUIContent FullSize = new("Full Size", "Open the saved image at full size."), FailedRetake = new("View Failed Retake Image", "Open the image from the retake that did not complete.");
        private static readonly GUIContent NameLabel = new("Name", "Use a short, useful spoken name, ideally one to three words."), NamePlaceholder = new("Approved name");
        private static readonly GUIContent DescriptionLabel = new("Description", "Describe useful visible details in one or two sentences.");
        private static readonly GUIContent NotesPlaceholder = new("Correction notes for the next analysis, for example: this is a fire extinguisher, not a bottle.");
        private static readonly GUIContent GeneratePositions = new("Generate Standing Positions"), RegeneratePositions = new("Regenerate Standing Positions"), ClearPositions = new("Clear Generated Positions");
        private static readonly GUIContent RemoveRow = new("Remove From Review", "Drop this object from the review. Nothing changes in the scene.");
        private static readonly GUIContent MoreMenu = new(Theme.MoreLabel, "More tools: release images, remove generated content, library version.");
        private static readonly GUIContent OrbitHint = new("Drag to orbit · Shift-drag to pan · Scroll to zoom");
        private static readonly GUIContent ScratchName = new(), ScratchStatus = new(), ScratchPill = new(), ScratchCounter = new(), ScratchPrimary = new(), ScratchBlocked = new();

        private static readonly GUIContent BackToSetup = new("Back To Setup", "Return to Setup. The current review is discarded; applied objects stay in the scene.");
        private static readonly GUIContent SelectHierarchy = new("Select In Hierarchy", "Select and ping this object in the Hierarchy."), FocusLabel = new("Focus", "Frame this object in the Scene view.");
        private static readonly GUIContent InspectLabel = new("Inspect", "Open this object in the review."), ContinueReview = new("Continue To Review");
        private static readonly GUIContent AnalyzeAnyway = new("Analyze Anyway", "Analyze this object even though its image has little visual detail."), ScratchRetry = new();
        private static readonly GUIContent GuidanceUsed = new("Guidance Used", "Inspect the frozen guidance for this review."), ImagesOnly = new("Images Only", "Inspect the frozen guidance for this review.");
        private static readonly GUIContent CheckAllToggle = new("", "Check or clear all eligible rows currently shown by the search filter.");
        private static readonly GUIContent GeneratePositionsToggle = new("Generate Standing Positions", "Generate best-effort NavMesh positions beside included objects. Missing positions do not prevent metadata Apply.");
        private static readonly GUIContent RefineSuggestion = new("Refine Suggestion", "The note applies only to this object and is not stored in the scene.");
        private static readonly GUIContent AnalyzeWithNote = new("Analyze With Note", "Analyze this object's saved image using its note and editable suggestion."), ClearNote = new("Clear Note");
        private static readonly GUIContent ScratchSummary = new(), ScratchTooltip = new(), ScratchRowState = new(), ScratchNote = new("Note");
        private static readonly GUIContent ScratchAttention = new(), ScratchSkipped = new(), ScratchScore = new();

        private float _split = .36f;
        private bool _draggingSplitter;
        private Vector2 _listScroll, _detailScroll;
        private SceneTaggerRow[] _order;

        private void DrawReview(float contentWidth)
        {
            DrawReviewToolbar(contentWidth);
            HandleReviewKeyboard();
            if (Session.Rows.Count == 0)
            {
                Theme.EmptyState(ConvaiEditorGlyphs.Discovery, "All Suggestions Removed",
                    "Add the Hierarchy selection from the " + Theme.MoreLabel + " menu, or choose Back To Setup above to explore again.");
                return;
            }
            float maxListWidth = Mathf.Max(260f, contentWidth - 480f);
            float listWidth = Mathf.Clamp(contentWidth * _split, 260f, maxListWidth);
            float detailWidth = contentWidth - listWidth - CardGap - 1f;
            using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandHeight(true)))
            {
                DrawListPane(listWidth);
                Rect divider = GUILayoutUtility.GetRect(1f, 1f, GUILayout.Width(1f), GUILayout.ExpandHeight(true));
                Theme.DividerLine(divider, Theme.Divider);
                // Grab area sits right of the divider so the list's scrollbar keeps its own clicks.
                Rect handle = new Rect(divider.x - 1f, divider.y, CardGap + 1f, divider.height);
                EditorGUIUtility.AddCursorRect(handle, MouseCursor.ResizeHorizontal);
                Event current = Event.current;
                if (current.type == EventType.MouseDown && handle.Contains(current.mousePosition)) { _draggingSplitter = true; current.Use(); }
                // Clamp to the width actually drawn: an unclamped ratio kept moving past the limit, so
                // dragging back did nothing until it returned (the divider felt stuck).
                if (_draggingSplitter && current.type == EventType.MouseDrag)
                { _split = Mathf.Clamp(listWidth + current.delta.x, 260f, maxListWidth) / contentWidth; current.Use(); Repaint(); }
                if (_draggingSplitter && current.type == EventType.MouseUp)
                { _draggingSplitter = false; ConvaiEditorUiState.SetFloat(StateOwner, "Split", _split, ConvaiEditorUiScope.Project); current.Use(); }
                GUILayout.Space(CardGap);
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(detailWidth), GUILayout.ExpandHeight(true)))
                {
                    // The completion summary takes the detail pane until a row is picked or it is dismissed.
                    _detailScroll = EditorGUILayout.BeginScrollView(_detailScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
                    if (Session.ShowSummary) DrawCompletionSummary(); else DrawDetailPane(detailWidth);
                    EditorGUILayout.EndScrollView();
                }
            }
        }

        private void DrawReviewFooter(Rect bar)
        {
            int ready = Session.Rows.Count(r => r.CanApply);
            ScratchPrimary.text = $"Apply {ready}";
            ScratchPrimary.tooltip = !Interactive ? "Wait for exploration to finish before applying scene changes." : _editingView ? "Finish or cancel Edit View before applying scene changes." : ready == 0 ? "Include at least one completed suggestion first." : "Add or update Convai world objects in one undoable editor operation. Saving remains a separate action.";
            int applied = Session.Rows.Count(r => r.Status == SceneTaggerStatus.Applied);
            // Right-hand controls share the footer's centre line; the two text lines sit left of them.
            var moreRect = new Rect(bar.xMax - Inset - 22f, bar.y + 21f, 22f, 22f);
            var applyRect = new Rect(moreRect.x - Theme.SpaceM - 100f, bar.y + 19f, 100f, 26f);
            var toggleRect = new Rect(applyRect.x - 210f, bar.y + 22f, 200f, 20f);
            float textWidth = toggleRect.x - bar.x - Inset * 2f;
            GUI.Label(new Rect(bar.x + Inset, bar.y + 12f, textWidth, 18f), $"Included {Session.Rows.Count(r => r.Included && r.Status != SceneTaggerStatus.Applied)} · Not Included {Session.Rows.Count(r => !r.Included && r.Status != SceneTaggerStatus.Applied)} · Applied {applied}", Theme.CardLine);
            string summary = string.IsNullOrEmpty(Session.LastApplySummary) ? "Nothing changes in the scene until Apply." : Session.LastApplySummary;
            ScratchSummary.text = ScratchSummary.tooltip = summary;
            // Apply summaries can run two sentences (plus a payload warning, or an Undo/Redo notice), so wrap
            // them as a neutral caption; the tooltip carries the full text if it still runs long.
            GUI.Label(new Rect(bar.x + Inset, bar.y + 30f, textWidth, 32f), ScratchSummary, Theme.CaptionWrapped);
            using (new EditorGUI.DisabledScope(!CanBatch))
            {
                Session.Settings.GenerateMovementPoints = GUI.Toggle(toggleRect, Session.Settings.GenerateMovementPoints, GeneratePositionsToggle);
                using (new EditorGUI.DisabledScope(ready == 0))
                    if (Theme.PrimaryButton(applyRect, ScratchPrimary)) Act(Session.Apply);
                if (Theme.IconButton(moreRect, MoreMenu))
                {
                    var menu = new GenericMenu();
                    menu.AddItem(new GUIContent("Release Applied Images"), false, () => { DisposePreview(); Session.ReleaseAppliedImages(); });
                    menu.AddItem(new GUIContent("Remove Untouched Generated Content From Selected Objects"), false, () => Act(() => SceneTaggerApplyService.RemoveGenerated(Selection.gameObjects)));
                    menu.AddSeparator("");
                    menu.AddItem(new GUIContent("Show Analysis Library Version"), false, () => Act(() => ConvaiEditorFeedback.Toast(this, $"Analysis library {SceneTaggerCoreAdapter.Instance.Version}", 3d)));
                    menu.DropDown(moreRect);
                }
            }
        }

        #region Toolbar and list pane

        private void DrawReviewToolbar(float contentWidth)
        {
            // Row 1: navigation left, batch menu right. Row 2: search and filter. Counts live in the list header.
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!Interactive || _editingView))
                {
                    if (Theme.GhostButtonInline(BackToSetup)) RequestMode(SceneTaggerMode.Setup);
                    GUILayout.Space(Theme.SpaceS);
                    SceneTaggerSettings snapshot = Session.RunSettings;
                    bool guidance = !string.IsNullOrWhiteSpace(snapshot?.SceneDescription) || !string.IsNullOrWhiteSpace(snapshot?.Focus);
                    GUIContent guidanceLabel = guidance ? GuidanceUsed : ImagesOnly;
                    Rect guidanceRect = GUILayoutUtility.GetRect(Theme.GhostButtonWidth(guidanceLabel), 22f, GUILayout.ExpandWidth(false));
                    if (Theme.GhostButton(guidanceRect, guidanceLabel)) PopupWindow.Show(guidanceRect, new GuidancePopup(this));
                }
                GUILayout.FlexibleSpace();
                // A framed button, like the Actions Editor's: a bare mark in the corner is easy to miss.
                if (Theme.GhostButtonInline(BulkMenu)) ShowBulkMenu();
            }
            GUILayout.Space(Theme.SpaceXS);
            using (new EditorGUILayout.HorizontalScope())
            {
                Rect searchRect = GUILayoutUtility.GetRect(Mathf.Min(260f, contentWidth * 0.3f), 24f, GUILayout.ExpandWidth(false));
                _search = Theme.SearchField(searchRect, _search, ReviewSearchPlaceholder,
                    "Search object names, descriptions, notes, errors and sources.", ClearSearch, "Convai.SceneTagger.ReviewSearch");
                GUILayout.Space(Theme.SpaceL);
                // A set width, not ExpandWidth: beside the flexible space below, an expanding picker
                // collapses to its labels and loses its padding.
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(Mathf.Min(460f, contentWidth * 0.5f))))
                {
                    GUILayout.Space(FilterPickerTopNudge);
                    int picked = Theme.SegmentedPicker(FilterOptions, _filter);
                    if (picked >= 0) _filter = picked;
                }
                GUILayout.FlexibleSpace();
            }
            GUILayout.Space(Theme.SpaceM);
        }

        private void ShowBulkMenu()
        {
            ShowRowMenu(() => Session.Rows.Where(r => r.Checked));
        }

        private bool CanBatch => Interactive && !_editingView;
        private void ShowRowMenu(Func<IEnumerable<SceneTaggerRow>> candidates, bool single = false)
        {
            var menu = new GenericMenu();
            SceneTaggerRow[] Eligible() => candidates().Where(SceneTaggerReview.Eligible).ToArray();
            // The bulk menu counts checked rows; a row's own context menu acts on that row and names the action only.
            void Add(string bulkTitle, string rowTitle, Func<SceneTaggerRow, bool> predicate, Action<SceneTaggerRow[]> action, bool removal = false)
            {
                SceneTaggerRow[] Candidates() => removal ? candidates().Where(SceneTaggerReview.Removable).ToArray() : Eligible();
                int count = Candidates().Count(predicate);
                var label = new GUIContent(single ? rowTitle : $"{bulkTitle} ({count})");
                if (!CanBatch || count == 0) menu.AddDisabledItem(label);
                else menu.AddItem(label, false, () => Act(() =>
                {
                    if (!CanBatch) throw new InvalidOperationException("Finish or cancel Edit View and wait for the current operation before changing checked rows.");
                    action(Candidates().Where(predicate).ToArray()); Session.Notify();
                }));
            }
            Add("Include Checked", "Include", r => SceneTaggerReview.Complete(r), rows => { foreach (var row in rows) row.Included = true; });
            Add("Exclude Checked", "Exclude", _ => true, rows => { foreach (var row in rows) row.Included = false; });
            menu.AddSeparator("");
            Add("Analyze Checked With Notes", AnalyzeWithNote.text, r => !string.IsNullOrWhiteSpace(r.Note) && SceneTaggerReview.HasUsableImage(r), rows => AnalyzeRows(rows));
            Add("Analyze All Checked", AnalyzeSaved.text, SceneTaggerReview.HasUsableImage, rows => AnalyzeRows(rows));
            Add("Recapture & Analyze Checked", Recapture.text, _ => true, rows => AnalyzeRows(rows, true));
            menu.AddSeparator("");
            Add("Remove Checked From This Review", RemoveRow.text, _ => true, rows => { Session.RemoveRows(rows); if (!Session.Rows.Contains(_selected)) Select(null); }, removal: true);
            if (CanBatch) menu.AddItem(new GUIContent("Uncheck All"), false, () => { foreach (var row in Session.Rows) row.Checked = false; Repaint(); });
            else menu.AddDisabledItem(new GUIContent("Uncheck All"));
            menu.AddSeparator("");
            var add = new GUIContent($"Add Selected Scene Objects ({Selection.gameObjects.Length})");
            if (CanBatch && Selection.gameObjects.Length > 0) menu.AddItem(add, false, () => Run(AddSelectionAsync));
            else menu.AddDisabledItem(add);
            if (CanBatch && _selected != null) menu.AddItem(new GUIContent("Replace Row With Selected Children"), false, () => Act(ReplaceWithSelectedChildren));
            menu.ShowAsContext();
        }

        private void AnalyzeRows(SceneTaggerRow[] rows, bool recapture = false)
        {
            if (!CanBatch) { Session.ReportError("Finish or cancel Edit View before analyzing checked objects."); return; }
            foreach (var row in rows) if (row.Status == SceneTaggerStatus.Skipped) row.AllowLowInformation = true;
            Run(() => Session.RunAsync(rows, recapture));
        }

        private void RetryRows(SceneTaggerRow[] rows)
        {
            if (!CanBatch) { Session.ReportError("Finish or cancel Edit View before retrying failed objects."); return; }
            // A run has one capture mode: reuse saved images first, then recapture rows without a usable image.
            SceneTaggerRow[] reuse = rows.Where(SceneTaggerReview.HasUsableImage).ToArray(), recapture = rows.Except(reuse).ToArray();
            Run(async () =>
            {
                await Session.RunAsync(reuse, showSummary: recapture.Length == 0);
                // An account-level stop (bad key, plan limit) would fail the recapture the same way.
                if (reuse.Length == 0 || Session.State != SceneTaggerState.Cancelled && string.IsNullOrEmpty(Session.LastError)) await Session.RunAsync(recapture, true, showSummary: true);
            });
        }

        private async System.Threading.Tasks.Task AddSelectionAsync()
        {
            if (!CanBatch) throw new InvalidOperationException("Finish or cancel Edit View before adding objects.");
            Session.Discover(true);
            ConvaiEditorFeedback.Toast(this, $"Added {Session.AddedCount} · Restored {Session.RestoredCount} · Skipped {Session.SkippedCount}." + (Session.AddedRows.Count > 0 ? " Analyzing selected objects…" : ""), 3d);
            await Session.RunAsync(Session.AddedRows.ToArray());
        }

        private void DrawListPane(float width)
        {
            Rect pane = EditorGUILayout.BeginVertical(GUILayout.Width(width), GUILayout.ExpandHeight(true));
            Theme.Fill(pane, Theme.PaneBg);
            SceneTaggerRow[] rows = VisibleRows().ToArray();
            var eligible = rows.Where(SceneTaggerReview.Removable).ToArray();
            // Header checkbox sits on the same x as the row checkboxes (card inset 8 + 7).
            Rect header = GUILayoutUtility.GetRect(0f, 26f, GUILayout.ExpandWidth(true));
            bool all = eligible.Length > 0 && eligible.All(r => r.Checked);
            EditorGUI.showMixedValue = !all && eligible.Any(r => r.Checked);
            using (new EditorGUI.DisabledScope(!CanBatch || eligible.Length == 0))
            {
                EditorGUI.BeginChangeCheck();
                EditorGUI.Toggle(new Rect(header.x + 15f, header.y + 5f, 16f, 16f), CheckAllToggle, all);
                if (EditorGUI.EndChangeCheck()) foreach (var row in eligible) row.Checked = !all;
            }
            EditorGUI.showMixedValue = false;
            int checkedCount = Session.Rows.Count(r => r.Checked);
            GUI.Label(new Rect(header.x + 36f, header.y + 4f, header.width - 44f, 18f),
                $"{rows.Length} of {Session.Rows.Count} objects" + (checkedCount > 0 ? $" · {checkedCount} checked" : ""), Theme.CardTitle);
            _listScroll = EditorGUILayout.BeginScrollView(_listScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUIStyle.none);
            if (rows.Length == 0) Theme.EmptyState(ConvaiEditorGlyphs.Discovery, "No Matching Suggestions", "Your edits and decisions are unchanged.");
            GUILayout.Space(Theme.SpaceXS);
            // Draw only the rows in view: each builds its tooltip and status text, which a long review
            // paid for on every event, mouse moves included. The range uses scroll alone so Layout and
            // Repaint draw the same rows.
            const float slot = RowHeight + 4f;
            Rect list = GUILayoutUtility.GetRect(0f, rows.Length * slot, GUILayout.ExpandWidth(true));
            int first = Mathf.Max(0, Mathf.FloorToInt(_listScroll.y / slot) - 1);
            int last = Mathf.Min(rows.Length, Mathf.CeilToInt((_listScroll.y + position.height) / slot));
            for (int i = first; i < last; i++) DrawRowCard(rows[i], new Rect(list.x, list.y + i * slot, list.width, slot));
            GUILayout.Space(Theme.SpaceS);
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
        }

        private void DrawRowCard(SceneTaggerRow row, Rect slot)
        {
            var card = new Rect(slot.x + 8f, slot.y + 2f, slot.width - 16f, RowHeight);
            bool selected = row == _selected, hover = card.Contains(Event.current.mousePosition), queued = Session.IsQueued(row);
            (Color tint, string label) = StatusOf(row, queued);

            Theme.FillRounded(card, selected ? Theme.CardBgSelected : hover ? Theme.CardBgHover : Theme.CardBg, 6f);
            Theme.StrokeRounded(card, selected ? Theme.Fade(Theme.Accent, 0.85f) : Theme.CardBorder, 6f);

            using (new EditorGUI.DisabledScope(!CanBatch || !SceneTaggerReview.Removable(row)))
                row.Checked = GUI.Toggle(new Rect(card.x + 7f, card.y + ((card.height - 16f) * 0.5f), 16f, 16f), row.Checked, CheckToggle);

            var thumb = new Rect(card.x + 28f, card.y + ((card.height - RowThumb) * 0.5f), RowThumb, RowThumb);
            if (Event.current.type == EventType.Repaint)
            {
                Texture2D texture = row.Evidence?.Png != null ? _evidenceThumbnails.Local(row.Id + ":" + row.ImageRevision, row.Evidence.Png, 64) : null;
                if (texture)
                {
                    GUI.DrawTexture(thumb, texture, ScaleMode.ScaleAndCrop, true, 0f, Color.white, 0f, 5f);
                }
                else
                {
                    Theme.FillRounded(thumb, Theme.Tint(tint), 5f);
                    GUI.Label(thumb, ConvaiEditorGlyphs.Capture, Theme.CenteredMini(tint));
                }
            }

            float textX = thumb.xMax + 8f, textWidth = card.width - (textX - card.x) - 70f;
            ScratchName.text = row.Target ? row.Target.name : "Object missing";
            ScratchName.tooltip = SceneTaggerReview.Tooltip(row, queued);
            ScratchStatus.text = string.IsNullOrEmpty(row.Name) ? "Waiting for suggestion" : row.Name;
            ScratchStatus.tooltip = ScratchName.tooltip;
            Color previous = GUI.color;
            if (!row.Included) GUI.color = Theme.Fade(previous, previous.a * 0.5f);
            GUI.Label(new Rect(textX, card.y + 6f, textWidth, 16f), ScratchName, selected ? Theme.CardNameSelected : Theme.CardName);
            GUI.Label(new Rect(textX, card.y + 24f, textWidth, 14f), ScratchStatus, Theme.CardLine);
            GUI.color = previous;

            ScratchRowState.text = label + (SceneTaggerReview.Complete(row) ? $" · {row.Confidence:P0}" : "");
            ScratchRowState.tooltip = SceneTaggerReview.Recovery(row, queued);
            ScratchNote.tooltip = "Saved refinement note: " + row.Note;
            ScratchTooltip.tooltip = ScratchName.tooltip;
            GUI.Label(new Rect(textX, card.y + 42f, textWidth, 14f), ScratchRowState, Theme.CardLine);
            if (!string.IsNullOrWhiteSpace(row.Note)) Theme.Pill(new Rect(card.xMax - 65f, card.y + 4f, 48f, 18f), ScratchNote, Theme.Accent);
            Theme.StatusDot(new Vector2(card.xMax - 48f, card.y + (card.height * 0.5f)), tint, selected || hover);
            using (new EditorGUI.DisabledScope(!CanBatch || !SceneTaggerReview.Eligible(row)))
                row.Included = GUI.Toggle(new Rect(card.xMax - 30f, card.y + ((card.height - 16f) * 0.5f), 16f, 16f), row.Included, IncludeToggle);

            var hit = new Rect(card.x + 26f, card.y, card.width - 58f, card.height);
            EditorGUIUtility.AddCursorRect(hit, MouseCursor.Link);
            Event current = Event.current;
            if (card.Contains(current.mousePosition) && current.type == EventType.ContextClick)
            { Select(row); ShowRowMenu(() => new[] { row }, true); current.Use(); }
            if (hit.Contains(current.mousePosition) && current.type == EventType.MouseDown && current.button == 0)
            { Select(row); if (current.clickCount == 2) FocusObject(row); current.Use(); }
            GUI.Label(hit, ScratchTooltip);
        }

        private static string RowTitle(SceneTaggerRow row) =>
            row.Name.Length > 0 ? row.Name : row.Target ? row.Target.name : "Deleted object";

        private static (Color tint, string label) StatusOf(SceneTaggerRow row, bool queued)
        {
            string label = SceneTaggerReview.Status(row, queued);
            Color tint = queued ? Theme.StatusIdle : !row.IsCurrent || !string.IsNullOrEmpty(row.Error) ? Theme.StatusWarn : SceneTaggerReview.Complete(row) ? Theme.StatusReady : Theme.StatusIdle;
            return (tint, label);
        }

        private IEnumerable<SceneTaggerRow> VisibleRows()
        {
            // Freeze the order while a run streams results in, so rows do not jump under the cursor.
            if (!Session.Busy || _order == null || _order.Length != Session.Rows.Count) _order = SceneTaggerReview.Sort(Session.Rows).ToArray();
            return _order.Where(r => SceneTaggerReview.Matches(r, _search, r == _selected ? _selectedSearchSnapshot : null) &&
                (_filter == 0 || _filter == 1 && SceneTaggerReview.Ready(r) || _filter == 2 && SceneTaggerReview.Attention(r) || _filter == 3 && r.Status == SceneTaggerStatus.Applied || _filter == 4 && r.Checked));
        }

        private void HandleReviewKeyboard()
        {
            if (Event.current.type != EventType.KeyDown || Event.current.keyCode != KeyCode.Space || EditorGUIUtility.editingTextField || !CanBatch || _selected == null || !SceneTaggerReview.Removable(_selected)) return;
            _selected.Checked = !_selected.Checked; Event.current.Use(); Repaint();
        }

        private static void FocusObject(SceneTaggerRow row)
        {
            if (!row.IsCurrent) return;
            SceneView.lastActiveSceneView?.Frame(row.Bounds, false);
        }

        private void DrawReviewSummary()
        {
            // Sticky strip only when something needs a decision; zero counts would just be disabled noise.
            int attention = Session.Rows.Count(SceneTaggerReview.Attention), skipped = Session.Rows.Count(r => r.Status == SceneTaggerStatus.Skipped);
            if (attention + skipped == 0) return;
            Rect strip = GUILayoutUtility.GetRect(0f, 30f, GUILayout.ExpandWidth(true));
            ScratchAttention.text = SceneTaggerReview.NeedAttention(attention);
            ScratchAttention.tooltip = ScratchSkipped.tooltip = "Open the analysis summary. Review images and unapplied edits are lost on script reload or Play Mode; applied scene data is kept.";
            ScratchSkipped.text = $"{skipped} skipped";
            float x = strip.x + Inset;
            float attentionWidth = Theme.GhostButtonWidth(ScratchAttention), skippedWidth = Theme.GhostButtonWidth(ScratchSkipped);
            using (new EditorGUI.DisabledScope(attention == 0))
                if (Theme.GhostButton(new Rect(x, strip.y + 4f, attentionWidth, 22f), ScratchAttention)) Session.ShowSummary = true;
            x += attentionWidth + 6f;
            using (new EditorGUI.DisabledScope(skipped == 0))
                if (Theme.GhostButton(new Rect(x, strip.y + 4f, skippedWidth, 22f), ScratchSkipped)) Session.ShowSummary = true;
            x += skippedWidth + 12f;
            GUI.Label(new Rect(x, strip.y + 7f, strip.xMax - Inset - x, 16f),
                $"{Session.Rows.Count(SceneTaggerReview.Complete)} complete · {Session.Rows.Count(SceneTaggerReview.NeedsAnalysis)} not analyzed · {Session.Rows.Count(r => r.Included && r.Status != SceneTaggerStatus.Applied)} included", Theme.MicroLabelRight);
        }

        private static readonly GUIContent CompletionHeader = new("Review Summary", "The results of analyzing the selected objects.");

        private void DrawCompletionSummary()
        {
            CompletionHeader.text = SceneTaggerReview.SummaryTitle(Session.State);
            using (ConvaiEditorSections.Fixed(ConvaiEditorGlyphs.Validation, CompletionHeader))
            {
                int ready = Session.Rows.Count(SceneTaggerReview.Complete), attention = Session.Rows.Count(SceneTaggerReview.Attention);
                int skipped = Session.Rows.Count(r => r.Status == SceneTaggerStatus.Skipped), notAnalyzed = Session.Rows.Count(SceneTaggerReview.NeedsAnalysis);
                Theme.Paragraph($"{ready} ready · {SceneTaggerReview.NeedAttention(attention)} · {skipped} skipped" + (notAnalyzed > 0 ? $" · {notAnalyzed} not analyzed" : ""), Theme.CaptionWrapped);
                Theme.Paragraph(ready == 0 ? "No suggestions are ready yet. Retry the failed objects or inspect them to adjust their captures." : "Suggestions are ready for review. Nothing changes in the scene until Apply.", Theme.MutedWrapped);
                SceneTaggerRow[] failed = Session.Rows.Where(SceneTaggerReview.Attention).ToArray();
                SceneTaggerRow[] skippedRows = Session.Rows.Where(r => r.Status == SceneTaggerStatus.Skipped).ToArray();
                if (failed.Length > 0) { GUILayout.Space(Theme.SpaceS); Theme.GroupCaption(ConvaiEditorChips.NeedsAttention.Content); }
                foreach (SceneTaggerRow row in failed) DrawSummaryRow(row, false);
                if (skippedRows.Length > 0) { GUILayout.Space(Theme.SpaceS); Theme.GroupCaption("Skipped Before Analysis"); }
                foreach (SceneTaggerRow row in skippedRows) DrawSummaryRow(row, true);
                GUILayout.Space(Theme.SpaceS);
                using (new EditorGUILayout.HorizontalScope())
                {
                    SceneTaggerRow[] retryable = failed.Where(SceneTaggerReview.Retryable).ToArray();
                    if (retryable.Length > 0)
                    {
                        ScratchRetry.text = $"Retry {retryable.Length} Failed";
                        ScratchRetry.tooltip = !CanBatch ? "Wait for the current operation to finish." : "Analyze failed objects again. Saved images are reused; objects without a usable image are recaptured first.";
                        Rect retryRect = GUILayoutUtility.GetRect(Theme.GhostButtonWidth(ScratchRetry) + 12f, 26f, GUILayout.ExpandWidth(false));
                        using (new EditorGUI.DisabledScope(!CanBatch))
                            if (Theme.PrimaryButton(retryRect, ScratchRetry)) RetryRows(retryable);
                    }
                    GUILayout.FlexibleSpace();
                    if (Theme.GhostButtonInline(ContinueReview)) Session.ShowSummary = false;
                }
            }
        }

        private void DrawSummaryRow(SceneTaggerRow row, bool skipped)
        {
            // Scene object name first: it is how the user finds the object; the AI suggestion is secondary.
            using (new EditorGUILayout.HorizontalScope())
            {
                // MinWidth(0): a long name clips instead of pushing the buttons past the card edge.
                using (new EditorGUILayout.VerticalScope())
                {
                    GUILayout.Label(row.Target ? row.Target.name : "Object missing", Theme.CardName, GUILayout.MinWidth(0f));
                    if (row.Name.Length > 0) GUILayout.Label("Suggestion: " + row.Name, Theme.CardLine, GUILayout.MinWidth(0f));
                }
                if (skipped)
                {
                    using (new EditorGUI.DisabledScope(!CanBatch || !SceneTaggerReview.Eligible(row)))
                        if (Theme.GhostButtonInline(AnalyzeAnyway)) AnalyzeRows(new[] { row });
                    GUILayout.Space(Theme.SpaceS);
                }
                if (Theme.GhostButtonInline(InspectLabel)) Select(row);
            }
            Theme.Paragraph(string.IsNullOrEmpty(row.Error) ? SceneTaggerReview.Recovery(row) : row.Error, Theme.CaptionWrapped);
            GUILayout.Space(Theme.SpaceXS);
        }

        #endregion

        #region Detail pane

        private void DrawDetailPane(float width)
        {
            if (_selected == null || !Session.Rows.Contains(_selected)) { DrawOverviewPane(); return; }
            SceneTaggerRow row = _selected;
            bool queued = Session.IsQueued(row);
            (Color tint, string label) = StatusOf(row, queued);

            Rect header = GUILayoutUtility.GetRect(0f, 30f, GUILayout.ExpandWidth(true));
            ScratchPill.text = label;
            float pillWidth = Theme.PillWidth(ScratchPill, true);
            GUI.Label(new Rect(header.x, header.y, header.width - pillWidth - 8f, 26f), RowTitle(row), Theme.SelectedTitle);
            Theme.Pill(new Rect(header.xMax - pillWidth, header.y + 4f, pillWidth, 20f), ScratchPill, tint, true);
            using (new EditorGUI.DisabledScope(true)) EditorGUILayout.ObjectField(row.Target, typeof(GameObject), true);

            // Rows still in the active run keep their old error and pending state until their turn; hide both.
            bool inRun = queued || SceneTaggerReview.Working(row);
            if (!inRun && !string.IsNullOrEmpty(row.Error)) Theme.WarningBox(ConvaiEditorChips.NeedsAttention.Content.text, row.Error);
            if (!inRun && (row.PendingAnalysis || !string.IsNullOrWhiteSpace(row.Note)))
                Theme.InfoBox("Analysis Pending", "Analyze the new image or resolve the correction notes before Apply.");

            using (new EditorGUI.DisabledScope(!row.IsCurrent))
            {
                int clicked = Theme.GhostButtonRow(SelectHierarchy, FocusLabel);
                if (clicked == 0) { Selection.activeGameObject = row.Target; EditorGUIUtility.PingObject(row.Target); }
                else if (clicked == 1) FocusObject(row);
            }
            int copies = Session.Rows.Count(r => r.ProofGroup == row.ProofGroup && !string.IsNullOrEmpty(row.ProofGroup));
            ScratchScore.text = $"Relevance {row.Significance:P0} · Confidence {SceneTaggerReview.ConfidenceLabel(row)} · {SceneTaggerReview.SourceLabel(row)}" + (copies > 1 ? $" · {copies} verified copies" : "");
            ScratchScore.tooltip = "Why analyzed: " + SceneTaggerReview.Reasons(row);
            GUILayout.Space(Theme.SpaceXS);
            Theme.Paragraph(ScratchScore, Theme.CaptionWrapped);
            GUILayout.Space(Theme.SpaceXS);
            DrawCaptureCard(row, queued, width);
            DrawTextCard(row);
            DrawPositionsCard(row);

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(!CanBatch || !SceneTaggerReview.Removable(row)))
                if (Theme.GhostButtonInline(RemoveRow)) { Session.RemoveRows(new[] { row }); Select(null); }
            }
        }

        /// <summary>Why this row's capture actions are unavailable, or null when they can run.</summary>
        private string CaptureBlockedReason(SceneTaggerRow row) =>
            EditorApplication.isPlayingOrWillChangePlaymode ? "Return to Edit Mode first."
            : !Interactive ? "Wait for the current operation to finish."
            : !row.IsCurrent ? "The object no longer exists in the scene."
            : row.Status == SceneTaggerStatus.Applied ? "Applied objects can't be re-analyzed in this review."
            : SceneTaggerReview.Working(row) ? "This object is being analyzed."
            : null;

        /// <summary>The button content, or a scratch copy whose tooltip explains why it is disabled.</summary>
        private static GUIContent Explained(GUIContent content, string reason)
        {
            if (reason == null) return content;
            ScratchBlocked.text = content.text; ScratchBlocked.tooltip = reason;
            return ScratchBlocked;
        }

        private void DrawCaptureCard(SceneTaggerRow row, bool queued, float paneWidth)
        {
            CaptureHeader.text = _editingView ? "Adjust View" : row.PendingAnalysis ? "Saved View" : "Saved Image";
                CaptureHeader.tooltip = _editingView ? "A local preview of the current unsaved camera adjustment." : row.PendingAnalysis ? "This adjusted view is saved locally but has not been analyzed yet." : "The isolated image used by Convai Vision for this suggestion.";
            using (ConvaiEditorSections.Fixed(ConvaiEditorGlyphs.Capture, CaptureHeader))
            {
                // A narrow pane puts the actions under the image instead of clipping their labels beside it.
                float inner = ConvaiEditorSections.BodyWidth(paneWidth) - ScrollbarWidth;
                bool stacked = inner < ImageSize + Theme.SpaceL + Theme.GhostButtonWidth(Recapture);
                using (stacked ? new EditorGUILayout.VerticalScope() : (GUI.Scope)new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUILayout.VerticalScope(GUILayout.Width(ImageSize)))
                        DrawImage(row, queued);
                    GUILayout.Space(Theme.SpaceL);
                    using (new EditorGUILayout.VerticalScope())
                    {
                        string blocked = CaptureBlockedReason(row);
                        using (new EditorGUI.DisabledScope(blocked != null))
                        {
                            if (_editingView)
                            {
                                Theme.Paragraph("Camera moves make no Vision request.", Theme.CaptionWrapped);
                                bool ready = _preview?.HasRendered == true;
                                UseView.tooltip = ready ? "Save this exact view locally without analyzing it yet. The row is checked for batch analysis." : "Wait for the live preview to become ready.";
                                UseAndAnalyze.tooltip = ready ? "Save this exact view and immediately analyze only this object." : "Wait for the live preview to become ready.";
                                using (new EditorGUI.DisabledScope(!ready))
                                {
                                    if (Theme.PrimaryButtonLayout(UseAndAnalyze, 24f)) Run(() => CommitView(true));
                                    if (Theme.GhostButtonLayout(UseView)) Run(() => CommitView(false), false);
                                }
                                if (Theme.GhostButtonLayout(CancelLabel)) DisposePreview();
                                if (Theme.GhostButtonLayout(ResetView)) Act(() => StartEditingView(row));
                            }
                            else
                            {
                                Theme.Paragraph(row.Evidence == null ? "No saved image yet." : $"Saved {row.Evidence.Png.Length / 1024} KB image · {SceneTaggerReview.SourceLabel(row)}", Theme.CaptionWrapped);
                                string noImage = SceneTaggerReview.HasUsableImage(row) ? null : "No usable image is saved. Use Auto Recapture & Analyze.";
                                using (new EditorGUI.DisabledScope(noImage != null))
                                    if (Theme.PrimaryButtonLayout(Explained(string.IsNullOrWhiteSpace(row.Note) ? AnalyzeSaved : AnalyzeWithNote, blocked ?? noImage), 24f)) AnalyzeRows(new[] { row });
                                if (Theme.GhostButtonLayout(Explained(Recapture, blocked))) { DisposePreview(); Run(() => Session.RunAsync(new[] { row }, true)); }
                                if (Theme.GhostButtonLayout(Explained(EditView, blocked))) Act(() => StartEditingView(row));
                            }
                        }
                        if (!_editingView)
                        {
                            if (row.Evidence?.Png != null && Theme.GhostButtonLayout(FullSize)) SceneTaggerImageWindow.Show(row.Evidence.Png);
                            if (row.RejectedEvidence != null && Theme.GhostButtonLayout(FailedRetake)) SceneTaggerImageWindow.Show(row.RejectedEvidence.Png);
                        }
                    }
                }
                // The placeholder already explains a missing image; only caption a real image or the live preview.
                if (_editingView || row.Evidence?.Png != null)
                    Theme.Paragraph(SceneTaggerReview.EvidenceCaption(row, _editingView, queued), Theme.CaptionWrapped);
            }
        }

        private void StartEditingView(SceneTaggerRow row)
        {
            DisposePreview();
            _preview = new SceneTaggerCaptureService(row, (Session.RunSettings ?? Session.Settings).EvidenceSize);
            _editingView = true;
        }

        private void DrawTextCard(SceneTaggerRow row)
        {
            // A card sizes its label column from the whole window (up to 300 px), which left the fields of a
            // narrow detail pane a sliver. "Name" and "Description" need far less. 0 restores Unity's automatic width.
            EditorGUIUtility.labelWidth = 96f;
            try { DrawTextCardBody(row); }
            finally { EditorGUIUtility.labelWidth = 0f; }
        }

        private void DrawTextCardBody(SceneTaggerRow row)
        {
            TextHeader.text = row.PendingAnalysis ? "Previous Suggestion" : "Editable Suggestion";
            using (ConvaiEditorSections.Fixed(ConvaiEditorGlyphs.Content, TextHeader))
            {
                using (new EditorGUI.DisabledScope(!CanBatch || !SceneTaggerReview.Eligible(row) || row.PendingAnalysis))
                {
                    EditorGUI.BeginChangeCheck();
                    // Labelled like Description so both fields share one label column.
                    Rect nameRow = EditorGUILayout.GetControlRect(false, 22f);
                    Rect nameField = EditorGUI.PrefixLabel(nameRow, NameLabel);
                    string name = Theme.PlaceholderTextField(new Rect(nameField.x, nameField.y, nameField.width - 60f, 22f), row.Name, NamePlaceholder, "Convai.SceneTagger.Name");
                    DrawCounter(new Rect(nameRow.xMax - 56f, nameRow.y + 3f, 56f, 16f), row.Name.Length, ConvaiWorldObject.MaxNameLength);
                    GUILayout.Space(Theme.SpaceS);
                    string description = Theme.ProseField(DescriptionLabel, row.Description, "Convai.SceneTagger.Description");
                    Rect counterRow = GUILayoutUtility.GetRect(0f, 14f, GUILayout.ExpandWidth(true));
                    DrawCounter(counterRow, row.Description.Length, ConvaiWorldObject.MaxDescriptionLength);
                    if (EditorGUI.EndChangeCheck())
                    {
                        row.Name = SceneTaggerText.Limit(name, ConvaiWorldObject.MaxNameLength);
                        row.Description = SceneTaggerText.Limit(description, ConvaiWorldObject.MaxDescriptionLength);
                        row.EditRevision++;
                    }
                }
                GUILayout.Space(Theme.SpaceM);
                Theme.GroupCaption(RefineSuggestion);
                using (new EditorGUI.DisabledScope(!CanBatch || !SceneTaggerReview.Eligible(row)))
                {
                    EditorGUI.BeginChangeCheck();
                    string note = Theme.ProseField(GUIContent.none, row.Note, "Convai.SceneTagger.Note", NotesPlaceholder, 64f);
                    if (EditorGUI.EndChangeCheck()) { row.Note = SceneTaggerText.Limit(note, SceneTaggerText.NoteLimit); row.NoteRevision++; }
                    DrawCounter(GUILayoutUtility.GetRect(0f, 16f, GUILayout.ExpandWidth(true)), row.Note.Length, SceneTaggerText.NoteLimit);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        string noteBlocked = string.IsNullOrWhiteSpace(row.Note) ? "Write a correction note first."
                            : !SceneTaggerReview.HasUsableImage(row) ? "No usable image is saved. Use Auto Recapture & Analyze." : null;
                        using (new EditorGUI.DisabledScope(noteBlocked != null))
                            if (Theme.GhostButtonInline(Explained(AnalyzeWithNote, noteBlocked))) AnalyzeRows(new[] { row });
                        GUILayout.Space(Theme.SpaceS);
                        if (!string.IsNullOrEmpty(row.Note) && Theme.GhostButtonInline(ClearNote))
                        {
                            GUI.FocusControl(null);
                            EditorGUIUtility.editingTextField = false;
                            row.Note = "";
                            row.NoteRevision++;
                        }
                    }
                }
                Theme.Paragraph(!string.IsNullOrEmpty(row.Note) && !string.IsNullOrEmpty(row.Error) ? "The note was not applied. Edit it or try Analyze With Note again." : !string.IsNullOrEmpty(row.Note) && row.Included ? "Analyze this note to replace the included suggestion, or clear it to keep the current text." : "Uses the saved image. The note clears after a successful update.", Theme.CaptionWrapped);
            }
        }

        private void DrawPositionsCard(SceneTaggerRow row)
        {
            ConvaiAutoTagOwnership ownership = row.Target ? row.Target.GetComponent<ConvaiAutoTagOwnership>() : null;
            if (!ownership) return;
            using (ConvaiEditorSections.Fixed(ConvaiEditorGlyphs.Placement, PositionsHeader))
            using (new EditorGUI.DisabledScope(!Interactive))
            {

                bool hasPoints = row.Target.GetComponent<ConvaiObjectMovementPoints>()?.Points.Count > 0;
                int clicked = Theme.GhostButtonRow(hasPoints ? RegeneratePositions : GeneratePositions, ClearPositions);
                if (clicked == 0) Act(() => SceneTaggerMovementGenerator.Generate(row.Target, hasPoints));
                else if (clicked == 1) Act(() => SceneTaggerMovementGenerator.Clear(ownership));
            }
        }

        private static void DrawCounter(Rect rect, int length, int limit)
        {
            ScratchCounter.text = $"{length} / {limit}";
            GUI.Label(rect, ScratchCounter, Theme.MicroLabelRightTinted(length > limit ? Theme.StatusError : Theme.TextMuted));
        }

        private void DrawOverviewPane()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Theme.StatTile(ObjectsTile, Session.Rows.Count.ToString());
                Theme.StatTile(ReadyTile, Session.Rows.Count(SceneTaggerReview.Ready).ToString(), Theme.StatusReady);
                Theme.StatTile(AttentionTile, Session.Rows.Count(SceneTaggerReview.Attention).ToString(), Theme.StatusWarn);
                Theme.StatTile(AppliedTile, Session.Rows.Count(r => r.Status == SceneTaggerStatus.Applied).ToString(), Theme.AccentBright);
            }
            GUILayout.Space(Theme.SpaceL);
            // Only offer a resume when there is something to resume and no run already doing it.
            int pending = Session.Busy ? 0 : Session.Rows.Count(SceneTaggerReview.NeedsIncludedAnalysis);
            if (pending > 0)
            {
                ScratchPrimary.text = $"Analyze {pending} Pending Included {(pending == 1 ? "Object" : "Objects")}";
                ScratchPrimary.tooltip = "Resume included objects that still need analysis, capturing only when no image is saved.";
                using (new EditorGUI.DisabledScope(!Interactive))
                    if (Theme.PrimaryButtonLayout(ScratchPrimary))
                        Run(() => Session.RunAsync(Session.Rows.Where(SceneTaggerReview.NeedsIncludedAnalysis)));
            }
            Theme.EmptyState(ConvaiEditorGlyphs.Visibility, "Select An Object", "Pick an object on the left to review its capture and proposed text.");
        }

        #endregion

        #region Capture image and orbit input

        private void DrawImage(SceneTaggerRow row, bool queued)
        {
            if (row.Evidence?.Png != _imageBytes)
            {
                if (_image) DestroyImmediate(_image);
                _imageBytes = row.Evidence?.Png;
                _image = _imageBytes == null ? null : new Texture2D(2, 2);
                if (_image) _image.LoadImage(_imageBytes);
            }
            Texture texture = _editingView ? _preview?.Preview : _image;
            if (!texture)
            {
                Rect empty = GUILayoutUtility.GetRect(ImageSize, ImageSize, GUILayout.Width(ImageSize), GUILayout.Height(ImageSize));
                Theme.FillRounded(empty, Theme.InnerBg, 6f);
                GUI.Label(new Rect(empty.x + 16f, empty.center.y - 45f, empty.width - 32f, 100f), SceneTaggerReview.EvidencePlaceholder(row, queued), Theme.MutedWrapped);
                return;
            }
            Rect rect = GUILayoutUtility.GetRect(ImageSize, ImageSize, GUILayout.Width(ImageSize), GUILayout.Height(ImageSize));
            Theme.FillRounded(rect, Theme.InnerBg, 6f);
            GUI.DrawTexture(rect, texture, ScaleMode.ScaleToFit, true, 0f, Color.white, 0f, 6f);
            if (!_editingView) return;
            GUILayout.Label(OrbitHint, Theme.CenteredMini(Theme.TextMuted));
            Event current = Event.current;
            int orbitControl = GUIUtility.GetControlID(FocusType.Passive, rect);
            if (_committing) return;
            if (current.type == EventType.MouseDown && current.button == 0 && rect.Contains(current.mousePosition))
            {
                GUIUtility.hotControl = orbitControl;
                current.Use();
            }
            if (current.type == EventType.MouseDrag && GUIUtility.hotControl == orbitControl)
            {
                if (current.shift) _preview.Pan = Vector2.ClampMagnitude(_preview.Pan + new Vector2(-current.delta.x, current.delta.y) * .003f, 1f);
                else _preview.LocalDirection = OrbitDirection(_preview.LocalDirection, current.delta);
                current.Use(); Repaint();
            }
            if (current.type == EventType.MouseUp && GUIUtility.hotControl == orbitControl)
            { GUIUtility.hotControl = 0; current.Use(); }
            if (current.type == EventType.ScrollWheel && rect.Contains(current.mousePosition))
            { _preview.DistanceScale = Mathf.Clamp(_preview.DistanceScale * Mathf.Exp(current.delta.y * .03f), .3f, 5); current.Use(); Repaint(); }
        }

        internal static Vector3 OrbitDirection(Vector3 direction, Vector2 delta)
        {
            Vector3 right = Vector3.Cross(Vector3.up, direction);
            // Core can choose a straight top/bottom view, where the usual pitch axis is zero.
            if (right.sqrMagnitude < .0001f) right = Vector3.right;
            return (Quaternion.AngleAxis(delta.x * .5f, Vector3.up) *
                Quaternion.AngleAxis(delta.y * .5f, right.normalized) * direction).normalized;
        }

        #endregion
    }
}
