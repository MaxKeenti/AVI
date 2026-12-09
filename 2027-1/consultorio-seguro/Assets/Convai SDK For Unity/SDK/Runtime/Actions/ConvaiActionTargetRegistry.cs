using System;
using System.Collections.Generic;
using Convai.Shared.Actions;

namespace Convai.Runtime.Actions
{
    /// <summary>
    ///     Per-character registry of explicitly-registered runtime action targets (see
    ///     <see cref="ConvaiCharacterActions" />). Holds only entries added through
    ///     <c>RegisterObject</c>/<c>RegisterCharacter</c> — targets contributed by an enabled
    ///     <see cref="ConvaiActionTarget" /> component are polled separately from its own static
    ///     active list and are not stored here. Duplicate names are allowed as separate instances so
    ///     the resolution ladder can disambiguate by nearest-instance.
    /// </summary>
    /// <remarks>
    ///     <see cref="Changed" /> fires on every mutation (add/remove/availability) so anything that
    ///     needs to react to the target set changing can subscribe, without this registry needing to
    ///     know about the network layer.
    /// </remarks>
    internal sealed class ConvaiActionTargetRegistry
    {
        private readonly List<ConvaiActionObjectDefinition> _objects = new();
        private readonly List<ConvaiActionCharacterDefinition> _characters = new();

        /// <summary>Raised after every add/remove/availability mutation.</summary>
        internal event Action Changed;

        /// <summary>Live object entries in registration order.</summary>
        internal IReadOnlyList<ConvaiActionObjectDefinition> Objects => _objects;

        /// <summary>Live character entries in registration order.</summary>
        internal IReadOnlyList<ConvaiActionCharacterDefinition> Characters => _characters;

        internal void Add(ConvaiActionObjectDefinition entry)
        {
            if (entry == null) return;
            _objects.Add(entry);
            RaiseChanged();
        }

        internal void Add(ConvaiActionCharacterDefinition entry)
        {
            if (entry == null) return;
            _characters.Add(entry);
            RaiseChanged();
        }

        /// <summary>
        ///     Removes every entry whose name matches (case-insensitive), regardless of how many
        ///     duplicate-named instances were registered. Returns the number removed.
        /// </summary>
        internal int RemoveAllNamed(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0;

            int removed =
                _objects.RemoveAll(entry => entry != null && string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)) +
                _characters.RemoveAll(entry => entry != null && string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
            if (removed > 0) RaiseChanged();
            return removed;
        }

        /// <summary>Lets an owner outside the registry (availability overlays) raise Changed explicitly.</summary>
        internal void NotifyChanged() => RaiseChanged();

        private void RaiseChanged() => Changed?.Invoke();
    }
}
