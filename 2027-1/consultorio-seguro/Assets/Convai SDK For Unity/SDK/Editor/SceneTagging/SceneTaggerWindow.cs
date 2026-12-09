using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.CharacterApi;
using Convai.CharacterApi.Contracts.Model;
using Convai.Editor.ConfigurationWindow;
using Convai.Editor.UI;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.SceneTagging
{
    /// <summary>The Scene Auto Tagger's two modes, in mode-bar order.</summary>
    internal enum SceneTaggerMode { Setup, Review }

    /// <summary>
    ///     Scene Auto Tagger window: the Setup/Review mode bar, the status row, the docked footer and
    ///     the shared session plumbing, inside the Convai window frame. Setup and Review drawing live
    ///     in the sibling partial files.
    /// </summary>
    internal sealed partial class SceneTaggerWindow : ConvaiModeEditorWindow<SceneTaggerMode>
    {
        private const float Inset = Theme.SpaceXL, CardGap = Theme.SpaceM;

        private static readonly GUIContent HeroSubtitleContent = new("Turn scene objects into reviewed Convai world objects");
        private static readonly GUIContent[] Tabs =
        {
            new("Setup", "Choose the character, guidance, scope and quality."),
            new("Review", "Inspect captures, correct the text, then apply.")
        };
        private const string AnalysisLibraryUnavailable = "The analysis library could not be loaded. See the message below.";
        // Kit status words and tints; the cause goes in the tooltip and in the status line under the hero.
        private static readonly ConvaiEditorChip ChipReady = new(ConvaiEditorChips.Ready.Content.text, "Captures go to Convai Vision for analysis.", () => ConvaiEditorChips.Ready.Tint);
        private static readonly ConvaiEditorChip ChipCredentials = new(ConvaiEditorChips.NotSetUp.Content.text, AddApiKey, () => ConvaiEditorChips.NotSetUp.Tint);
        private static readonly ConvaiEditorChip ChipCoreUnavailable = new(ConvaiEditorChips.ActionNeeded.Content.text, AnalysisLibraryUnavailable, () => ConvaiEditorChips.ActionNeeded.Tint);
        private static readonly GUIContent RecheckLabel = new("Recheck", "Check the API key and the analysis library again.");
        private static readonly GUIContent BusyPill = new(), ScratchFooterCounter = new(), ScratchElapsed = new();
        private static readonly GUIContent SettingsLabel = new("Settings", "Fine-tune exploration, review automation, and applied scene objects.");
        private const string ConsentKey = "Convai.SceneTagger.Consent.scene-auto-tagger-convai-vision-v3";
        private static readonly GUIContent CancelLabel = new("Cancel");
        private static readonly GUIContent ClearSearch = new(ConvaiEditorGlyphs.Affordance.Remove, "Clear search");
        private const string ConsentDeclined = "Analysis needs your permission to upload captures.";
        private const string SceneChangedNotice = "The active scene changed, so the review was cleared.";

        private SceneTaggerSession Session => SceneTaggerSession.Current;
        private SceneTaggerRow _selected;
        private SceneTaggerCaptureService _preview;
        private Texture2D _image;
        private byte[] _imageBytes;
        private Vector2 _scroll;
        private string _search = "", _error = "", _catalogError = "";
        private bool _editingView, _committing, _releaseTextFocus;
        private string _nativeError = "", _emptyDiscovery = "";
        private int _filter;
        private SceneTaggerCharacterCatalog _catalog;
        // Avatars and evidence thumbnails get separate caches so a long review never evicts the avatars.
        private SceneTaggerThumbnailCache _thumbnails, _evidenceThumbnails;
        private double _analysisStarted = -1;
        private CancellationTokenSource _lifetime;
        private IConvaiApiTransport _downloadTransport;
        private bool Interactive => !Session.Busy && !_committing && !EditorApplication.isPlayingOrWillChangePlaymode;

        [MenuItem(ConvaiEditorMenu.SceneAutoTagger, false, ConvaiEditorMenu.SceneAutoTaggerPriority)]
        internal static void Open() => GetConvaiWindow<SceneTaggerWindow>().Show();

        protected override string WindowTitle => "Scene Auto Tagger";
        protected override GUIContent HeroSubtitle => HeroSubtitleContent;
        protected override GUIContent HeroChip => CurrentChip.Content;
        protected override Color HeroChipTint => CurrentChip.Tint;
        // Setup stacks its cards and Review stacks the capture card below ~830 px, so the window can dock small.
        protected override Vector2 WindowMinSize => new(720f, 520f);
        protected override bool UsesPaddedScrollBody => false;
        protected override bool HasFooter => true;
        // Room for a status line, a second line under it, and a full-size primary button.
        protected override float FooterHeight => 64f;
        // A large sheet can take a minute with nothing completing; the ticking elapsed time shows it is alive.
        protected override bool IsLiveContent => _drafting || _analysisStarted >= 0;
        protected override string StateOwner => "SceneTagger";
        protected override SceneTaggerMode DefaultMode => SceneTaggerMode.Review;
        protected override GUIContent[] ModeTabs => Tabs;

        // Review needs rows: without them the window opens in Setup whatever the session stored.
        protected override SceneTaggerMode RestoreMode(SceneTaggerMode stored) =>
            Session.Rows.Count == 0 || stored == SceneTaggerMode.Setup ? SceneTaggerMode.Setup : SceneTaggerMode.Review;

        private ConvaiEditorChip CurrentChip =>
            !HasCredentials ? ChipCredentials : string.IsNullOrEmpty(_nativeError) ? ChipReady : ChipCoreUnavailable;

        protected override void OnEnable()
        {
            base.OnEnable();
            _split = ConvaiEditorUiState.GetFloat(StateOwner, "Split", .36f, ConvaiEditorUiScope.Project);
            _lifetime = new CancellationTokenSource();
            _thumbnails = new SceneTaggerThumbnailCache(DownloadAsync, diskDirectory: "Library/ConvaiSceneTagger/Avatars");
            _evidenceThumbnails = new SceneTaggerThumbnailCache(null, 64);
            _thumbnails.Changed += Repaint;
            Session.Changed += OnSessionChanged;
            if (Session.Rows.Count == 0)
            {
                string settings = ConvaiEditorUiState.GetString(StateOwner, "Settings", string.Empty, ConvaiEditorUiScope.Project);
                if (settings.Length > 0)
                    Session.Settings = JsonUtility.FromJson<SceneTaggerSettings>(settings) ?? new SceneTaggerSettings();
            }
            EditorApplication.update += UpdatePreview;
            Selection.selectionChanged += ClearEmptyDiscovery;
            EditorSceneManager.activeSceneChangedInEditMode += OnActiveSceneChanged;
            RecheckReadiness();
            // A list saved by an earlier window or session is shown as is; Refresh asks the account again.
            if (HasCredentials && !Catalog.Loaded) Run(LoadCharactersAsync, false);
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            ConvaiEditorUiState.SetString(StateOwner, "Settings", JsonUtility.ToJson(Session.Settings), ConvaiEditorUiScope.Project);
            Session.Changed -= OnSessionChanged;
            EditorApplication.update -= UpdatePreview;
            Selection.selectionChanged -= ClearEmptyDiscovery;
            EditorSceneManager.activeSceneChangedInEditMode -= OnActiveSceneChanged;
            _thumbnails.Changed -= Repaint;
            _thumbnails.Dispose();
            _evidenceThumbnails.Dispose();
            _lifetime.Cancel();
            _downloadTransport?.Dispose();
            _downloadTransport = null;
            DisposePreview();
            if (_image) DestroyImmediate(_image);
        }

        protected override void RefreshIfDue()
        {
            if (_releaseTextFocus)
            {
                GUI.FocusControl(null);
                EditorGUIUtility.editingTextField = false;
                _releaseTextFocus = false;
            }
            ChipReady.Content.tooltip = "Analysis policy: Convai Vision – " + Session.Settings.Quality + " image detail";
        }

        protected override void DrawBody()
        {
            bool coreAvailable = string.IsNullOrEmpty(_nativeError);
            using (new EditorGUI.DisabledScope(!Interactive || _editingView))
                DrawModeBar();
            // One 30 px row: caption and Settings share a centre line instead of stacking unevenly.
            Rect statusRow = GUILayoutUtility.GetRect(0f, 30f, GUILayout.ExpandWidth(true));
            float settingsWidth = Theme.GhostButtonWidth(SettingsLabel);
            var settingsRect = new Rect(statusRow.xMax - Inset - settingsWidth, statusRow.y + 4f, settingsWidth, 22f);
            GUI.Label(new Rect(statusRow.x + Inset, statusRow.y + 7f, settingsRect.x - statusRow.x - Inset * 2f, 16f), AgentStatus, Theme.CardLine);
            using (new EditorGUI.DisabledScope(!Interactive || _editingView))
                if (Theme.GhostButton(settingsRect, SettingsLabel)) PopupWindow.Show(settingsRect, new SettingsPopup(this));
            string error = string.IsNullOrEmpty(_error) ? Session.LastError : _error;
            string reloadWarning = SessionState.GetString("Convai.SceneTagger.ReloadWarning", "");
            // Missing credentials are explained by the status line and the Setup empty state, not a third box.
            if (!string.IsNullOrEmpty(error) || !coreAvailable || !string.IsNullOrEmpty(reloadWarning))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(Inset);
                    using (new EditorGUILayout.VerticalScope())
                    {
                        if (!string.IsNullOrEmpty(error)) Theme.ErrorBox("Something Went Wrong", error);
                        if (!coreAvailable) Theme.WarningBox("Scene Analysis Is Unavailable", _nativeError, RecheckLabel.text, RecheckReadiness);
                        if (!string.IsNullOrEmpty(reloadWarning))
                            Theme.WarningBox("Previous Review Cleared", reloadWarning, "Dismiss", () => SessionState.EraseString("Convai.SceneTagger.ReloadWarning"));
                    }
                    GUILayout.Space(Inset);
                }
            }
            if (Mode == SceneTaggerMode.Review && Session.Rows.Count > 0) DrawReviewSummary();
            // Setup scrolls as one page; Review panes scroll on their own so a lower row's detail stays on screen.
            bool setup = Mode == SceneTaggerMode.Setup;
            float contentWidth = position.width - (Inset * 2f) - (setup ? 14f : 0f);
            if (setup) _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
            using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandHeight(!setup)))
            {
                GUILayout.Space(Inset);
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(contentWidth), GUILayout.ExpandHeight(!setup)))
                {
                    GUILayout.Space(Theme.SpaceM);
                    if (setup) DrawSetup(contentWidth); else DrawReview(contentWidth);
                    GUILayout.Space(setup ? Theme.SpaceL : Theme.SpaceM);
                }
            }
            if (setup) EditorGUILayout.EndScrollView();
        }

        /// <summary>
        ///     Review needs rows, and leaving a review discards it, so that asks first. Nothing changes
        ///     mode while a run or an edit is under way.
        /// </summary>
        protected override bool CanChangeMode(SceneTaggerMode mode)
        {
            if (mode == Mode) return false;
            if (Session.Busy || _committing || _editingView) return false;
            if (mode == SceneTaggerMode.Review && Session.Rows.Count == 0) return false;
            return mode != SceneTaggerMode.Setup || Session.Rows.Count == 0 ||
                   ConvaiEditorFeedback.Confirm("Return To Setup?", "The current review, edits, decisions, and checked rows will be discarded. Applied Convai objects stay in the scene.", "Return To Setup");
        }

        /// <summary>Back in Setup the review is discarded; any change drops text focus.</summary>
        protected override void OnModeChanged(SceneTaggerMode mode)
        {
            if (mode == SceneTaggerMode.Setup && Session.Rows.Count > 0)
            {
                Session.Clear(); Select(null);
            }
            _releaseTextFocus = true;
        }

        /// <summary>
        ///     The footer: while a run is busy, its state, progress, counter and Cancel over a progress
        ///     track; otherwise the mode's status lines and its primary action.
        /// </summary>
        protected override void DrawFooter(Rect bar)
        {
            float x = bar.x + Inset;
            if (Session.Busy)
            {
                BusyPill.text = Session.StateName;
                float pillWidth = Theme.PillWidth(BusyPill, true);
                Theme.Pill(new Rect(x, bar.y + 10f, pillWidth, 20f), BusyPill, Theme.Accent, true);
                // Progress text ends where the right-aligned "N of M complete" counter begins.
                float textX = x + pillWidth + 10f, textWidth = bar.xMax - 258f - textX;
                GUI.Label(new Rect(textX, bar.y + 8f, textWidth, 24f), Session.Progress, Theme.MutedWrapped);
                // A large sheet can take a minute with nothing completing; a ticking wait shows it is alive.
                if (_analysisStarted >= 0 && !_drafting)
                {
                    ScratchElapsed.text = $"{(int)(EditorApplication.timeSinceStartup - _analysisStarted)}s elapsed";
                    GUI.Label(new Rect(textX, bar.y + 31f, textWidth, 16f), ScratchElapsed, Theme.CardLine);
                }
                ScratchFooterCounter.text = $"{Session.Completed} of {Session.Total} complete";
                GUI.Label(new Rect(bar.xMax - 250f, bar.y + 10f, 155f, 20f), ScratchFooterCounter, Theme.MicroLabelRight);
                float cancelWidth = Theme.GhostButtonWidth(CancelLabel);
                if (Theme.GhostButton(new Rect(bar.xMax - Inset - cancelWidth, bar.y + 9f, cancelWidth, 22f), CancelLabel)) Session.Cancel();
                Rect track = new Rect(x, bar.yMax - 14f, bar.width - Inset * 2f, 3f);
                EditorGUI.DrawRect(track, Theme.Divider);
                track.width *= Session.Total > 0 ? Mathf.Clamp01((float)Session.Completed / Session.Total) : 0;
                EditorGUI.DrawRect(track, Theme.Accent);
                return;
            }
            if (Mode == SceneTaggerMode.Setup) DrawSetupFooter(bar); else DrawReviewFooter(bar);
        }

        private static bool HasCredentials => !string.IsNullOrWhiteSpace(ConvaiSettings.Instance?.ApiKey);
        private static void OpenSettings() => ConvaiConfigurationWindowEditor.OpenSettingsWindow();
        private const string AddApiKey = "Add your API key in " + ConvaiEditorMenu.SettingsPage + ".";
        private string AgentStatus => !HasCredentials ? AddApiKey
            : _drafting ? $"Drafting scene context with {Session.Settings.CharacterName}…"
            : Session.Busy ? $"Analyzing {Session.Total} {(Session.Total == 1 ? "object" : "objects")} with {(Session.RunSettings ?? Session.Settings).CharacterName}…"
            : string.IsNullOrEmpty(Session.Settings.CharacterId) ? "Choose a Convai character for this tagging run."
            : !string.IsNullOrEmpty(_nativeError) ? AnalysisLibraryUnavailable
            : $"{Session.Settings.CharacterName} is ready for scene analysis.";
        private void OnSessionChanged()
        {
            // Time the Vision wait from the moment analysis starts; the frame's live repaint keeps the footer ticking.
            if (!Session.Busy || Session.State != SceneTaggerState.Analyzing) _analysisStarted = -1;
            else if (_analysisStarted < 0) _analysisStarted = EditorApplication.timeSinceStartup;
            Repaint();
        }
        private void OnActiveSceneChanged(Scene previous, Scene next)
        {
            // The session clears its review on this event; return to Setup instead of an empty Review.
            if (Mode != SceneTaggerMode.Review) return;
            Select(null); DisposePreview();
            SetMode(SceneTaggerMode.Setup);
            ConvaiEditorFeedback.Toast(this, SceneChangedNotice);
        }
        private void RecheckReadiness()
        {
            try { _ = SceneTaggerCoreAdapter.Instance; _nativeError = ""; }
            catch (Exception exception) { _nativeError = exception.Message; }
            Repaint();
        }

        private string ExploreDisabledReason()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return "Return to Edit Mode before exploring.";
            if (!Interactive) return "Cancel or wait for the current operation to finish.";
            if (_editingView) return "Finish or cancel Edit View before exploring.";
            if (!HasCredentials) return AddApiKey;
            if (string.IsNullOrWhiteSpace(Session.Settings.CharacterId)) return "Choose a Convai character for this tagging run.";
            if (!string.IsNullOrEmpty(_nativeError)) return _nativeError;
            if (PrefabStageUtility.GetCurrentPrefabStage() != null || !SceneManager.GetActiveScene().isLoaded)
                return "Open an editable scene first.";
            if (Session.Settings.SelectedOnly && Selection.gameObjects.Length == 0) return "Select one or more objects, or switch to Current Scene.";
            return null;
        }

        private async Task ExploreAsync()
        {
            if (ExploreDisabledReason() is string reason) throw new InvalidOperationException(reason);
            if (Session.Rows.Count > 0 && !ConvaiEditorFeedback.Confirm("Replace Current Review?", "The current review, edits, decisions, and checked rows will be replaced. Applied Convai objects stay in the scene.", "Replace")) return;
            DisposePreview(); _selected = null; _emptyDiscovery = "";
            Session.Discover();
            _order = null;
            if (Session.Rows.Count == 0)
            {
                _emptyDiscovery = Session.Settings.SelectedOnly ? "No selected objects could be scanned" : "No eligible objects found";
                return;
            }
            if (CanChangeMode(SceneTaggerMode.Review)) SetMode(SceneTaggerMode.Review);
            await Session.RunAsync(Session.Rows.ToArray(), showSummary: true);
        }

        #region Character catalog and downloads

        private SceneTaggerCharacterCatalog Catalog => _catalog ??= new SceneTaggerCharacterCatalog(
            ListCharactersAsync, "Library/ConvaiSceneTagger/characters.json", AccountKey());

        // A hash of the credentials and endpoint: switching accounts never shows the previous account's list,
        // and the key itself is not written to disk.
        private static string AccountKey()
        {
            var settings = ConvaiSettings.Instance;
            return settings == null ? "" : Hash128.Compute($"{settings.ApiKey}|{settings.ApiEnvironment}|{settings.CharacterApiBaseUrlOverride}").ToString();
        }

        private static Task<PageCharacterListItem> ListCharactersAsync(int limit, int offset, CancellationToken token)
        {
            var settings = ConvaiSettings.Instance;
            if (string.IsNullOrWhiteSpace(settings?.ApiKey))
                throw new InvalidOperationException("Configure credentials in " + ConvaiEditorMenu.SettingsPage + " first.");
            return ListWithClientAsync(ConvaiRestOptionsFactory.CreateCharacterApiOptions(settings), limit, offset, token);
        }

        private static async Task<PageCharacterListItem> ListWithClientAsync(ConvaiCharacterApiOptions options, int limit, int offset, CancellationToken token)
        {
            using var client = new ConvaiCharacterApiClient(options);
            return await client.Characters.ListAsync(limit, offset, token);
        }

        private Task<byte[]> DownloadAsync(string url, CancellationToken token)
        {
            _downloadTransport ??= ConvaiApiTransportFactory.Create();
            return _downloadTransport.DownloadBytesAsync(new Uri(url), token);
        }

        private Task LoadCharactersAsync() => LoadCatalogAsync(Catalog.LoadMoreAsync);
        private Task RefreshCharactersAsync() => LoadCatalogAsync(Catalog.RefreshAsync);

        private async Task LoadCatalogAsync(Func<CancellationToken, Task> load)
        {
            _catalogError = "";
            try { await load(_lifetime.Token); }
            catch (OperationCanceledException) { }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                _catalogError = "Could not load account characters. Check the configured credentials and character API endpoint.";
            }
            finally { if (this) Repaint(); }
        }

        #endregion

        #region Shared session operations

        private void ReplaceWithSelectedChildren()
        {
            var parent = _selected?.Target;
            GameObject[] children = Selection.gameObjects;
            if (!parent || children.Length == 0 || children.Any(child => child == parent || !child.transform.IsChildOf(parent.transform)))
                throw new InvalidOperationException("Select one or more children of the review object in the Hierarchy first.");
            var settings = Session.Settings.Copy();
            settings.SelectedOnly = true;
            var replacements = SceneTaggerDiscovery.Discover(settings);
            if (replacements.Count == 0) throw new InvalidOperationException("The selected children have no supported capture geometry.");
            SceneTaggerRow previous = _selected;
            DisposePreview();
            Session.Rows.Remove(previous);
            foreach (var row in replacements) if (!Session.Rows.Any(existing => existing.Target == row.Target)) Session.Rows.Add(row);
            Select(null);
        }

        private async Task CommitView(bool analyze)
        {
            _committing = true;
            SceneTaggerRow row = _selected;
            try
            {
                if (!SceneTaggerDiscovery.Validate(row)) throw new InvalidOperationException("Object geometry changed. Add the object again before saving this view.");
                SceneTaggerEvidence evidence = await _preview.CommitAsync(_lifetime.Token);
                _lifetime.Token.ThrowIfCancellationRequested();
                Session.ReplaceEvidence(row, evidence);
                row.Checked = true;
                row.Source = SceneTaggerSource.AdjustedView;
                DisposePreview();
                if (analyze) await Session.RunAsync(new[] { row });
            }
            finally { _committing = false; }
        }

        private void UpdatePreview()
        {
            if (!_editingView || _preview == null || _committing) return;
            if (_selected == null || !_selected.IsCurrent || !Session.Rows.Contains(_selected) || _selected.Target.transform.localToWorldMatrix != _selected.WorldMatrix || _selected.Renderers.Any(r => !r)) { DisposePreview(); _error = "Edit View stopped because the object or scene changed."; return; }
            // An idle preview re-rendered and repainted the whole window every editor tick.
            if (!_preview.NeedsRender) return;
            Act(_preview.Render);
            Repaint();
        }

        private void ClearEmptyDiscovery() { _emptyDiscovery = ""; Session.DiscoveryReport = null; Repaint(); }

        private string _selectedSearchSnapshot;

        private void Select(SceneTaggerRow row)
        {
            // Picking a row means the completion summary has been read; it shares the detail pane.
            if (row != null) Session.ShowSummary = false;
            if (row == _selected) return;
            _releaseTextFocus = true; _detailScroll = Vector2.zero;
            DisposePreview(); _selected = row; _selectedSearchSnapshot = row == null ? null : SceneTaggerReview.SearchText(row); _error = ""; Session.ReportError("");
        }
        private void DisposePreview() { _editingView = false; _preview?.Dispose(); _preview = null; }
        private void Act(Action action) { try { _error = ""; action(); } catch (Exception exception) { _error = exception.Message; } }

        private bool _consentPending;
        private async void Run(Func<Task> action, bool uploads = true)
        {
            // Release IMGUI's text buffer before analysis can replace a suggestion or clear its note.
            if (uploads) _releaseTextFocus = true;
            if (uploads && !EditorPrefs.GetBool(ConsentKey, false))
            {
                // Callers sit inside IMGUI layout scopes; a modal dialog there breaks the layout, so ask afterwards.
                // One question at a time: a double click must not queue a second dialog or run.
                if (_consentPending) return;
                _consentPending = true;
                EditorApplication.delayCall += () =>
                {
                    _consentPending = false;
                    if (!this) return;
                    if (!ConvaiEditorFeedback.Confirm("Allow AI Scene Analysis?", "The Auto Tagger sends captured images and optional guidance to the Convai character you select for this run.", "Accept", "Decline"))
                    { ConvaiEditorFeedback.Toast(this, ConsentDeclined); return; }
                    EditorPrefs.SetBool(ConsentKey, true);
                    Run(action);
                };
                return;
            }
            try { _error = ""; Session.ReportError(""); await action(); }
            catch (OperationCanceledException) { }
            catch (Exception exception) { _error = exception.Message; }
            if (this) Repaint();
        }

        #endregion
    }

    /// <summary>A saved image at full size: a frame with no hero, sized to the image.</summary>
    internal sealed class SceneTaggerImageWindow : ConvaiEditorWindow
    {
        private Texture2D _image;

        protected override string WindowTitle => "Saved Image";
        protected override bool HasHero => false;
        protected override bool UsesPaddedScrollBody => false;
        // Unity's own default: the window takes the image's size, which can be small.
        protected override Vector2 WindowMinSize => new(100f, 100f);

        internal static void Show(byte[] png)
        {
            // One reusable utility window, centred on the editor and never larger than 80% of it.
            var window = GetConvaiWindow<SceneTaggerImageWindow>(utility: true);
            if (window._image) DestroyImmediate(window._image);
            window._image = new Texture2D(2, 2);
            window._image.LoadImage(png);
            Rect main = EditorGUIUtility.GetMainWindowPosition();
            var size = new Vector2(window._image.width, window._image.height);
            size *= Mathf.Min(1f, main.width * .8f / size.x, main.height * .8f / size.y);
            window.position = new Rect(main.center - size * .5f, size);
            window.Repaint();
        }

        protected override void DrawBody() { if (_image) GUI.DrawTexture(new Rect(0, 0, position.width, position.height), _image, ScaleMode.ScaleToFit); }

        protected override void OnDisable()
        {
            base.OnDisable();
            if (_image) DestroyImmediate(_image);
        }
    }
}
