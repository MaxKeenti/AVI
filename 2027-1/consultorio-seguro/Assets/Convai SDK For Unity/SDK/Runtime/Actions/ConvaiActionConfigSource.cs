using System;
using System.Collections.Generic;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Actions;
using Convai.Runtime.Logging;
using Convai.Shared.Actions;
using UnityEngine;

namespace Convai.Runtime.Components
{
    /// <summary>
    ///     Explicit action affordance authoring surface for a <see cref="ConvaiCharacter" />.
    /// </summary>
    [AddComponentMenu("Convai/Convai Actions")]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(ConvaiCharacter))]
    public sealed class ConvaiActionConfigSource : MonoBehaviour
    {
        [Header("Action Definitions")]
        [SerializeField]
        [Tooltip("Typed action definitions that bind backend action names to executor components.")]
        private List<ConvaiActionDefinition> _definitions = new();

        [Header("Actionable Objects")]
        [SerializeField]
        [Tooltip("Explicit object targets the backend may use for action grounding.")]
        private List<ConvaiActionObjectDefinition> _objects = new();

        [Header("Actionable Characters")]
        [SerializeField]
        [Tooltip("Explicit character targets the backend may use for action grounding.")]
        private List<ConvaiActionCharacterDefinition> _characters = new();

        [Header("Initial Attention")]
        [SerializeField]
        [Tooltip("Optional initial object name to seed current_attention_object on connect.")]
        private string _initialAttentionObject;

        // No [Header]: drawn by the Actions inspector and the Actions Editor's Character Settings
        // mode inside their own styled sections — a Header decorator would render a second,
        // unstyled title there.
        [SerializeField]
        [Tooltip("Optional child object that holds this character's action behaviors, so the " +
                 "character's own inspector stays readable. Leave empty to keep behaviors on the " +
                 "character itself — Convai finds them either way. This only decides where newly " +
                 "added behaviors are created; it never changes how actions run.")]
        private Transform _behaviorHost;

        public IReadOnlyList<ConvaiActionDefinition> Definitions => _definitions;

        /// <summary>
        ///     The object that newly authored action behaviors are added to: the child assigned as this
        ///     character's action behaviors object, or the character itself when none is assigned.
        ///     Never null, and never an object outside this character.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Authoring-only: nothing in the runtime path reads it. Each action reaches its
        ///         behavior through its <see cref="ConvaiActionDefinition.Executor" /> reference, so
        ///         behaviors on the character and behaviors on a child both run identically, and a character can
        ///         sit half-way between the two layouts indefinitely without anything breaking.
        ///     </para>
        ///     <para>
        ///         Falls back to the character whenever the assigned object is not part of this
        ///         character — a behavior created on some unrelated object would never be found, so
        ///         this getter refuses to name one. <see cref="HasValidBehaviorHost" /> reports that
        ///         case for setup checks.
        ///     </para>
        /// </remarks>
        public GameObject BehaviorHost => IsUsableHost(_behaviorHost) ? _behaviorHost.gameObject : gameObject;

        /// <summary>
        ///     The child object assigned to hold this character's action behaviors, or null when
        ///     behaviors live on the character itself. Unlike <see cref="BehaviorHost" /> this returns
        ///     exactly what was authored, including an invalid assignment, so setup checks can report
        ///     the problem rather than silently paper over it.
        /// </summary>
        public Transform ConfiguredBehaviorHost => _behaviorHost;

        /// <summary>
        ///     False only when an action behaviors object has been assigned but is not this character
        ///     or one of its descendants. No assignment at all is a perfectly valid setup and reports
        ///     true.
        /// </summary>
        public bool HasValidBehaviorHost => _behaviorHost == null || IsUsableHost(_behaviorHost);

        /// <summary>
        ///     Tooling/test entry point that sets the object new action behaviors are added to. Pass
        ///     null to go back to adding them to the character. Callers own Undo recording and dirty
        ///     marking.
        /// </summary>
        internal void SetBehaviorHost(Transform behaviorHost) => _behaviorHost = behaviorHost;

        /// <summary>Whether <paramref name="host" /> is this character or something under it.</summary>
        private bool IsUsableHost(Transform host) => host != null && host.IsChildOf(transform);

        /// <summary>
        ///     Warns about an action behaviors object that is not part of this character. The value is
        ///     deliberately left as authored rather than cleared: silently discarding what someone
        ///     dragged in tells them nothing, and the setup checks and the Actions inspector both
        ///     surface it where it can actually be fixed.
        /// </summary>
        private void OnValidate()
        {
            if (HasValidBehaviorHost)
                return;

            ConvaiLogger.Warning(
                $"'{name}' names '{_behaviorHost.name}' as its action behaviors object, but that object " +
                "is not part of this Convai Character. New action behaviors will be added to the " +
                "character itself until this points at the character or one of its child objects.",
                LogCategory.Character);
        }

        public IReadOnlyList<ConvaiActionObjectDefinition> Objects => _objects;
        public IReadOnlyList<ConvaiActionCharacterDefinition> Characters => _characters;
        public string InitialAttentionObject => _initialAttentionObject;

        /// <summary>
        ///     Builds the wire-shaped action config sent to the backend at connect. Actions whose
        ///     authored <see cref="ConvaiActionDefinition.Enabled" /> flag is off are excluded, so
        ///     the Convai Character never learns about them.
        /// </summary>
        public ConvaiActionConfig BuildActionConfig() => BuildActionConfig(null);

        /// <summary>
        ///     Runtime variant of <see cref="BuildActionConfig()" /> that additionally applies
        ///     per-session availability overrides
        ///     (<see cref="ConvaiCharacterActions.SetActionAvailable" />) on top of the authored
        ///     <see cref="ConvaiActionDefinition.Enabled" /> flag — an override can both hide an
        ///     enabled action and restore a disabled one for the connect payload.
        /// </summary>
        internal ConvaiActionConfig BuildActionConfig(ConvaiCharacterActions runtimeAvailability)
        {
            IReadOnlyList<ConvaiActionDefinition> definitions =
                FilterAvailable(GetEffectiveDefinitions(requireExecutable: true), runtimeAvailability);
            if (definitions.Count == 0)
            {
                bool hasOrphanedTargets = (_objects?.Count ?? 0) > 0 ||
                                          (_characters?.Count ?? 0) > 0 ||
                                          !string.IsNullOrWhiteSpace(_initialAttentionObject);
                if (hasOrphanedTargets)
                {
                    ConvaiLogger.Warning(
                        $"'{name}' has action targets or initial attention but no valid action definitions. Omitting action_config.",
                        LogCategory.Character);
                }

                return null;
            }

            return BuildActionConfigCore(definitions);
        }

        /// <summary>
        ///     Builds the same merged config as <see cref="BuildActionConfig()" /> but never omits it
        ///     for having zero valid action definitions — used as the base for
        ///     <see cref="Convai.Runtime.Components.ConvaiCharacter" />'s internal runtime target
        ///     resolution (dispatcher target/parameter reference resolution), which must still find
        ///     authored/runtime-registered objects and characters even on a character whose actions
        ///     all live elsewhere (e.g. a pure "receiver"/"container" prop character). The
        ///     zero-definitions omission in <see cref="BuildActionConfig()" /> is specifically about
        ///     what gets sent to the backend as <c>action_config</c>, not about what this character's
        ///     own executors can resolve locally. Deliberately ignores action availability
        ///     (<see cref="ConvaiActionDefinition.Enabled" /> and runtime overrides): a disabled
        ///     action must stay locally resolvable so a stale backend command for it can be
        ///     identified and reported as unhandled instead of vanishing as unmatched.
        /// </summary>
        internal ConvaiActionConfig BuildRuntimeResolutionConfig() =>
            BuildActionConfigCore(GetEffectiveDefinitions(requireExecutable: true));

        /// <summary>
        ///     Drops definitions that are unavailable — session override
        ///     (<paramref name="runtimeAvailability" />, when supplied) over the authored
        ///     <see cref="ConvaiActionDefinition.Enabled" /> flag. Returns the input list unchanged
        ///     when nothing is filtered.
        /// </summary>
        private static IReadOnlyList<ConvaiActionDefinition> FilterAvailable(
            IReadOnlyList<ConvaiActionDefinition> definitions,
            ConvaiCharacterActions runtimeAvailability)
        {
            List<ConvaiActionDefinition> filtered = null;
            for (int i = 0; i < definitions.Count; i++)
            {
                ConvaiActionDefinition definition = definitions[i];
                if (ConvaiCharacterActions.IsDefinitionAvailable(definition, runtimeAvailability))
                {
                    filtered?.Add(definition);
                    continue;
                }

                if (filtered != null)
                    continue;

                filtered = new List<ConvaiActionDefinition>(definitions.Count);
                for (int kept = 0; kept < i; kept++)
                    filtered.Add(definitions[kept]);
            }

            return filtered ?? definitions;
        }

        private ConvaiActionConfig BuildActionConfigCore(IReadOnlyList<ConvaiActionDefinition> definitions)
        {
            var config = new ConvaiActionConfig();
            for (int i = 0; i < definitions.Count; i++)
                config.Actions.Add(definitions[i].ToActionConfigString());

            if (_objects != null)
            {
                foreach (ConvaiActionObjectDefinition actionObject in _objects)
                    config.Objects.Add(actionObject?.Clone() ?? new ConvaiActionObjectDefinition());
            }

            if (_characters != null)
            {
                foreach (ConvaiActionCharacterDefinition character in _characters)
                    config.Characters.Add(character?.Clone() ?? new ConvaiActionCharacterDefinition());
            }

            string initialAttentionObject = NormalizeName(_initialAttentionObject);
            if (!string.IsNullOrEmpty(initialAttentionObject))
            {
                if (TryFindObjectName(config.Objects, initialAttentionObject, out string resolvedObjectName))
                {
                    config.CurrentAttentionObject = resolvedObjectName;
                }
                else
                {
                    ConvaiLogger.Warning(
                        $"Initial attention object '{initialAttentionObject}' on '{name}' does not match any authored action object. Omitting current_attention_object.",
                        LogCategory.Character);
                }
            }

            return config;
        }

        /// <summary>
        ///     Replaces the inline action definitions, for authoring actions from code. The list is
        ///     copied and null means none. Takes effect at the next connect; change actions mid-session
        ///     through <see cref="ConvaiCharacter.Actions" />. In the Editor, callers own Undo
        ///     recording and dirty marking.
        /// </summary>
        public void SetDefinitions(IEnumerable<ConvaiActionDefinition> definitions) =>
            _definitions = definitions == null
                ? new List<ConvaiActionDefinition>()
                : new List<ConvaiActionDefinition>(definitions);

        /// <summary>
        ///     Replaces the authored action objects. Copies the list, treats null as none, and takes
        ///     effect at the next connect, like <see cref="SetDefinitions" />.
        /// </summary>
        public void SetObjects(IEnumerable<ConvaiActionObjectDefinition> objects) =>
            _objects = objects == null
                ? new List<ConvaiActionObjectDefinition>()
                : new List<ConvaiActionObjectDefinition>(objects);

        /// <summary>
        ///     Replaces the authored action characters. Copies the list, treats null as none, and
        ///     takes effect at the next connect, like <see cref="SetDefinitions" />.
        /// </summary>
        public void SetCharacters(IEnumerable<ConvaiActionCharacterDefinition> characters) =>
            _characters = characters == null
                ? new List<ConvaiActionCharacterDefinition>()
                : new List<ConvaiActionCharacterDefinition>(characters);

        /// <summary>
        ///     Sets the name of the authored action object the character attends to at connect. Null
        ///     or empty means none. Takes effect at the next connect, like <see cref="SetDefinitions" />.
        /// </summary>
        public void SetInitialAttentionObject(string objectName) =>
            _initialAttentionObject = objectName?.Trim() ?? string.Empty;

        /// <summary>
        ///     Builds the effective action definition list seen by the dispatcher, validator,
        ///     preview, and MCP tooling: clones of the inline <see cref="Definitions" />, the first
        ///     definition of each name winning. With <paramref name="requireExecutable" />, a
        ///     definition that can never run is dropped first, so it cannot take the name from a
        ///     usable duplicate further down.
        /// </summary>
        internal IReadOnlyList<ConvaiActionDefinition> GetEffectiveDefinitions(
            IReadOnlyList<string> allowedActionNames = null,
            bool requireExecutable = false) =>
            ConvaiActionDefinition.FilterAndClone(
                _definitions,
                allowedActionNames,
                actionName => ConvaiLogger.Warning(
                    $"Duplicate action definition '{actionName}' on '{name}'. Keeping the first definition only.",
                    LogCategory.Character),
                requireExecutable);

        /// <summary>
        ///     The authored definitions the runtime dispatcher can run, in the order
        ///     <see cref="GetEffectiveDefinitions" /> resolves them with <c>requireExecutable</c>:
        ///     definitions that can never run (no usable Executor) dropped before the
        ///     first definition of a name wins. Disabled definitions are included, because a
        ///     disabled definition still shadows a same-named one further down.
        /// </summary>
        /// <remarks>
        ///     Unlike <see cref="GetEffectiveDefinitions" />, this returns the authored instances
        ///     themselves; nothing is cloned, bound, logged or allocated. That is what lets an editor
        ///     diagnostic call it on every repaint. Callers must treat the results as read-only.
        /// </remarks>
        /// <param name="results">Cleared, then filled in effective order.</param>
        internal void CollectAuthoredDefinitions(List<ConvaiActionDefinition> results)
        {
            if (results == null)
                return;

            results.Clear();
            if (_definitions == null)
                return;

            for (int i = 0; i < _definitions.Count; i++)
            {
                ConvaiActionDefinition definition = _definitions[i];
                if (!ConvaiActionConfigValidator.IsExecutableDefinition(definition))
                    continue;

                string actionName = ConvaiActionDefinition.NormalizeActionName(definition.ActionName);
                if (string.IsNullOrEmpty(actionName) || ContainsActionName(results, actionName))
                    continue;

                results.Add(definition);
            }
        }

        private static bool ContainsActionName(List<ConvaiActionDefinition> definitions, string actionName)
        {
            for (int i = 0; i < definitions.Count; i++)
            {
                if (string.Equals(ConvaiActionDefinition.NormalizeActionName(definitions[i].ActionName), actionName,
                        StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static bool TryFindObjectName(
            IReadOnlyList<ConvaiActionObjectDefinition> objects,
            string objectName,
            out string resolvedObjectName)
        {
            resolvedObjectName = null;
            if (objects == null)
                return false;

            for (int i = 0; i < objects.Count; i++)
            {
                string candidateName = NormalizeName(objects[i]?.Name);
                if (string.IsNullOrEmpty(candidateName) ||
                    !string.Equals(candidateName, objectName, StringComparison.OrdinalIgnoreCase))
                    continue;

                resolvedObjectName = candidateName;
                return true;
            }

            return false;
        }

        private static string NormalizeName(string value) => ConvaiActionText.Normalize(value);
    }
}
