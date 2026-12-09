using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.Domain.Logging;
using Convai.Editor.Services;
using Convai.Editor.UI;
using Convai.PlatformApi;
using Convai.Runtime.Components;
using Convai.Runtime.Logging;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.ConfigurationWindow.Components.Sections.LongTermMemory
{
    /// <summary>
    ///     State and REST calls behind the Long-Term Memory section: pick a character, focus an end user, and list,
    ///     add and delete the memories that character keeps for them. End-user deactivation and memory deletion stay
    ///     separate actions, and a result counts as done only when the API confirms it. The section draws this state
    ///     and redraws on <see cref="Changed" />.
    /// </summary>
    internal sealed class LongTermMemoryLogic : IDisposable
    {
        internal const int EndUserPageSize = 50;
        internal const int MemoryPageSize = 25;
        internal const string OtherCharacterChoice = "Other character ID…";
        internal const string ThisEditorBadge = "This Editor";
        internal const string CurrentPlayerBadge = "Current Player";
        internal const string MemoryOffText = "Memory Off";
        internal const string NoCharacterSettingsText = "Pick a character to see its memory settings.";

        internal const string CharacterNotOwnedText =
            "This API key's account doesn't own this character, so its memories can't be managed here.";

        private const string SelectAllText = "Select All";
        private const string UnselectAllText = "Unselect All";
        private const string SettingsDetailText = "Memory settings are changed in the character's Inspector, under Memory.";

        private readonly Func<string, string, string, bool> _confirm;
        private readonly ConfigurationWindowContext _context;
        private readonly Func<ConvaiPlatformClient> _createClient;
        private readonly Func<IReadOnlyList<LongTermMemorySceneCharacter>> _findSceneCharacters;
        private readonly Func<string> _editorEndUserId;
        private readonly Func<string> _currentPlayerEndUserId;

        private readonly List<LongTermMemorySceneCharacter> _sceneCharacters = new();
        private LongTermMemorySceneCharacter? _chosenSceneCharacter;
        private string[] _characterChoices = Array.Empty<string>();
        private int _characterChoiceIndex;
        private string _characterIdText = string.Empty;
        private int _settingsVersion;

        private readonly List<LongTermMemoryRow> _endUserRows = new();
        private readonly List<LongTermMemoryRow> _memoryRows = new();
        private readonly List<EndUserDetails> _endUsers = new();
        private readonly Dictionary<string, string> _endUserFailures = new();
        private readonly List<string> _selectedEndUserIds = new();
        private string _focusedEndUserId;
        private string _searchText = string.Empty;
        private int _endUserTotal;
        private string _nextEndUserCursor;
        private bool _hasMoreEndUsers;

        private readonly List<MemoryRecord> _memories = new();
        private string _notOwnedCharacterId;
        private readonly Dictionary<string, string> _memoryFailures = new();
        private readonly List<string> _selectedMemoryIds = new();
        private string _listedCharacterId;
        private string _listedEndUserId;
        private int _memoryPage;
        private int _memoryTotal;
        private bool _hasMoreMemories;

        private readonly List<PendingMemoryDeletion> _pendingDeletions = new();
        private CancellationTokenSource _forgetCancellation;

        private bool _isBusy;
        private bool _isDisposed;
        private bool _isSectionVisible;
        private int _requestVersion;

        /// <summary>
        ///     Initializes a new instance of the <see cref="LongTermMemoryLogic" /> class.
        /// </summary>
        /// <param name="context">Shared window context.</param>
        internal LongTermMemoryLogic(ConfigurationWindowContext context)
            : this(context, ConvaiEditorRest.CreateProjectClient,
                (title, message, ok) => ConvaiEditorFeedback.Confirm(title, message, ok))
        {
        }

        /// <param name="context">Shared window context.</param>
        /// <param name="createClient">Returns a client for the configured project, or null when no API key is set.</param>
        /// <param name="confirm">Shows a confirmation (title, message, confirm button) and returns whether to proceed.</param>
        /// <param name="findSceneCharacters">Lists the open scenes' characters; defaults to a scene search.</param>
        /// <param name="editorEndUserId">The ID Play Mode sends from this Editor; defaults to the saved one.</param>
        /// <param name="currentPlayerEndUserId">The ID the running room confirmed; defaults to the active manager's.</param>
        internal LongTermMemoryLogic(ConfigurationWindowContext context,
            Func<ConvaiPlatformClient> createClient, Func<string, string, string, bool> confirm,
            Func<IReadOnlyList<LongTermMemorySceneCharacter>> findSceneCharacters = null,
            Func<string> editorEndUserId = null,
            Func<string> currentPlayerEndUserId = null)
        {
            _context = context;
            _createClient = createClient;
            _confirm = confirm;
            _findSceneCharacters = findSceneCharacters ?? FindSceneCharacters;
            _editorEndUserId = editorEndUserId ?? ConvaiEditorRest.ReadEditorEndUserId;
            _currentPlayerEndUserId = currentPlayerEndUserId ?? ReadCurrentPlayerEndUserId;

            if (_context != null) _context.ApiKeyAvailabilityChanged += OnApiKeyAvailabilityChanged;
            ConvaiLongTermMemorySection.ScopeRequested += OnScopeRequested;
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
        }

        /// <summary>Raised whenever the state the section draws has changed.</summary>
        internal event Action Changed;

        /// <summary>The operation started by the last button press or visibility change.</summary>
        internal Task CurrentOperation { get; private set; } = Task.CompletedTask;

        /// <summary>The last read of the chosen character's memory settings.</summary>
        internal Task SettingsOperation { get; private set; } = Task.CompletedTask;

        /// <summary>Memory deletion requests made in this session, newest first.</summary>
        internal IReadOnlyList<PendingMemoryDeletion> PendingDeletions => _pendingDeletions;

        /// <summary>The end user the memory tools act on, or null.</summary>
        internal string FocusedEndUserId => _focusedEndUserId;

        /// <summary>The character the memory tools act on: the chosen scene character, or the typed ID.</summary>
        internal string ChosenCharacterId => _chosenSceneCharacter?.Id ?? _characterIdText?.Trim();

        /// <summary>Whether no request is running, so actions can start.</summary>
        internal bool IsIdle => !_isBusy;

        /// <summary>The scene's characters, then <see cref="OtherCharacterChoice" />.</summary>
        internal string[] CharacterChoices => _characterChoices;

        /// <summary>Index of the chosen entry in <see cref="CharacterChoices" />.</summary>
        internal int CharacterChoiceIndex => _characterChoiceIndex;

        /// <summary>Whether the character ID is typed, because no scene character is chosen.</summary>
        internal bool ShowsCharacterIdField => _chosenSceneCharacter == null;

        /// <summary>The character ID typed when <see cref="OtherCharacterChoice" /> is chosen.</summary>
        internal string CharacterIdText => _characterIdText;

        /// <summary>The chosen character's memory settings in words, read-only.</summary>
        internal string CharacterSettingsText { get; private set; } = NoCharacterSettingsText;

        internal LongTermMemorySettingsTone CharacterSettingsTone { get; private set; }

        /// <summary>Hover explanation for <see cref="CharacterSettingsText" />.</summary>
        internal string CharacterSettingsDetail { get; private set; } = SettingsDetailText;

        /// <summary>Whether the chosen character is in the scene, so its Inspector can change memory settings.</summary>
        internal bool CanEditInInspector => _chosenSceneCharacter?.Target != null;

        /// <summary>How many end users are shown, or empty when none are loaded.</summary>
        internal string TableTitle { get; private set; } = string.Empty;

        /// <summary>The end users the search shows.</summary>
        internal IReadOnlyList<LongTermMemoryRow> EndUserRows => _endUserRows;

        /// <summary>Why <see cref="EndUserRows" /> is empty, or null when it is not.</summary>
        internal string EndUsersEmptyText { get; private set; }

        /// <summary>The end-user load and deactivation state.</summary>
        internal LongTermMemoryStatusLine EndUserStatus { get; } = new();

        /// <summary>Whether the last end-user load failed in a way a retry can fix.</summary>
        internal bool ShowsRetry { get; private set; }

        /// <summary>The raw search text, as typed.</summary>
        internal string SearchFieldText { get; private set; } = string.Empty;

        /// <summary>Whether the search text can be looked up as an exact end-user ID.</summary>
        internal bool ShowsFindExact =>
            _searchText.Length > 0 &&
            _endUsers.All(user => !string.Equals(user.EndUserId, _searchText, StringComparison.Ordinal));

        internal bool CanSelectAllEndUsers => IsIdle && _endUsers.Any(MatchesSearch);

        internal string SelectAllEndUsersText
        {
            get
            {
                int shownCount = _endUsers.Count(MatchesSearch);
                return shownCount > 0 && _selectedEndUserIds.Count == shownCount ? UnselectAllText : SelectAllText;
            }
        }

        internal bool CanDeactivateSelected => IsIdle && _selectedEndUserIds.Count > 0;

        /// <summary>Whether the API reported another page of end users.</summary>
        internal bool HasMoreEndUsers => _hasMoreEndUsers;

        internal bool CanLoadMoreEndUsers => IsIdle && _hasMoreEndUsers;

        /// <summary>Which character and end user the memory tools act on.</summary>
        internal string MemoryScopeText
        {
            get
            {
                if (_focusedEndUserId == null)
                    return $"Click an end user to see what {DescribeChosenCharacter(ChosenCharacterId) ?? "the character"} remembers about them.";
                if (!TryGetMemoryScope(out string characterId, out _))
                    return "Pick a character above, or paste its ID from the Convai dashboard.";

                EndUserDetails focused = _endUsers.FirstOrDefault(user => user.EndUserId == _focusedEndUserId);
                return $"What {DescribeChosenCharacter(characterId)} remembers about {focused?.DisplayName ?? _focusedEndUserId}.";
            }
        }

        /// <summary>Whether a character and an end user are chosen, so the memory tools apply.</summary>
        internal bool HasMemoryScope => TryGetMemoryScope(out _, out _);

        internal bool CanListMemories => IsIdle && HasMemoryScope;

        /// <summary>Whether memories can be added for the chosen character, which this account must own.</summary>
        internal bool CanTypeMemory => TryGetMemoryScope(out string characterId, out _) && characterId != _notOwnedCharacterId;

        internal bool CanAddMemory => IsIdle && CanTypeMemory;

        /// <summary>Text of a memory to store for the chosen character and end user.</summary>
        internal string AddMemoryText { get; set; } = string.Empty;

        /// <summary>The memory list and deletion state.</summary>
        internal LongTermMemoryStatusLine MemoryStatus { get; } = new();

        /// <summary>The memories on the current page.</summary>
        internal IReadOnlyList<LongTermMemoryRow> MemoryRows => _memoryRows;

        internal bool CanSelectAllMemories => IsIdle && _memories.Count > 0;

        internal string SelectAllMemoriesText =>
            _memories.Count > 0 && _selectedMemoryIds.Count == _memories.Count ? UnselectAllText : SelectAllText;

        internal bool CanDeleteSelectedMemories => IsIdle && _selectedMemoryIds.Count > 0;

        /// <summary>The current memory page and totals.</summary>
        internal string MemoryPageText { get; private set; } = string.Empty;

        /// <summary>Whether the memories span more than one page.</summary>
        internal bool ShowsMemoryPager => _listedCharacterId != null && (_memoryPage > 1 || _hasMoreMemories);

        internal bool CanShowPreviousMemoryPage => IsIdle && _listedCharacterId != null && _memoryPage > 1;

        internal bool CanShowNextMemoryPage => IsIdle && _listedCharacterId != null && _hasMoreMemories;

        /// <summary>Whether Deactivate and Forget can act on the focused end user now.</summary>
        internal bool CanActOnFocusedEndUser => IsIdle && _focusedEndUserId != null;

        /// <summary>Whether the focused end user's actions are shown: while one is focused or Forget runs.</summary>
        internal bool ShowsEndUserActions => _focusedEndUserId != null || IsForgetting;

        /// <summary>Whether Forget End User is running and can be cancelled.</summary>
        internal bool IsForgetting => _forgetCancellation != null;

        /// <summary>Progress and result of Forget End User.</summary>
        internal LongTermMemoryStatusLine ForgetStatus { get; } = new();

        /// <inheritdoc />
        public void Dispose()
        {
            if (_isDisposed) return;

            _isDisposed = true;
            CancelPendingRequests();

            if (_context != null) _context.ApiKeyAvailabilityChanged -= OnApiKeyAvailabilityChanged;
            ConvaiLongTermMemorySection.ScopeRequested -= OnScopeRequested;
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
        }

        /// <summary>
        ///     Sets whether the section is currently visible. Showing it reloads the scene characters, the chosen
        ///     character's settings and the end-user list.
        /// </summary>
        /// <param name="isVisible">True if section is visible.</param>
        public void SetSectionVisible(bool isVisible)
        {
            if (_isSectionVisible == isVisible) return;

            _isSectionVisible = isVisible;
            if (!_isSectionVisible)
            {
                CancelPendingRequests();
                return;
            }

            RefreshSceneCharacters();
            OnRefreshClicked();
        }

        /// <summary>Applies a scope another editor requested, once the end-user list has loaded.</summary>
        internal void ApplyPendingScope()
        {
            if (!_isSectionVisible || !ConvaiLongTermMemorySection.TryTakePendingScope(out LongTermMemoryScope scope))
                return;

            CurrentOperation = ApplyScopeAsync(scope, CurrentOperation);
        }

        /// <summary>Reloads the chosen character's memory settings, the end users and the memories shown.</summary>
        internal void OnRefreshClicked()
        {
            LoadCharacterSettings();
            CurrentOperation = RefreshEndUsersAsync();
        }

        internal void OnLoadMoreClicked() => CurrentOperation = LoadMoreEndUsersAsync();
        internal void OnDeactivateClicked() => CurrentOperation = DeactivateSelectedEndUsersAsync();
        internal void OnDeactivateFocusedClicked() => CurrentOperation = DeactivateFocusedEndUserAsync();
        internal void OnFindExactClicked() => CurrentOperation = FindExactEndUserAsync();
        internal void OnListMemoriesClicked() => CurrentOperation = ListMemoriesAsync(1);
        internal void OnAddMemoryClicked() => CurrentOperation = AddMemoryAsync();
        internal void OnPreviousMemoryPageClicked() => CurrentOperation = ListMemoriesAsync(_memoryPage - 1);
        internal void OnNextMemoryPageClicked() => CurrentOperation = ListMemoriesAsync(_memoryPage + 1);
        internal void OnDeleteMemoriesClicked() => CurrentOperation = DeleteSelectedMemoriesAsync();
        internal void OnDeleteAllMemoriesClicked() => CurrentOperation = RequestDeleteAllMemoriesAsync();
        internal void OnForgetClicked() => CurrentOperation = ForgetFocusedEndUserAsync();
        internal void OnCheckClicked(PendingMemoryDeletion pending) => CurrentOperation = CheckPendingDeletionAsync(pending);

        internal void OnDeactivateAfterForgetClicked(PendingMemoryDeletion pending) =>
            CurrentOperation = DeactivateAfterForgetAsync(pending);

        private void OnScopeRequested()
        {
            // A section already on screen never gets OnSectionShown again, so the request is applied here.
            if (_isSectionVisible) ApplyPendingScope();
        }

        private void OnHierarchyChanged()
        {
            if (_isSectionVisible && !_isDisposed) RefreshSceneCharacters();
        }

        private void OnApiKeyAvailabilityChanged(bool hasApiKey)
        {
            if (!_isSectionVisible) return;

            CancelPendingRequests();
            if (hasApiKey)
                OnRefreshClicked();
            else
                ShowInvalidApiKeyState();
        }

        private void CancelPendingRequests()
        {
            _requestVersion++;
            _settingsVersion++;
            _isBusy = false;
            _forgetCancellation?.Cancel();
        }

        private async Task ApplyScopeAsync(LongTermMemoryScope scope, Task previous)
        {
            if (scope.CharacterId != null) SelectCharacter(scope.CharacterId);

            await previous;
            if (_isDisposed || !_isSectionVisible || scope.EndUserId == null) return;

            if (_endUsers.All(user => user.EndUserId != scope.EndUserId))
                await LoadEndUserByIdAsync(scope.EndUserId);

            if (_endUsers.Any(user => user.EndUserId == scope.EndUserId))
            {
                SetFocus(scope.EndUserId);
                await ListMemoriesIfReadyAsync(true);
            }
        }

        #region Character

        /// <summary>Re-reads the scene's characters into the dropdown, keeping the current choice when possible.</summary>
        internal void RefreshSceneCharacters()
        {
            string chosenId = ChosenCharacterId;
            bool hadChoice = _characterChoices.Length > 0;

            _sceneCharacters.Clear();
            foreach (LongTermMemorySceneCharacter character in _findSceneCharacters() ??
                                                               Array.Empty<LongTermMemorySceneCharacter>())
            {
                if (!string.IsNullOrWhiteSpace(character.Id) &&
                    _sceneCharacters.All(existing => existing.Id != character.Id))
                    _sceneCharacters.Add(character);
            }

            _characterChoices = _sceneCharacters.Select(character => character.Label)
                .Append(OtherCharacterChoice).ToArray();

            // First show: start on the first scene character, if there is one.
            if (!hadChoice && string.IsNullOrEmpty(chosenId) && _sceneCharacters.Count > 0)
                chosenId = _sceneCharacters[0].Id;

            ShowCharacter(chosenId);
            NotifyChanged();
        }

        /// <summary>Chooses a character by ID: its scene entry when there is one, else "Other" with the ID typed in.</summary>
        internal void SelectCharacter(string characterId)
        {
            ShowCharacter(characterId?.Trim());
            OnCharacterChanged();
        }

        /// <summary>Chooses an entry of <see cref="CharacterChoices" />: a scene character, or the typed ID.</summary>
        internal void ChooseCharacter(int index)
        {
            bool isSceneCharacter = index >= 0 && index < _sceneCharacters.Count;
            _chosenSceneCharacter = isSceneCharacter ? _sceneCharacters[index] : null;
            _characterChoiceIndex = isSceneCharacter ? index : _sceneCharacters.Count;
            OnCharacterChanged();
            StartListingIfReady();
        }

        /// <summary>Sets the typed character ID, which applies while no scene character is chosen.</summary>
        internal void SetCharacterIdText(string text)
        {
            _characterIdText = text ?? string.Empty;
            if (_chosenSceneCharacter != null)
            {
                NotifyChanged();
                return;
            }

            OnCharacterChanged();
            StartListingIfReady();
        }

        private void ShowCharacter(string characterId)
        {
            int index = _sceneCharacters.FindIndex(character => character.Id == characterId);
            _chosenSceneCharacter = index >= 0 ? _sceneCharacters[index] : null;
            _characterChoiceIndex = index >= 0 ? index : _sceneCharacters.Count;
            if (index < 0) _characterIdText = characterId ?? string.Empty;
        }

        private void OnCharacterChanged()
        {
            LoadCharacterSettings();
            OnMemoryScopeChanged();
        }

        private void LoadCharacterSettings() => SettingsOperation = LoadCharacterSettingsAsync();

        // Reads on its own client so it never waits behind, or blocks, the end-user and memory requests.
        private async Task LoadCharacterSettingsAsync()
        {
            int version = ++_settingsVersion;
            string characterId = ChosenCharacterId;
            if (!_isSectionVisible || _isDisposed) return;

            if (!Guid.TryParse(characterId, out _))
            {
                ShowCharacterSettings(NoCharacterSettingsText, LongTermMemorySettingsTone.Muted);
                return;
            }

            ShowCharacterSettings("Loading memory settings…", LongTermMemorySettingsTone.Muted);
            ConvaiMemorySettingsSnapshot settings =
                await ConvaiMemorySettingsAuthoring.GetWithClientAsync(characterId, _createClient, CancellationToken.None);
            if (version != _settingsVersion || _isDisposed) return;

            if (settings.Error == ConvaiMemorySettingsAuthoring.MissingApiKeyError)
                ShowCharacterSettings(settings.Error, LongTermMemorySettingsTone.Muted);
            else if (settings.Error == ConvaiMemorySettingsAuthoring.NotEditableError)
                ShowCharacterSettings(settings.Error, LongTermMemorySettingsTone.Error);
            else if (!settings.Succeeded)
                ShowCharacterSettings("Memory settings could not be read: " + settings.Error, LongTermMemorySettingsTone.Error);
            else if (settings.Enabled)
                ShowCharacterSettings(
                    $"Memory on · End-user ID {(settings.EndUserIdRequired ? "required" : "optional")}",
                    LongTermMemorySettingsTone.On);
            else
                ShowCharacterSettings(MemoryOffText, LongTermMemorySettingsTone.Off,
                    "The character stores no new memories until memory is turned on in its Inspector.");
        }

        private void ShowCharacterSettings(string text, LongTermMemorySettingsTone tone, string detail = null)
        {
            CharacterSettingsText = text;
            CharacterSettingsTone = tone;
            CharacterSettingsDetail = detail ?? SettingsDetailText;
            NotifyChanged();
        }

        /// <summary>Selects the chosen scene character so its Inspector can change memory settings.</summary>
        internal void EditChosenCharacterInInspector()
        {
            UnityEngine.Object target = _chosenSceneCharacter?.Target;
            if (target == null) return;

            Selection.activeObject = target;
            EditorGUIUtility.PingObject(target);
        }

        private static IReadOnlyList<LongTermMemorySceneCharacter> FindSceneCharacters() =>
            ConvaiObjectFind.All<ConvaiCharacter>(FindObjectsInactive.Include)
                .Where(character => character != null)
                .Select(character => new LongTermMemorySceneCharacter(character.CharacterId,
                    string.IsNullOrWhiteSpace(character.CharacterName) ? character.name : character.CharacterName,
                    character))
                .ToList();

        private static string ReadCurrentPlayerEndUserId() =>
            UnityEngine.Application.isPlaying ? ConvaiManager.ActiveManager?.CurrentEndUserId : null;

        #endregion

        #region End users

        internal Task RefreshEndUsersAsync() => LoadEndUsersAsync(null);

        internal Task LoadMoreEndUsersAsync() =>
            _hasMoreEndUsers ? LoadEndUsersAsync(_nextEndUserCursor) : Task.CompletedTask;

        private async Task LoadEndUsersAsync(string cursor)
        {
            if (!TryBegin(out ConvaiPlatformClient client, out int requestId)) return;

            bool loadedFirstPage = false;
            // A refresh keeps the loaded list on screen until the new page arrives, so it shows no
            // loading line: one would sit above a list that has already loaded.
            SetStatus(EndUserStatus,
                cursor != null ? "Loading more end users..." : _endUsers.Count == 0 ? "Loading end users..." : string.Empty);
            try
            {
                EndUsersListResponse page = await client.ListEndUsersAsync(EndUserPageSize, cursor);
                if (IsSuperseded(requestId)) return;

                // A focused end user found by exact ID or a deep link may not be on page 1; keep it listed.
                EndUserDetails focused = _endUsers.FirstOrDefault(user => user.EndUserId == _focusedEndUserId);
                if (cursor == null)
                {
                    _endUsers.Clear();
                    _endUserFailures.Clear();
                    _selectedEndUserIds.Clear();
                    ClearMemories();
                }

                _endUsers.AddRange((page?.EndUsers ?? new List<EndUserDetails>())
                    .Where(user => !string.IsNullOrEmpty(user?.EndUserId) &&
                                   _endUsers.All(existing => existing.EndUserId != user.EndUserId)));
                if (focused != null && _endUsers.All(user => user.EndUserId != focused.EndUserId))
                    _endUsers.Insert(0, focused);
                _endUserTotal = page?.TotalCount ?? 0;
                _hasMoreEndUsers = page != null && page.HasMore && !string.IsNullOrWhiteSpace(page.NextCursor);
                _nextEndUserCursor = _hasMoreEndUsers ? page.NextCursor : null;
                RenderEndUsers();
                SetStatus(EndUserStatus, string.Empty);
                loadedFirstPage = cursor == null;
            }
            catch (Exception ex)
            {
                if (IsSuperseded(requestId)) return;

                ConvaiLogger.Error($"Failed to fetch end users: {ex.Message}", LogCategory.REST);
                if (cursor == null)
                {
                    _endUsers.Clear();
                    _selectedEndUserIds.Clear();
                    _focusedEndUserId = null;
                    _hasMoreEndUsers = false;
                    ClearMemories();
                    RenderEndUsers();
                }

                SetStatus(EndUserStatus,
                    $"Failed to load end users: {DescribeError(ex, "Not found (404).")} Check API key and network, then refresh.",
                    true, true);
            }
            finally
            {
                End(client, requestId);
            }

            // A refresh shows the focused end user's memories again, so new ones appear.
            if (loadedFirstPage) await ListMemoriesIfReadyAsync(true);
        }

        /// <summary>Filters the loaded end users by name or ID.</summary>
        internal void SetSearchText(string text)
        {
            string searchText = text?.Trim() ?? string.Empty;
            // The bulk selection only ever holds rows on screen, so Deactivate Selected never acts on hidden ones.
            if (searchText != _searchText) _selectedEndUserIds.Clear();
            _searchText = searchText;
            SearchFieldText = text ?? string.Empty;
            RenderEndUsers();
        }

        /// <summary>Looks up the search text as an exact end-user ID.</summary>
        internal async Task FindExactEndUserAsync()
        {
            if (string.IsNullOrEmpty(_searchText)) return;

            if (await LoadEndUserByIdAsync(_searchText))
            {
                SetFocus(_searchText);
                await ListMemoriesIfReadyAsync(true);
            }
        }

        private async Task<bool> LoadEndUserByIdAsync(string endUserId)
        {
            if (!TryBegin(out ConvaiPlatformClient client, out int requestId)) return false;

            SetStatus(EndUserStatus, "Looking up the end user...");
            try
            {
                EndUserDetails user = await client.GetEndUserAsync(endUserId);
                if (IsSuperseded(requestId)) return false;

                if (string.IsNullOrEmpty(user?.EndUserId))
                {
                    SetStatus(EndUserStatus, "The API returned an empty reply for this ID.");
                    return false;
                }

                _endUsers.RemoveAll(existing => existing.EndUserId == user.EndUserId);
                _endUsers.Insert(0, user);
                RenderEndUsers();
                SetStatus(EndUserStatus, string.Empty);
                return true;
            }
            catch (Exception ex)
            {
                if (IsSuperseded(requestId)) return false;

                SetStatus(EndUserStatus, DescribeError(ex, "No active end user has this ID."), isError: true);
                return false;
            }
            finally
            {
                End(client, requestId);
            }
        }

        /// <summary>Makes the end user the one the memory tools act on, and lists their memories.</summary>
        internal void FocusEndUser(string endUserId)
        {
            if (_endUsers.All(user => user.EndUserId != endUserId)) return;

            SetFocus(endUserId);
            StartListingIfReady();
        }

        private void SetFocus(string endUserId)
        {
            _focusedEndUserId = endUserId;
            foreach (LongTermMemoryRow item in _endUserRows)
                item.SetFocused(item.Id == _focusedEndUserId);
            OnMemoryScopeChanged();
        }

        internal void SetEndUserSelected(string endUserId, bool selected)
        {
            _selectedEndUserIds.Remove(endUserId);
            if (selected && _endUsers.Any(user => user.EndUserId == endUserId)) _selectedEndUserIds.Add(endUserId);
            SyncItemSelection(_endUserRows, _selectedEndUserIds);
            NotifyChanged();
        }

        /// <summary>Selects or unselects every end user the search shows.</summary>
        internal void ToggleSelectAllEndUsers()
        {
            List<string> shown = _endUsers.Where(MatchesSearch).Select(user => user.EndUserId).ToList();
            bool selectAll = _selectedEndUserIds.Count != shown.Count;
            _selectedEndUserIds.Clear();
            if (selectAll) _selectedEndUserIds.AddRange(shown);
            SyncItemSelection(_endUserRows, _selectedEndUserIds);
            NotifyChanged();
        }

        internal Task DeactivateSelectedEndUsersAsync() => DeactivateEndUsersAsync(_selectedEndUserIds.ToList());

        internal Task DeactivateFocusedEndUserAsync() =>
            _focusedEndUserId == null ? Task.CompletedTask : DeactivateEndUsersAsync(new List<string> { _focusedEndUserId });

        private async Task<bool> DeactivateEndUsersAsync(List<string> endUserIds)
        {
            if (_isBusy || endUserIds.Count == 0) return false;

            if (!_confirm("Deactivate End Users?",
                    $"Deactivate {endUserIds.Count} end user(s)?\n\n" +
                    "Deactivation marks an end user inactive for this account. It does not delete their memories: " +
                    "they stay stored, the memory tools here can no longer list them, and a later connect with the " +
                    "same end-user ID starts with no memories.\n\n" +
                    "To delete their memories, use Delete All Memories or Forget End User first.",
                    "Deactivate"))
                return false;

            if (!TryBegin(out ConvaiPlatformClient client, out int requestId)) return false;

            SetStatus(EndUserStatus, $"Deactivating {endUserIds.Count} end user(s)...");
            try
            {
                int deactivated = 0;
                foreach (string endUserId in endUserIds)
                {
                    string failure;
                    try
                    {
                        EndUserDeleteResponse response = await client.DeleteEndUserAsync(endUserId);
                        failure = DescribeUnconfirmedDeletion(response?.Deleted ?? false, response?.EndUserId,
                            response?.Message, endUserId);
                    }
                    catch (Exception ex)
                    {
                        failure = DescribeError(ex, "Not found (404). It may already be deactivated.");
                        LogRequestFailure("Deactivating an end user", failure);
                    }

                    if (IsSuperseded(requestId)) return false;

                    if (failure == null)
                    {
                        deactivated++;
                        _endUsers.RemoveAll(user => user.EndUserId == endUserId);
                        _selectedEndUserIds.Remove(endUserId);
                        _endUserFailures.Remove(endUserId);
                        _endUserTotal = Math.Max(0, _endUserTotal - 1);
                        if (_focusedEndUserId == endUserId) _focusedEndUserId = null;
                    }
                    else
                        _endUserFailures[endUserId] = failure;
                }

                int failed = endUserIds.Count - deactivated;
                RenderEndUsers();
                OnMemoryScopeChanged();
                SetStatus(EndUserStatus, failed == 0
                    ? $"Deactivated {deactivated} end user(s). Their memories were not deleted."
                    : $"Deactivated {deactivated} of {endUserIds.Count} end user(s). {failed} failed and stay " +
                      "listed with the reason shown, so you can retry.");
                return failed == 0;
            }
            finally
            {
                End(client, requestId);
            }
        }

        private void RenderEndUsers()
        {
            _endUserRows.Clear();
            List<EndUserDetails> shown = _endUsers.Where(MatchesSearch).ToList();
            if (_endUsers.Count == 0)
                TableTitle = string.Empty;
            else if (_searchText.Length > 0)
                TableTitle = $"{shown.Count} of {_endUsers.Count} loaded match";
            else
                TableTitle = $"Showing {_endUsers.Count} of {Math.Max(_endUserTotal, _endUsers.Count)}";

            EndUsersEmptyText = shown.Count > 0
                ? null
                : _endUsers.Count == 0
                    ? "No end users to show."
                    : $"No loaded end user matches \"{_searchText}\".";

            string editorId = _editorEndUserId();
            string playerId = _currentPlayerEndUserId();
            foreach (EndUserDetails user in shown)
            {
                var badges = new List<string>();
                if (!string.IsNullOrEmpty(editorId) && user.EndUserId == editorId) badges.Add(ThisEditorBadge);
                if (!string.IsNullOrEmpty(playerId) && user.EndUserId == playerId) badges.Add(CurrentPlayerBadge);

                _endUserFailures.TryGetValue(user.EndUserId, out string failure);
                string detail = $"{user.ShortId} · Last active {FormatTime(user.LastActiveTs)}";
                if (!string.IsNullOrWhiteSpace(user.LastLtmUsageTs))
                    detail += $" · Memory used {FormatTime(user.LastLtmUsageTs)}";
                var item = new LongTermMemoryRow(user.EndUserId, user.DisplayName, detail,
                    _selectedEndUserIds.Contains(user.EndUserId), failure, "End-User ID", badges);
                item.SetFocused(user.EndUserId == _focusedEndUserId);
                _endUserRows.Add(item);
            }

            NotifyChanged();
        }

        private bool MatchesSearch(EndUserDetails user) =>
            _searchText.Length == 0 ||
            user.EndUserId.IndexOf(_searchText, StringComparison.OrdinalIgnoreCase) >= 0 ||
            (user.DisplayName ?? string.Empty).IndexOf(_searchText, StringComparison.OrdinalIgnoreCase) >= 0;

        // Shown as the API reported it, without converting time zones.
        private static string FormatTime(string timestamp)
        {
            if (string.IsNullOrWhiteSpace(timestamp)) return "not recorded";

            return DateTime.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime time)
                ? time.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture)
                : timestamp.Replace('T', ' ');
        }

        #endregion

        #region Character memories

        internal async Task ListMemoriesAsync(int page)
        {
            if (page < 1 || !TryGetMemoryScope(out string characterId, out string endUserId)) return;
            if (!TryBegin(out ConvaiPlatformClient client, out int requestId)) return;

            bool scopeChanged = false;
            SetStatus(MemoryStatus, "Loading memories...");
            try
            {
                MemoryListResponse response = await client.ListMemoriesAsync(characterId, endUserId, page, MemoryPageSize);
                if (IsSuperseded(requestId)) return;

                // Another end user or character was picked while this was loading: drop the reply and list theirs.
                scopeChanged = !IsCurrentScope(characterId, endUserId);
                if (!scopeChanged)
                {
                    if (_notOwnedCharacterId == characterId) _notOwnedCharacterId = null;
                    _memories.Clear();
                    _memories.AddRange((response?.Memories ?? new List<MemoryRecord>())
                        .Where(memory => !string.IsNullOrEmpty(memory?.Id)));
                    _selectedMemoryIds.Clear();
                    _memoryFailures.Clear();
                    _listedCharacterId = characterId;
                    _listedEndUserId = endUserId;
                    _memoryPage = page;
                    _memoryTotal = response?.TotalCount ?? 0;
                    _hasMoreMemories = response?.HasMore ?? false;
                    RenderMemories();
                    SetStatus(MemoryStatus, _memories.Count == 0
                        ? "No memories listed yet. New ones can take a few seconds to appear after a conversation."
                        : string.Empty);
                }
            }
            catch (Exception ex)
            {
                if (IsSuperseded(requestId)) return;

                scopeChanged = !IsCurrentScope(characterId, endUserId);
                if (!scopeChanged)
                    SetStatus(MemoryStatus,
                        $"Failed to load memories: {DescribeMemoryError(ex, characterId, "Not found (404). Check the character ID and that the end user is active.")}",
                        isError: true);
            }
            finally
            {
                End(client, requestId);
            }

            if (scopeChanged) await ListMemoriesIfReadyAsync(true);
        }

        private bool IsCurrentScope(string characterId, string endUserId) =>
            TryGetMemoryScope(out string currentCharacterId, out string currentEndUserId) &&
            currentCharacterId == characterId && currentEndUserId == endUserId;

        private void StartListingIfReady()
        {
            if (!_isBusy) CurrentOperation = ListMemoriesIfReadyAsync(false);
        }

        private Task ListMemoriesIfReadyAsync(bool force)
        {
            if (!TryGetMemoryScope(out string characterId, out string endUserId)) return Task.CompletedTask;
            if (!force && characterId == _listedCharacterId && endUserId == _listedEndUserId) return Task.CompletedTask;
            return ListMemoriesAsync(1);
        }

        /// <summary>Stores the Add memory text for the chosen character and focused end user.</summary>
        internal async Task AddMemoryAsync()
        {
            string text = AddMemoryText?.Trim();
            if (string.IsNullOrEmpty(text) || !TryGetMemoryScope(out string characterId, out string endUserId)) return;
            if (!TryBegin(out ConvaiPlatformClient client, out int requestId)) return;

            string result = null;
            SetStatus(MemoryStatus, "Adding the memory...");
            try
            {
                AddMemoriesResponse response = await client.AddMemoriesAsync(characterId, endUserId, new[] { text });
                if (IsSuperseded(requestId)) return;

                int stored = response?.Memories?.Count ?? 0;
                result = stored == 0
                    ? "The API accepted the request but returned no memory record."
                    : $"The API stored {stored} memory record(s).";
                AddMemoryText = string.Empty;
            }
            catch (Exception ex)
            {
                if (IsSuperseded(requestId)) return;

                SetStatus(MemoryStatus,
                    $"The memory was not added: {DescribeMemoryError(ex, characterId, "Not found (404). Check the character ID.")}",
                    isError: true);
            }
            finally
            {
                End(client, requestId);
            }

            if (result == null) return;

            await ListMemoriesAsync(1);
            SetStatus(MemoryStatus, $"{result} {MemoryStatus.Text}".Trim());
        }

        internal void SetMemorySelected(string memoryId, bool selected)
        {
            _selectedMemoryIds.Remove(memoryId);
            if (selected && _memories.Any(memory => memory.Id == memoryId)) _selectedMemoryIds.Add(memoryId);
            SyncItemSelection(_memoryRows, _selectedMemoryIds);
            NotifyChanged();
        }

        internal void ToggleSelectAllMemories()
        {
            bool selectAll = _selectedMemoryIds.Count != _memories.Count;
            _selectedMemoryIds.Clear();
            if (selectAll) _selectedMemoryIds.AddRange(_memories.Select(memory => memory.Id));
            SyncItemSelection(_memoryRows, _selectedMemoryIds);
            NotifyChanged();
        }

        internal async Task DeleteSelectedMemoriesAsync()
        {
            if (_isBusy || _selectedMemoryIds.Count == 0 || _listedCharacterId == null) return;

            string characterId = _listedCharacterId;
            string endUserId = _listedEndUserId;
            List<string> memoryIds = _selectedMemoryIds.ToList();
            if (!_confirm("Delete Memories?",
                    $"Delete {memoryIds.Count} selected memory record(s) stored for character {characterId} and " +
                    $"end user {endUserId}?\n\n" +
                    "Each record is deleted with its own request, and only records the API confirms are removed " +
                    "from this list. Deletion cannot be undone.",
                    "Delete"))
                return;

            if (!TryBegin(out ConvaiPlatformClient client, out int requestId)) return;

            SetStatus(MemoryStatus, $"Deleting {memoryIds.Count} memory record(s)...");
            try
            {
                int deleted = 0;
                foreach (string memoryId in memoryIds)
                {
                    string failure;
                    try
                    {
                        MemoryDeleteResponse response = await client.DeleteMemoryAsync(characterId, endUserId, memoryId);
                        failure = DescribeUnconfirmedDeletion(response?.Deleted ?? false, response?.MemoryId,
                            response?.Message, memoryId);
                    }
                    catch (Exception ex)
                    {
                        failure = DescribeMemoryError(ex, characterId, "Not found (404). It may already be deleted.");
                        LogRequestFailure("Deleting a memory", failure);
                    }

                    if (IsSuperseded(requestId)) return;

                    if (failure == null)
                    {
                        deleted++;
                        _memories.RemoveAll(memory => memory.Id == memoryId);
                        _selectedMemoryIds.Remove(memoryId);
                        _memoryFailures.Remove(memoryId);
                        _memoryTotal = Math.Max(0, _memoryTotal - 1);
                    }
                    else
                        _memoryFailures[memoryId] = failure;
                }

                int failed = memoryIds.Count - deleted;
                RenderMemories();
                SetStatus(MemoryStatus, failed == 0
                    ? $"The API confirmed deletion of {deleted} memory record(s)."
                    : $"The API confirmed deletion of {deleted} of {memoryIds.Count} memory record(s). {failed} " +
                      "failed and stay selected with the reason shown, so you can retry.");
            }
            finally
            {
                End(client, requestId);
            }
        }

        internal async Task RequestDeleteAllMemoriesAsync()
        {
            if (_isBusy || !TryGetMemoryScope(out string characterId, out string endUserId)) return;

            if (!_confirm("Request Memory Deletion?",
                    $"Request deletion of all memories stored for character {characterId} and end user {endUserId}?\n\n" +
                    "The API accepts the request and deletes the memories asynchronously, so they can still be listed " +
                    "for a while. The request covers only this character and end user: the end user's memories with " +
                    "other characters and the end user itself are not affected. Deletion cannot be undone.",
                    "Request Deletion"))
                return;

            if (!TryBegin(out ConvaiPlatformClient client, out int requestId)) return;

            SetStatus(MemoryStatus, "Requesting memory deletion...");
            try
            {
                MemoryDeleteAllResponse response = await client.DeleteAllMemoriesAsync(characterId, endUserId);
                if (IsSuperseded(requestId)) return;

                var pending = new PendingMemoryDeletion(new[] { characterId }, endUserId, DateTime.Now,
                    DescribeDeleteAllReply(response, characterId, endUserId), false);
                _pendingDeletions.Insert(0, pending);
                NotifyChanged();
                SetStatus(MemoryStatus,
                    pending.RequestResult + " Use Check under Memory Deletion Requests to see whether memories are still listed.");
            }
            catch (Exception ex)
            {
                if (IsSuperseded(requestId)) return;

                string reason = DescribeMemoryError(ex, characterId,
                    "Not found (404). Check the character ID and that the end user is active.");
                LogRequestFailure("A memory deletion request", reason);
                SetStatus(MemoryStatus, $"The deletion request failed: {reason}", isError: true);
            }
            finally
            {
                End(client, requestId);
            }
        }

        /// <summary>
        ///     Lists one memory for each character of the request and records how many still have memories listed.
        ///     A Forget request whose check finds none offers deactivation.
        /// </summary>
        internal async Task CheckPendingDeletionAsync(PendingMemoryDeletion pending)
        {
            if (pending == null || !TryBegin(out ConvaiPlatformClient client, out int requestId)) return;

            try
            {
                string time = DateTime.Now.ToString("HH:mm:ss");
                int stillListed = 0;
                int listedRecords = 0;
                int failed = 0;
                string failure = null;
                foreach (string characterId in pending.CharacterIds)
                {
                    try
                    {
                        MemoryListResponse response = await client.ListMemoriesAsync(characterId, pending.EndUserId, 1, 1);
                        if (IsSuperseded(requestId)) return;

                        int listed = Math.Max(response?.TotalCount ?? 0, response?.Memories?.Count ?? 0);
                        listedRecords += listed;
                        if (listed > 0) stillListed++;
                    }
                    catch (Exception ex)
                    {
                        if (IsSuperseded(requestId)) return;

                        failed++;
                        failure = DescribeMemoryError(ex, characterId, "Not found (404).");
                    }
                }

                if (!pending.IsForget)
                    pending.LastCheck = failed > 0
                        ? $"Check at {time} failed: {failure}"
                        : listedRecords == 0
                            ? $"At {time} the API listed no memories for this character and end user."
                            : $"At {time} the API still listed {listedRecords} memory record(s); deletion may still be in progress.";
                else if (failed > 0)
                    pending.LastCheck = $"Check at {time}: {failed} of {pending.CharacterIds.Count} character(s) " +
                                        $"could not be checked ({failure}).";
                else
                    pending.LastCheck = stillListed == 0
                        ? $"At {time} the API listed no memories with the {pending.CharacterIds.Count} character(s) " +
                          "checked."
                        : $"At {time} the API still listed memories with {stillListed} of " +
                          $"{pending.CharacterIds.Count} character(s); deletion may still be in progress.";

                // Deactivating makes every memory of the end user unreachable, so it is offered only when each owned
                // character either took the request and now lists nothing, or answered 404 at request time.
                pending.CanDeactivate = pending.IsForget && !pending.Deactivated && pending.CharacterIds.Count > 0 &&
                                        pending.FailedRequests == 0 && pending.SkippedRequests == 0 &&
                                        pending.CancelledRequests == 0 && failed == 0 && stillListed == 0;
                NotifyChanged();
            }
            finally
            {
                End(client, requestId);
            }
        }

        private bool TryGetMemoryScope(out string characterId, out string endUserId)
        {
            characterId = ChosenCharacterId;
            endUserId = _focusedEndUserId;
            return endUserId != null && Guid.TryParse(characterId, out _);
        }

        private void OnMemoryScopeChanged()
        {
            TryGetMemoryScope(out string characterId, out string endUserId);
            if (_listedCharacterId != null && (characterId != _listedCharacterId || endUserId != _listedEndUserId))
                ClearMemories();
            NotifyChanged();
        }

        private void ClearMemories()
        {
            _memories.Clear();
            _selectedMemoryIds.Clear();
            _memoryFailures.Clear();
            _listedCharacterId = null;
            _listedEndUserId = null;
            _memoryPage = 0;
            _memoryTotal = 0;
            _hasMoreMemories = false;
            SetStatus(MemoryStatus, string.Empty);
            RenderMemories();
        }

        private void RenderMemories()
        {
            _memoryRows.Clear();
            foreach (MemoryRecord memory in _memories)
            {
                _memoryFailures.TryGetValue(memory.Id, out string failure);
                string created = string.IsNullOrEmpty(memory.CreatedAt) ? null : $"Added {FormatTime(memory.CreatedAt)}";
                _memoryRows.Add(new LongTermMemoryRow(memory.Id, memory.Memory, created,
                    _selectedMemoryIds.Contains(memory.Id), failure, "Memory ID"));
            }

            MemoryPageText = _listedCharacterId == null
                ? string.Empty
                : $"Page {_memoryPage} · {_memories.Count} shown · {Math.Max(_memoryTotal, _memories.Count)} total";
            NotifyChanged();
        }

        #endregion

        #region Forget

        /// <summary>
        ///     Requests deletion of the focused end user's memories with every character the account owns, one
        ///     request per character, and records the result as one pending request. The end user stays active.
        /// </summary>
        internal async Task ForgetFocusedEndUserAsync()
        {
            string endUserId = _focusedEndUserId;
            if (_isBusy || endUserId == null) return;

            if (!_confirm("Forget End User?",
                    $"Request deletion of end user {endUserId}'s memories with every character you own?\n\n" +
                    "One deletion request is sent per character. The API deletes memories asynchronously, so they " +
                    "can still be listed for a while: use Check under Memory Deletion Requests. The end user stays " +
                    "active so the check can run; once it finds no memories you can deactivate them. Deletion " +
                    "cannot be undone.",
                    "Request Deletion"))
                return;

            if (!TryBegin(out ConvaiPlatformClient client, out int requestId)) return;

            var cancellation = new CancellationTokenSource();
            _forgetCancellation = cancellation;
            NotifyChanged();
            var requested = new List<string>();
            int notFound = 0, skipped = 0, failed = 0, total = 0;
            try
            {
                SetStatus(ForgetStatus, "Listing the characters you own...");
                IReadOnlyList<OwnedCharacter> characters;
                try
                {
                    characters = await client.ListOwnedCharactersAsync();
                }
                catch (Exception ex)
                {
                    if (IsSuperseded(requestId)) return;

                    SetStatus(ForgetStatus, $"Could not list your characters: {DescribeError(ex, "Not found (404).")}", isError: true);
                    return;
                }

                total = characters.Count;
                foreach (OwnedCharacter character in characters)
                {
                    // Checked only between characters: a request already sent may have been accepted, so it is never
                    // aborted midway and always counted.
                    if (cancellation.IsCancellationRequested) break;

                    int done = requested.Count + notFound + skipped + failed;
                    string name = string.IsNullOrWhiteSpace(character.Name) ? character.Id : character.Name;
                    SetStatus(ForgetStatus, $"Requesting deletion with character {done + 1} of {total}: {name}...");
                    try
                    {
                        await client.DeleteAllMemoriesAsync(character.Id, endUserId);
                        requested.Add(character.Id);
                    }
                    catch (ConvaiApiException api) when (api.StatusCode == 404)
                    {
                        notFound++;
                    }
                    catch (ConvaiApiException api) when (api.StatusCode == 403)
                    {
                        skipped++;
                    }
                    catch (Exception ex)
                    {
                        LogRequestFailure("A memory deletion request", DescribeError(ex, "Not found (404)."));
                        failed++;
                    }

                    if (IsSuperseded(requestId)) return;
                }

                int processed = requested.Count + notFound + skipped + failed;
                int cancelled = total - processed;
                string result = $"Deletion requested with {requested.Count} of {total} character(s) you own. " +
                                $"{notFound} returned 404 (no memories found for this end user), {skipped} skipped " +
                                $"(not owned by this API key's account), {failed} failed.";
                if (cancelled > 0)
                    result += $" Cancelled after {processed} of {total}.";
                if (failed + skipped + cancelled > 0)
                    result += " Deactivation is not offered for this request, because some characters were not covered.";

                _pendingDeletions.Insert(0, new PendingMemoryDeletion(requested, endUserId, DateTime.Now, result, true)
                {
                    FailedRequests = failed,
                    SkippedRequests = skipped,
                    CancelledRequests = cancelled
                });
                NotifyChanged();
                SetStatus(ForgetStatus, result +
                                                 " The end user is still active. Use Check under Memory Deletion " +
                                                 "Requests to see whether memories are still listed.");
            }
            finally
            {
                // A newer run may own the field by now; only clear it when it is still this run's.
                if (_forgetCancellation == cancellation) _forgetCancellation = null;
                cancellation.Dispose();
                End(client, requestId);
                NotifyChanged();
            }
        }

        /// <summary>Stops a running Forget between characters.</summary>
        internal void CancelForget() => _forgetCancellation?.Cancel();

        internal async Task DeactivateAfterForgetAsync(PendingMemoryDeletion pending)
        {
            if (!await DeactivateEndUsersAsync(new List<string> { pending.EndUserId })) return;

            pending.Deactivated = true;
            pending.CanDeactivate = false;
            pending.LastCheck += " The end user was then deactivated.";
            NotifyChanged();
        }

        #endregion

        #region Result wording

        /// <summary>Returns null when the reply confirms deletion of <paramref name="requestedId" />, else the reason.</summary>
        private static string DescribeUnconfirmedDeletion(bool deleted, string echoedId, string message, string requestedId)
        {
            if (!deleted && string.IsNullOrEmpty(echoedId) && string.IsNullOrEmpty(message))
                return "The API returned an empty reply, so the result is unknown.";
            if (!deleted)
                return "The API did not confirm the deletion.";
            if (!string.IsNullOrEmpty(echoedId) && echoedId != requestedId)
                return "The API confirmed a different ID.";
            return null;
        }

        private static string DescribeDeleteAllReply(MemoryDeleteAllResponse response, string characterId, string endUserId)
        {
            if (response == null ||
                (string.IsNullOrEmpty(response.Message) && string.IsNullOrEmpty(response.CharacterId) &&
                 string.IsNullOrEmpty(response.EndUserId)))
                return "Status unknown: the API returned an empty reply.";
            if ((!string.IsNullOrEmpty(response.CharacterId) && response.CharacterId != characterId) ||
                (!string.IsNullOrEmpty(response.EndUserId) && response.EndUserId != endUserId))
                return "Status unknown: the API reply named a different character or end user.";
            return string.IsNullOrWhiteSpace(response.Message)
                ? "Accepted. The API reply had no status message."
                : $"Accepted. The API reported: \"{response.Message.Trim()}\"";
        }

        private static string DescribeError(Exception exception, string notFound) =>
            ConvaiEditorRest.DescribeError(exception, notFound);

        /// <summary>
        ///     Describes a failed memory request. The memory routes answer 403 when the API key's account doesn't own
        ///     the character; that is remembered so the panel stops offering to add memories for it.
        /// </summary>
        private string DescribeMemoryError(Exception exception, string characterId, string notFound)
        {
            if (exception is not ConvaiApiException { StatusCode: 403 })
                return ConvaiEditorRest.DescribeError(exception, notFound);

            _notOwnedCharacterId = characterId;
            return CharacterNotOwnedText;
        }

        // The reason is the panel's own wording, which never contains IDs or memory text.
        private static void LogRequestFailure(string request, string reason) =>
            ConvaiLogger.Warning($"{request} failed: {reason}", LogCategory.REST);

        #endregion

        private bool TryBegin(out ConvaiPlatformClient client, out int requestId)
        {
            client = null;
            requestId = 0;
            if (_isBusy || !_isSectionVisible || _isDisposed) return false;

            try
            {
                client = _createClient();
            }
            // A Custom REST Base URL that is not absolute fails when the client's options are built.
            catch (ConvaiApiException ex)
            {
                SetStatus(EndUserStatus, ex.Message, isError: true);
                return false;
            }

            if (client == null)
            {
                ShowInvalidApiKeyState();
                return false;
            }

            _isBusy = true;
            requestId = ++_requestVersion;
            NotifyChanged();
            return true;
        }

        private void End(ConvaiPlatformClient client, int requestId)
        {
            client.Dispose();
            if (requestId != _requestVersion || _isDisposed) return;

            _isBusy = false;
            NotifyChanged();
        }

        private bool IsSuperseded(int requestId) => _isDisposed || requestId != _requestVersion;

        private void ShowInvalidApiKeyState()
        {
            _endUsers.Clear();
            _selectedEndUserIds.Clear();
            _endUserFailures.Clear();
            _focusedEndUserId = null;
            _hasMoreEndUsers = false;
            ClearMemories();
            RenderEndUsers();
            SetStatus(EndUserStatus, "API key missing or invalid. Configure it in Project Settings.", isError: true);
        }

        private static void SyncItemSelection(List<LongTermMemoryRow> rows, ICollection<string> selectedIds)
        {
            foreach (LongTermMemoryRow row in rows)
                row.SetSelected(selectedIds.Contains(row.Id));
        }

        private void NotifyChanged() => Changed?.Invoke();

        /// <summary>The scene character's name, else "character" and the ID's first block; null without a valid ID.</summary>
        private string DescribeChosenCharacter(string characterId)
        {
            if (_chosenSceneCharacter is { } character && !string.IsNullOrWhiteSpace(character.Name)) return character.Name;
            if (!Guid.TryParse(characterId, out _)) return null;

            return $"character {characterId.Substring(0, 8)}";
        }

        /// <summary>Sets a status line; an empty <paramref name="message" /> hides it.</summary>
        private void SetStatus(LongTermMemoryStatusLine line, string message, bool showRetry = false, bool isError = false)
        {
            line.Text = message ?? string.Empty;
            line.IsError = isError;
            if (line == EndUserStatus) ShowsRetry = showRetry;
            NotifyChanged();
        }
    }

    /// <summary>How the chosen character's memory settings read.</summary>
    internal enum LongTermMemorySettingsTone
    {
        Muted,
        On,
        Off,
        Error
    }

    /// <summary>One status line of the section, hidden while its text is empty.</summary>
    internal sealed class LongTermMemoryStatusLine
    {
        internal string Text { get; set; } = string.Empty;
        internal bool IsError { get; set; }
    }

    /// <summary>
    ///     An end-user or memory row. Its checkbox selects it for a bulk action; an end-user row can also be
    ///     focused. Shows the reason when the last operation on it failed.
    /// </summary>
    internal sealed class LongTermMemoryRow
    {
        internal LongTermMemoryRow(string id, string title, string detail, bool selected, string failure,
            string idLabel, IReadOnlyList<string> badges = null)
        {
            Id = id;
            Title = title ?? string.Empty;
            Detail = detail;
            IsSelected = selected;
            FailureText = failure ?? string.Empty;
            IdTooltip = $"{idLabel}: {id}";
            IdLabel = idLabel;
            Badges = badges ?? Array.Empty<string>();
        }

        /// <summary>End-user ID or memory ID.</summary>
        internal string Id { get; }

        internal string Title { get; }
        internal string Detail { get; }

        /// <summary>What <see cref="Id" /> is, for example "Memory ID".</summary>
        internal string IdLabel { get; }

        internal string IdTooltip { get; }

        /// <summary>Badges such as "This Editor" or "Current Player".</summary>
        internal IReadOnlyList<string> Badges { get; }

        /// <summary>Reason the last operation on this item failed, or empty.</summary>
        internal string FailureText { get; }

        internal bool IsSelected { get; private set; }

        /// <summary>Whether this end user is the one the memory tools act on.</summary>
        internal bool IsFocused { get; private set; }

        internal void SetSelected(bool selected) => IsSelected = selected;
        internal void SetFocused(bool focused) => IsFocused = focused;
    }

    /// <summary>A scene character offered in the Long-Term Memory character dropdown.</summary>
    internal readonly struct LongTermMemorySceneCharacter
    {
        internal LongTermMemorySceneCharacter(string id, string name, UnityEngine.Object target)
        {
            Id = id?.Trim();
            Name = name ?? string.Empty;
            Target = target;
        }

        internal string Id { get; }
        internal string Name { get; }

        /// <summary>The component to select for "Edit In Inspector"; null in tests.</summary>
        internal UnityEngine.Object Target { get; }

        internal string Label =>
            $"{Name} ({(Id?.Length > 8 ? Id.Substring(0, 8) : Id)})";
    }

    /// <summary>A memory deletion request made in this session and what the API last reported about it.</summary>
    internal sealed class PendingMemoryDeletion
    {
        public PendingMemoryDeletion(IReadOnlyList<string> characterIds, string endUserId, DateTime requestedAt,
            string requestResult, bool isForget)
        {
            CharacterIds = characterIds?.ToList() ?? new List<string>();
            EndUserId = endUserId;
            RequestedAt = requestedAt;
            RequestResult = requestResult;
            IsForget = isForget;
        }

        /// <summary>The characters a deletion was requested with.</summary>
        public IReadOnlyList<string> CharacterIds { get; }

        /// <summary>The single character of a per-character request; null for Forget.</summary>
        public string CharacterId => IsForget ? null : CharacterIds.FirstOrDefault();

        public string EndUserId { get; }
        public DateTime RequestedAt { get; }

        /// <summary>Whether this came from Forget End User: one request per owned character.</summary>
        public bool IsForget { get; }

        /// <summary>What the API reported when the request was made.</summary>
        public string RequestResult { get; }

        /// <summary>What the last Check found, or null before the first check.</summary>
        public string LastCheck { get; set; }

        /// <summary>Forget requests that failed when they were sent.</summary>
        public int FailedRequests { get; set; }

        /// <summary>Forget requests the service refused with 403.</summary>
        public int SkippedRequests { get; set; }

        /// <summary>Owned characters a cancelled Forget never sent a request for.</summary>
        public int CancelledRequests { get; set; }

        /// <summary>
        ///     A Forget that covered every owned character and whose last check listed no memories: deactivating the
        ///     end user is offered.
        /// </summary>
        public bool CanDeactivate { get; set; }

        /// <summary>The end user was deactivated from this entry.</summary>
        public bool Deactivated { get; set; }
    }
}
