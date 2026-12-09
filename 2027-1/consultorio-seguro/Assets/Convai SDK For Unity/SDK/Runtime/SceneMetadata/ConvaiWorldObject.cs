using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Logging;
using Convai.Runtime.Room;
using UnityEngine;

namespace Convai.Runtime.SceneMetadata
{
    /// <summary>
    ///     UE-style world object surface: descriptive metadata for scene grounding plus optional
    ///     tracked properties that feed character dynamic context.
    /// </summary>
    [AddComponentMenu("Convai/World Object")]
    public class ConvaiWorldObject : MonoBehaviour
    {
        public const int MaxNameLength = 64;
        public const int MaxDescriptionLength = 320;
        [SerializeField, ConvaiInspectorSection("Settings")]
        [Tooltip("Publish current spatial facts through the existing Dynamic Context polling loop.")]
        private bool _includeSpatialContext;
        [SerializeField, ConvaiInspectorSection("Settings")]
        [Tooltip("Allow the gaze system to use this physical object as a target.")]
        private bool _gazeEnabled = true;
        public bool IncludeSpatialContext { get => _includeSpatialContext; set => _includeSpatialContext = value; }
        public bool GazeEnabled { get => _gazeEnabled; set => _gazeEnabled = value; }
        [Tooltip("Display name for this object that will be sent to the AI")]
        [SerializeField]
        [ConvaiInspectorSection("Object Metadata")]
        private string _objectName = "";

        [Tooltip("Description of this object that will be sent to the AI")] [TextArea(2, 4)] [SerializeField]
        [ConvaiInspectorSection("Object Metadata")]
        private string _objectDescription = "";

        [Tooltip("Whether this object's metadata should be included in scene metadata collection")]
        [SerializeField]
        [ConvaiInspectorSection("Settings")]
        private bool _includeInMetadata = true;

        [Tooltip("Runtime properties exposed to all characters as dynamic context state keys.")]
        [SerializeField]
        [ConvaiInspectorSection("Tracked Properties")]
        private List<ConvaiTrackedContextProperty> _trackedProperties = new();

        // Runtime-only: a serialized copy (e.g. values pasted from Play Mode) would block registration.
        [NonSerialized] private bool _isRegistered;
        // The name the tracked-state keys in _trackedValueCache were built with.
        [NonSerialized] private string _trackedStateName;

        private readonly Dictionary<string, string> _trackedValueCache = new(StringComparer.Ordinal);

        /// <summary>
        ///     The display name for this object
        /// </summary>
        public string ObjectName
        {
            get => _objectName;
            set
            {
                if (_objectName == value) return;

                _objectName = value;
                RetireTrackedStateIfRenamed();
                MarkMetadataDirtyIfRegistered();
                ConvaiSceneObjectProjection.NotifyChanged();
            }
        }

        /// <summary>
        ///     The description for this object
        /// </summary>
        public string ObjectDescription
        {
            get => _objectDescription;
            set
            {
                if (_objectDescription == value) return;

                _objectDescription = value;
                MarkMetadataDirtyIfRegistered();
                ConvaiSceneObjectProjection.NotifyChanged();
            }
        }

        /// <summary>
        ///     Whether this object should be included in metadata collection
        /// </summary>
        public bool IncludeInMetadata
        {
            get => _includeInMetadata;
            set
            {
                if (_includeInMetadata == value) return;

                _includeInMetadata = value;
                MarkMetadataDirtyIfRegistered();
            }
        }

        /// <summary>
        ///     Whether this component is currently registered with the metadata registry
        /// </summary>
        public bool IsRegistered => _isRegistered;

        /// <summary>
        ///     Whether this metadata is valid (has required fields)
        /// </summary>
        public bool IsValid => !string.IsNullOrWhiteSpace(_objectName);

        private void OnEnable() => RegisterWithRegistry();

        private void OnDisable() => UnregisterFromRegistry();

        private void OnDestroy() => UnregisterFromRegistry();

        private void OnValidate()
        {
            if (string.IsNullOrWhiteSpace(_objectName) && gameObject != null) _objectName = gameObject.name;

            List<string> errors = GetValidationErrors();
            if (errors.Count > 0)
            {
                ConvaiLogger.Warning(
                    $"Validation errors on {gameObject.name}: {string.Join(", ", errors)}",
                    LogCategory.SDK);
            }

            // Inspector and Undo edits bypass the setters; in Play Mode, do what they do.
            if (!_isRegistered) return;
            RetireTrackedStateIfRenamed();
            SeedMissingTrackedProperties();
            MarkMetadataDirtyIfRegistered();
            ConvaiSceneObjectProjection.NotifyChanged();
        }

        /// <summary>
        ///     Updates one tracked property and fans the change out to all connected characters.
        /// </summary>
        public void SetTrackedPropertyValue(
            string propertyName,
            string value,
            ConvaiRespondMode reaction = ConvaiRespondMode.Silent) =>
            SetTrackedPropertyValue(propertyName, value, reaction, ConvaiWorldObjectUtility.ResolveAgentRegistry());

        internal void SetTrackedPropertyValue(
            string propertyName,
            string value,
            ConvaiRespondMode reaction,
            IAgentRegistry agentRegistry)
        {
            if (!TryValidateTrackedPropertyName(propertyName) || value == null) return;

            TrySetTrackedValue(BuildStateKey(propertyName), value, reaction, agentRegistry);
        }

        /// <summary>
        ///     Seeds tracked property values onto one character, typically at session start.
        /// </summary>
        internal void SeedTrackedStateOntoCharacter(ConvaiCharacter character)
        {
            if (character == null || !IsValid || _trackedProperties == null) return;

            for (int i = 0; i < _trackedProperties.Count; i++)
            {
                ConvaiTrackedContextProperty property = _trackedProperties[i];
                if (property == null || string.IsNullOrWhiteSpace(property.PropertyName)) continue;

                string stateKey = BuildStateKey(property.PropertyName);
                string value = _trackedValueCache.TryGetValue(stateKey, out string cachedValue)
                    ? cachedValue
                    : property.InitialValue;

                _trackedValueCache[stateKey] = value;
                character.DynamicContext.SetState(stateKey, value, ConvaiRespondMode.Silent);
            }
        }

        /// <summary>
        ///     Builds the dynamic-context state key for a tracked property on this object.
        /// </summary>
        public string BuildStateKey(string propertyName) => $"{ObjectName?.Trim()}.{propertyName?.Trim()}";

        /// <summary>
        ///     Validates the metadata and returns any validation errors
        /// </summary>
        /// <returns>List of validation error messages, empty if valid</returns>
        public List<string> GetValidationErrors()
        {
            List<string> errors = new();

            if (string.IsNullOrWhiteSpace(_objectName)) errors.Add("Object Name is required");

            if ((_objectName?.Length ?? 0) > MaxNameLength) errors.Add($"Object Name should be {MaxNameLength} characters or less");

            if ((_objectDescription?.Length ?? 0) > MaxDescriptionLength)
                errors.Add($"Object Description should be {MaxDescriptionLength} characters or less");

            return errors;
        }

        /// <summary>
        ///     Creates a SceneMetadata object from this component's data
        /// </summary>
        /// <returns>SceneMetadata object for RTVI messaging</returns>
        public Protocol.Messages.SceneMetadata ToSceneMetadata() =>
            new() { Name = _objectName?.Trim(), Description = _objectDescription ?? string.Empty };

        private void RegisterWithRegistry()
        {
            if (_isRegistered) return;

            ConvaiWorldObjectRegistry.RegisterMetadata(this);
            _isRegistered = true;
            InitializeTrackedValueCache();
            ConvaiWorldObjectPollDriver.EnsureStarted();
            NotifyCharactersAfterRegistration();
        }

        // Tracked state lives under "<name>.<property>": a rename removes the old keys from every character and sends
        // the cached values again under the new ones, plus the initial value of any declared property with none.
        // Registration rebuilds the cache, so an unregistered object only clears it.
        private void RetireTrackedStateIfRenamed()
        {
            if (_trackedStateName == _objectName) return;

            string oldPrefix = $"{_trackedStateName?.Trim()}.";
            _trackedStateName = _objectName;
            RemoveTrackedStateFromAllCharacters();

            List<KeyValuePair<string, string>> values = new(_trackedValueCache);
            _trackedValueCache.Clear();
            if (!_isRegistered) return;

            foreach (KeyValuePair<string, string> entry in values)
                if (entry.Key.StartsWith(oldPrefix, StringComparison.Ordinal))
                    _trackedValueCache[BuildStateKey(entry.Key.Substring(oldPrefix.Length))] = entry.Value;

            if (IsValid)
                ConvaiWorldObjectUtility.ForEachCharacter(character =>
                {
                    foreach (KeyValuePair<string, string> entry in _trackedValueCache)
                        character.DynamicContext.SetState(entry.Key, entry.Value, ConvaiRespondMode.Silent);
                });

            SeedMissingTrackedProperties();
        }

        // A declared property with no value yet, such as one added in the Inspector during Play, starts at its
        // initial value on every character.
        private void SeedMissingTrackedProperties()
        {
            if (!IsValid || _trackedProperties == null) return;

            for (int i = 0; i < _trackedProperties.Count; i++)
            {
                ConvaiTrackedContextProperty property = _trackedProperties[i];
                if (property == null || string.IsNullOrWhiteSpace(property.PropertyName)) continue;

                string stateKey = BuildStateKey(property.PropertyName);
                if (_trackedValueCache.ContainsKey(stateKey)) continue;

                string value = property.InitialValue;
                _trackedValueCache[stateKey] = value;
                ConvaiWorldObjectUtility.ForEachCharacter(character =>
                    character.DynamicContext.SetState(stateKey, value, ConvaiRespondMode.Silent));
            }
        }

        private void UnregisterFromRegistry()
        {
            if (!_isRegistered) return;

            RemoveTrackedStateFromAllCharacters();
            ConvaiWorldObjectRegistry.UnregisterMetadata(this);
            _isRegistered = false;
            ConvaiWorldObjectPollDriver.StopIfIdle();
        }

        private void InitializeTrackedValueCache()
        {
            _trackedValueCache.Clear();
            _trackedStateName = _objectName;
            if (_trackedProperties == null) return;

            for (int i = 0; i < _trackedProperties.Count; i++)
            {
                ConvaiTrackedContextProperty property = _trackedProperties[i];
                if (property == null || string.IsNullOrWhiteSpace(property.PropertyName)) continue;

                string stateKey = BuildStateKey(property.PropertyName);
                _trackedValueCache[stateKey] = property.InitialValue;
            }
        }

        private void NotifyCharactersAfterRegistration() =>
            ConvaiWorldObjectUtility.ForEachCharacter(character =>
            {
                SeedTrackedStateOntoCharacter(character);
                character.MarkPendingSceneMetadataSync();
            });

        private bool TrySetTrackedValue(
            string stateKey,
            string value,
            ConvaiRespondMode reaction,
            IAgentRegistry agentRegistry)
        {
            if (_trackedValueCache.TryGetValue(stateKey, out string existingValue) && existingValue == value)
                return false;

            _trackedValueCache[stateKey] = value;
            BroadcastStateToCharacters(agentRegistry, stateKey, value, reaction);
            return true;
        }

        private static void BroadcastStateToCharacters(
            IAgentRegistry agentRegistry,
            string stateKey,
            string value,
            ConvaiRespondMode reaction)
        {
            if (agentRegistry?.Characters == null) return;

            // When the room's policy broadcasts object state, the server decides who speaks: every member learns the
            // state silently, and one scene-event lets those who want to react do so.
            GroupConversationSession group = reaction == ConvaiRespondMode.Silent
                ? null
                : ConvaiCharacter.GroupConversationBroadcastFor(GroupConversationCommand.ObjectState);
            ConvaiRespondMode memberReaction = group != null ? ConvaiRespondMode.Silent : reaction;

            ConvaiWorldObjectUtility.ForEachCharacter(agentRegistry,
                character => character.DynamicContext.SetState(stateKey, value, memberReaction));

            if (group != null) _ = SendSceneEventAsync(group, $"{stateKey} is now {value}.");
        }

        private static async Task SendSceneEventAsync(GroupConversationSession group, string text)
        {
            try
            {
                ServerCommandResult result = await group.SendSceneEventAsync(text, volunteer: true);
                // Before the group conversation starts, the session has already warned.
                if (result.Status != ServerCommandStatus.Succeeded && result.Reason != "conversation_not_started")
                    ConvaiLogger.Warning($"[ConvaiWorldObject] scene-event {result.Status}: {result.Reason}",
                        LogCategory.SDK);
            }
            catch (Exception ex)
            {
                ConvaiLogger.Warning($"[ConvaiWorldObject] scene-event was not sent: {ex.GetType().Name}.",
                    LogCategory.SDK);
            }
        }

        private void RemoveTrackedStateFromAllCharacters() =>
            ConvaiWorldObjectUtility.ForEachCharacter(character =>
            {
                foreach (string stateKey in _trackedValueCache.Keys)
                    character.DynamicContext.RemoveState(stateKey);
            });

        private static bool TryValidateTrackedPropertyName(string propertyName) =>
            !string.IsNullOrWhiteSpace(propertyName);

        private void MarkMetadataDirtyIfRegistered()
        {
            if (_isRegistered)
                ConvaiWorldObjectRegistry.MarkSceneMetadataDirty();
        }
    }
}
