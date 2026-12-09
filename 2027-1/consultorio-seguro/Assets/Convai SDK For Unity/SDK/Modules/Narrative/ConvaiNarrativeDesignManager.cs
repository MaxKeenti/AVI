using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Abstractions;
using Convai.Domain.Logging;
using Convai.Runtime;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Core.Modules;
using Convai.Runtime.Logging;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Utilities;
using UnityEngine;
using UnityEngine.Events;

namespace Convai.Modules.Narrative
{
    /// <summary>
    ///     Unity-specific configuration for a narrative section's events.
    ///     Holds a section's UnityEvents for Inspector configuration.
    /// </summary>
    [Serializable]
    public class UnitySectionEventConfig
    {
        [SerializeField] private string _sectionId;
        [SerializeField] private string _sectionName;
        [SerializeField] private bool _isOrphaned;
        [SerializeField] private UnityEvent _onSectionStart = new();
        [SerializeField] private UnityEvent _onSectionEnd = new();

        /// <summary>
        ///     Initializes a new instance of the <see cref="UnitySectionEventConfig" /> class.
        /// </summary>
        public UnitySectionEventConfig()
        {
            _sectionId = string.Empty;
            _sectionName = string.Empty;
            _isOrphaned = false;
            _onSectionStart = new UnityEvent();
            _onSectionEnd = new UnityEvent();
        }

        /// <summary>
        ///     Initializes a new instance of the <see cref="UnitySectionEventConfig" /> class.
        /// </summary>
        /// <param name="sectionId">Section identifier.</param>
        /// <param name="sectionName">Section display name.</param>
        public UnitySectionEventConfig(string sectionId, string sectionName)
        {
            _sectionId = sectionId ?? string.Empty;
            _sectionName = sectionName ?? string.Empty;
            _isOrphaned = false;
            _onSectionStart = new UnityEvent();
            _onSectionEnd = new UnityEvent();
        }

        /// <summary>Unique identifier matching the section ID from Convai's Narrative Design.</summary>
        public string SectionId => _sectionId;

        /// <summary>Display name of the section.</summary>
        public string SectionName => _sectionName;

        /// <summary>Whether this section was deleted on the backend.</summary>
        public bool IsOrphaned => _isOrphaned;

        /// <summary>Unity Event invoked when this section becomes active.</summary>
        public UnityEvent OnSectionStart => _onSectionStart;

        /// <summary>Unity Event invoked when leaving this section.</summary>
        public UnityEvent OnSectionEnd => _onSectionEnd;

        /// <summary>Updates the section name.</summary>
        public void UpdateName(string newName) => _sectionName = newName ?? string.Empty;

        /// <summary>Sets the orphaned state.</summary>
        public void SetOrphaned(bool isOrphaned) => _isOrphaned = isOrphaned;

        /// <summary>Sets the section ID (for internal use).</summary>
        internal void SetSectionId(string sectionId) => _sectionId = sectionId ?? string.Empty;
    }

    /// <summary>
    ///     Unity-specific configuration for a template key.
    /// </summary>
    [Serializable]
    public class UnityTemplateKeyConfig
    {
        [SerializeField] private string _key;
        [SerializeField] private string _value;

        /// <summary>
        ///     Initializes a new instance of the <see cref="UnityTemplateKeyConfig" /> class.
        /// </summary>
        public UnityTemplateKeyConfig() { }

        /// <summary>
        ///     Initializes a new instance of the <see cref="UnityTemplateKeyConfig" /> class.
        /// </summary>
        /// <param name="key">Template key.</param>
        /// <param name="value">Template value.</param>
        public UnityTemplateKeyConfig(string key, string value)
        {
            _key = key;
            _value = value;
        }

        /// <summary>Gets or sets the template key name.</summary>
        public string Key
        {
            get => _key;
            set => _key = value;
        }

        /// <summary>Gets or sets the template value.</summary>
        public string Value
        {
            get => _value;
            set => _value = value;
        }
    }

    /// <summary>
    ///     MonoBehaviour wrapper for Convai Narrative Design integration.
    ///     Add this component to a GameObject to configure narrative sections and template keys in the Inspector.
    /// </summary>
    /// <remarks>
    ///     This component:
    ///     - Provides Unity-specific event configuration via UnitySectionEventConfig
    ///     - Forwards the character's <see cref="IConvaiNarrativeDesign" /> section changes to Unity Events
    ///     - Supports auto-fetching and syncing sections from the backend
    /// </remarks>
    [AddComponentMenu("Convai/Narrative Design Manager")]
    public class ConvaiNarrativeDesignManager : MonoBehaviour, IConvaiModule, IInjectable<IConvaiSceneServices>
    {
        [Tooltip(
            "The Convai character to send narrative commands to. If not set, will try to find one on the same GameObject.")]
        [RequireInterface(typeof(IConvaiCharacterAgent))]
        [SerializeField]
        private MonoBehaviour _characterComponent;

        [Header("Narrative Sections")]
        [Tooltip("Section event configurations. Each section can have Unity Events for start/end.")]
        [SerializeField]
        private List<UnitySectionEventConfig> _sectionConfigs = new();

        [Tooltip("Template keys for dynamic placeholder resolution in narrative objectives.")]
        [SerializeField]
        private List<UnityTemplateKeyConfig> _templateKeys = new();

        [Header("Sync Status")] [Tooltip("Whether a fetch operation is currently in progress.")] [SerializeField]
        private bool _isFetching;

        [Tooltip("Timestamp of the last successful sync.")] [SerializeField]
        private string _lastSyncTime;

        [Tooltip("Character ID from the last successful sync.")] [SerializeField]
        private string _lastSyncedCharacterId;

        [Tooltip("Character reference, including its selected version, from the last successful sync.")] [SerializeField]
        private string _lastSyncedCharacterReference;

        [Tooltip("Error message from the last fetch attempt, if any.")] [SerializeField]
        private string _lastFetchError;

        private ICredentialProvider _credentialProvider;
        private IConvaiNarrativeDesign _subscribedNarrativeDesign;

        /// <summary>
        ///     Gets the section event configurations for Inspector display.
        /// </summary>
        public IReadOnlyList<UnitySectionEventConfig> SectionConfigs => _sectionConfigs;

        /// <summary>
        ///     Gets the template keys for Inspector display.
        /// </summary>
        public IReadOnlyList<UnityTemplateKeyConfig> TemplateKeyConfigs => _templateKeys;

        /// <summary>
        ///     Gets the current section ID.
        /// </summary>
        public string CurrentSectionID => Character?.NarrativeDesign?.CurrentSectionId ?? string.Empty;

        /// <summary>
        ///     Gets the current section data including behavior tree information.
        /// </summary>
        public NarrativeSectionData CurrentSectionData => Character?.NarrativeDesign?.CurrentSectionData;

        /// <summary>
        ///     Event invoked when any narrative section changes.
        /// </summary>
        public UnityEvent<string> OnAnySectionChanged => _onAnySectionChanged;

        /// <summary>
        ///     Event invoked when full section data is received.
        /// </summary>
        public UnityEvent<NarrativeSectionData> OnSectionDataReceived => _onSectionDataReceived;

        /// <summary>
        ///     Event invoked when sections are synced from the backend.
        /// </summary>
        public UnityEvent<SectionSyncResult> OnSectionsSynced => _onSectionsSynced;

        /// <summary>
        ///     Whether a fetch operation is currently in progress.
        /// </summary>
        public bool IsFetching => _isFetching;

        /// <summary>
        ///     Timestamp of the last successful sync.
        /// </summary>
        public string LastSyncTime => _lastSyncTime;

        /// <summary>
        ///     Character ID from the last successful sync.
        /// </summary>
        public string LastSyncedCharacterId => _lastSyncedCharacterId;

        /// <summary>Character reference, including its selected version, from the last successful sync.</summary>
        public string LastSyncedCharacterReference => _lastSyncedCharacterReference;

        /// <summary>
        ///     Error message from the last fetch attempt, if any.
        /// </summary>
        public string LastFetchError => _lastFetchError;

        /// <summary>
        ///     Gets the character component reference.
        /// </summary>
        public MonoBehaviour CharacterComponent => _characterComponent;

        /// <summary>
        ///     Gets the character agent interface.
        /// </summary>
        public IConvaiCharacterAgent Character { get; private set; }

        /// <summary>
        ///     Gets the count of active (non-orphaned) sections.
        /// </summary>
        public int ActiveSectionCount
        {
            get
            {
                int count = 0;
                foreach (UnitySectionEventConfig config in _sectionConfigs)
                {
                    if (!config.IsOrphaned)
                        count++;
                }

                return count;
            }
        }

        /// <summary>
        ///     Gets the count of orphaned sections.
        /// </summary>
        public int OrphanedSectionCount
        {
            get
            {
                int count = 0;
                foreach (UnitySectionEventConfig config in _sectionConfigs)
                {
                    if (config.IsOrphaned)
                        count++;
                }

                return count;
            }
        }

        private ConvaiManager _registeredManager;

        private void Awake()
        {
            ConvaiSceneComponents.Register(this);
            if (_characterComponent == null) _characterComponent = GetComponent<MonoBehaviour>();

            Character = _characterComponent as IConvaiCharacterAgent;
        }

        private void OnEnable() => SubscribeToCharacter();

        private void Start() => SendInspectorTemplateKeys();

        private void OnDisable() => UnsubscribeFromCharacter();

        private void OnDestroy()
        {
            ConvaiSceneComponents.Unregister(this);
            if (_registeredManager != null) _registeredManager.UnregisterModule(this);
            _registeredManager = null;
            UnsubscribeFromCharacter();
        }

        // Registered from Awake to OnDestroy, not OnEnable to OnDisable, so module registration keeps its lifetime.
        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services)
        {
            ConvaiManager manager = services.Manager;
            if (_registeredManager == manager) return;

            if (_registeredManager != null) _registeredManager.UnregisterModule(this);
            _registeredManager = manager;
            if (manager != null) manager.RegisterModule(this);
        }

        #region Editor Helpers

        private void OnValidate()
        {
            if (_characterComponent == null)
            {
                MonoBehaviour[] components = GetComponents<MonoBehaviour>();
                foreach (MonoBehaviour mb in components)
                {
                    if (mb is IConvaiCharacterAgent && mb != this)
                    {
                        _characterComponent = mb;
                        break;
                    }
                }
            }
        }

        #endregion

        /// <summary>
        ///     Sets the character whose section changes this manager forwards and whose template keys it sends.
        /// </summary>
        /// <param name="character">The character agent to use.</param>
        public void SetCharacter(IConvaiCharacterAgent character)
        {
            UnsubscribeFromCharacter();
            Character = character;
            if (character is MonoBehaviour mb) _characterComponent = mb;
            if (isActiveAndEnabled) SubscribeToCharacter();
            if (character != null) SendInspectorTemplateKeys();
        }

        private void SubscribeToCharacter()
        {
            if (_subscribedNarrativeDesign != null) return;

            _subscribedNarrativeDesign = Character?.NarrativeDesign;
            if (_subscribedNarrativeDesign == null) return;

            _subscribedNarrativeDesign.OnSectionChanged += HandleSectionChanged;
            _subscribedNarrativeDesign.OnSectionDataReceived += HandleSectionDataReceived;
        }

        private void UnsubscribeFromCharacter()
        {
            if (_subscribedNarrativeDesign == null) return;

            _subscribedNarrativeDesign.OnSectionChanged -= HandleSectionChanged;
            _subscribedNarrativeDesign.OnSectionDataReceived -= HandleSectionDataReceived;
            _subscribedNarrativeDesign = null;
        }

        private void HandleSectionDataReceived(NarrativeSectionData sectionData)
        {
            _onAnySectionChanged?.Invoke(sectionData.SectionId);
            _onSectionDataReceived?.Invoke(sectionData);
        }

        private void HandleSectionChanged(string previousSectionId, string newSectionId)
        {
            ConvaiLogger.Debug(
                $"Section transition: Previous={previousSectionId ?? "(none)"} → New={newSectionId ?? "(none)"}",
                LogCategory.Narrative);

            if (!string.IsNullOrEmpty(previousSectionId))
            {
                UnitySectionEventConfig prevConfig = FindSectionConfig(previousSectionId);
                if (prevConfig != null)
                {
                    ConvaiLogger.Debug(
                        $"Invoking OnSectionEnd for '{prevConfig.SectionName}' ({previousSectionId})",
                        LogCategory.Narrative);
                    prevConfig.OnSectionEnd?.Invoke();
                }
                else
                {
                    ConvaiLogger.Warning(
                        $"No config found for previous section: {previousSectionId}",
                        LogCategory.Narrative);
                }
            }

            if (!string.IsNullOrEmpty(newSectionId))
            {
                UnitySectionEventConfig newConfig = FindSectionConfig(newSectionId);
                if (newConfig != null)
                {
                    ConvaiLogger.Debug(
                        $"Invoking OnSectionStart for '{newConfig.SectionName}' ({newSectionId})",
                        LogCategory.Narrative);
                    newConfig.OnSectionStart?.Invoke();
                }
                else
                {
                    ConvaiLogger.Warning(
                        $"No config found for new section: {newSectionId}. " +
                        $"Available sections: {string.Join(", ", GetSectionIds())}", LogCategory.Narrative);
                }
            }
        }

        /// <summary>
        ///     Gets all configured section IDs for debugging purposes.
        /// </summary>
        private IEnumerable<string> GetSectionIds()
        {
            foreach (UnitySectionEventConfig config in _sectionConfigs) yield return config.SectionId;
        }

        /// <summary>
        ///     Finds a section config by ID.
        /// </summary>
        /// <param name="sectionId">The section ID.</param>
        /// <returns>The config if found, null otherwise.</returns>
        public UnitySectionEventConfig FindSectionConfig(string sectionId) => string.IsNullOrEmpty(sectionId)
            ? null
            : _sectionConfigs.Find(c => c.SectionId == sectionId);

        #region IConvaiModule Implementation

        /// <inheritdoc />
        public string ModuleId => "convai.narrative";

        /// <inheritdoc />
        public string DisplayName => "Narrative Design";

        /// <inheritdoc />
        public IReadOnlyList<string> RequiredModules => Array.Empty<string>();

        /// <inheritdoc />
        public bool IsActive => enabled && isActiveAndEnabled;

        /// <inheritdoc />
        public ValueTask RegisterAsync(IModuleContext context, CancellationToken ct = default) => default;

        /// <inheritdoc />
        public ValueTask StartAsync(IModuleContext context, CancellationToken ct = default)
        {
            _credentialProvider = context?.Credentials;
            return default;
        }

        /// <inheritdoc />
        public ValueTask PauseAsync(RuntimePauseReason reason, CancellationToken ct = default) => default;

        /// <inheritdoc />
        public ValueTask ResumeAsync(CancellationToken ct = default) => default;

        /// <inheritdoc />
        public ValueTask StopAsync(CancellationToken ct = default) => default;

        #endregion

        [Tooltip("Invoked when any narrative section changes. Receives the section ID.")]
        [SerializeField]
        private UnityEvent<string> _onAnySectionChanged = new();

        [Tooltip("Invoked when full section data is received (includes BT data).")] [SerializeField]
        private UnityEvent<NarrativeSectionData> _onSectionDataReceived = new();

        [Tooltip("Invoked when sections are synced from the backend.")] [SerializeField]
        private UnityEvent<SectionSyncResult> _onSectionsSynced = new();

        #region Public API

        /// <summary>
        ///     Sends the inspector template keys through the character's <c>NarrativeDesign</c>. The manager calls this
        ///     on Start and after <see cref="SetCharacter" />; call it again to re-send edited keys.
        /// </summary>
        public void SendTemplateKeysUpdate()
        {
            var keys = new Dictionary<string, string>();
            foreach (UnityTemplateKeyConfig key in _templateKeys)
            {
                if (!string.IsNullOrWhiteSpace(key.Key))
                    keys[key.Key] = key.Value ?? string.Empty;
            }

            if (keys.Count == 0)
            {
                ConvaiLogger.Warning("No template keys to send.", LogCategory.Narrative);
                return;
            }

            IConvaiNarrativeDesign narrativeDesign = Character?.NarrativeDesign;
            if (narrativeDesign == null)
            {
                ConvaiLogger.Warning("Cannot send template keys: no character assigned.", LogCategory.Narrative);
                return;
            }

            narrativeDesign.SetTemplateKeys(keys);
        }

        // The automatic send stays quiet when the inspector list has no named key.
        private void SendInspectorTemplateKeys()
        {
            if (_templateKeys.Exists(k => !string.IsNullOrWhiteSpace(k.Key))) SendTemplateKeysUpdate();
        }

        #endregion

        #region Fetch and Sync

        /// <summary>
        ///     Fetches sections from the backend and syncs them with the local list.
        ///     This method preserves user-configured Unity Events while updating section data.
        /// </summary>
        /// <param name="useDraft">Whether to select an accessible draft for a bare character ID, for authoring.</param>
        /// <param name="apiKey">
        ///     Optional API key. If null, the project settings key is used, or for published reads the runtime
        ///     credential provider's.
        /// </param>
        /// <returns>Sync result describing changes applied to the local config list.</returns>
        public IConvaiOperation<SectionSyncResult> FetchAndSyncFromBackendAsync(bool useDraft = false,
            string apiKey = null) =>
            ConvaiOperation<SectionSyncResult>.FromTask(FetchAndSyncCoreAsync(useDraft, apiKey));

        private async Task<SectionSyncResult> FetchAndSyncCoreAsync(bool useDraft, string apiKey)
        {
            if (_isFetching)
            {
                ConvaiLogger.Warning("Fetch already in progress.",
                    LogCategory.Narrative);
                return new SectionSyncResult { Success = false, Error = "Fetch already in progress." };
            }

            _isFetching = true;
            _lastFetchError = null;

            try
            {
                string characterId = GetCharacterId();
                if (string.IsNullOrEmpty(characterId))
                {
                    _lastFetchError = "No character assigned or character has no ID.";
                    ConvaiLogger.Error(_lastFetchError, LogCategory.Narrative);
                    return new SectionSyncResult { Success = false, Error = _lastFetchError };
                }
                string characterReference = GetCharacterReadReference();
                NarrativeDesignDataService service = useDraft
                    ? NarrativeDesignDataService.ForAuthoring(
                        (Character ?? _characterComponent as IConvaiCharacterAgent) is ICharacterVersionSource)
                    : NarrativeDesignDataService.ForRuntime(_credentialProvider);
                NarrativeFetchResult<List<NarrativeSectionInfo>> result =
                    await service.FetchSectionsAsync(characterReference,
                        string.IsNullOrWhiteSpace(apiKey) ? null : apiKey);

                if (result.Success)
                {
                    if (!string.Equals(characterReference, GetCharacterReadReference(), StringComparison.Ordinal))
                    {
                        _lastFetchError = "Character version selection changed during fetch. Sync again to refresh sections.";
                        return new SectionSyncResult { Success = false, Error = _lastFetchError };
                    }
                    SectionSyncResult syncResult = SyncSectionConfigs(result.Data);

                    _lastSyncTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    _lastSyncedCharacterId = characterId;
                    _lastSyncedCharacterReference = characterReference;
                    _lastFetchError = null;

                    ConvaiLogger.Debug($"{syncResult}", LogCategory.Narrative);

                    _onSectionsSynced?.Invoke(syncResult);

                    return syncResult;
                }
                else
                {
                    _lastFetchError = result.Error;
                    ConvaiLogger.Error($"Fetch failed: {result.Error}",
                        LogCategory.Narrative);

                    return new SectionSyncResult { Success = false, Error = result.Error };
                }
            }
            catch (Exception ex)
            {
                _lastFetchError = ex.Message;
                ConvaiLogger.Error($"Fetch exception: {ex.Message}",
                    LogCategory.Narrative);

                return new SectionSyncResult { Success = false, Error = ex.Message };
            }
            finally
            {
                _isFetching = false;
            }
        }

        /// <summary>
        ///     Syncs the Unity section configs with backend data.
        ///     Preserves Unity Event configurations while updating section metadata.
        /// </summary>
        private SectionSyncResult SyncSectionConfigs(List<NarrativeSectionInfo> backendSections)
        {
            if (backendSections == null) return new SectionSyncResult { Error = "Backend sections list is null." };

            int updated = 0;
            int added = 0;
            int orphaned = 0;
            int reactivated = 0;

            var backendIds = new HashSet<string>();
            foreach (NarrativeSectionInfo bs in backendSections)
            {
                if (!string.IsNullOrEmpty(bs.SectionId))
                    backendIds.Add(bs.SectionId);
            }

            foreach (UnitySectionEventConfig config in _sectionConfigs)
            {
                if (string.IsNullOrEmpty(config.SectionId)) continue;

                NarrativeSectionInfo? backendMatch = null;
                foreach (NarrativeSectionInfo bs in backendSections)
                {
                    if (bs.SectionId == config.SectionId)
                    {
                        backendMatch = bs;
                        break;
                    }
                }

                if (backendMatch != null)
                {
                    if (config.SectionName != backendMatch.Value.SectionName)
                    {
                        config.UpdateName(backendMatch.Value.SectionName);
                        updated++;
                    }

                    if (config.IsOrphaned)
                    {
                        config.SetOrphaned(false);
                        reactivated++;
                    }
                }
                else
                {
                    if (!config.IsOrphaned)
                    {
                        config.SetOrphaned(true);
                        orphaned++;
                    }
                }
            }

            foreach (NarrativeSectionInfo backendSection in backendSections)
            {
                if (string.IsNullOrEmpty(backendSection.SectionId)) continue;

                UnitySectionEventConfig existing = FindSectionConfig(backendSection.SectionId);
                if (existing == null)
                {
                    _sectionConfigs.Add(new UnitySectionEventConfig(backendSection.SectionId,
                        backendSection.SectionName));
                    added++;
                }
            }

            return new SectionSyncResult
            {
                Success = true,
                SectionsUpdated = updated,
                SectionsAdded = added,
                SectionsOrphaned = orphaned,
                SectionsReactivated = reactivated
            };
        }

        /// <summary>
        ///     Gets the character ID from the assigned character.
        /// </summary>
        /// <returns>The character ID, or null if not available.</returns>
        public string GetCharacterId()
        {
            if (Character != null) return Character.CharacterId;

            return _characterComponent is IConvaiCharacterAgent agent ? agent.CharacterId : null;
        }

        /// <summary>Gets the selected request reference, retaining bare IDs for custom character sources.</summary>
        public string GetCharacterReadReference() =>
            NarrativeDesignDataService.GetCharacterReadReference(Character ?? _characterComponent as IConvaiCharacterAgent);

        /// <summary>
        ///     Clears the last fetch error.
        /// </summary>
        public void ClearFetchError() => _lastFetchError = null;

        /// <summary>
        ///     Clears all section configurations.
        ///     Used when switching to a different character to remove sections from the previous character.
        /// </summary>
        public void ClearAllSectionConfigs()
        {
            _sectionConfigs.Clear();
            _lastSyncedCharacterId = null;
            _lastSyncedCharacterReference = null;
            _lastSyncTime = null;
            ConvaiLogger.Debug("All section configurations cleared.",
                LogCategory.Narrative);
        }

        #endregion
    }
}
