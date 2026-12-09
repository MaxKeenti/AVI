using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;

namespace Convai.Runtime.SceneMetadata
{
    /// <summary>
    ///     Static registry that efficiently tracks all ConvaiWorldObject components in the scene.
    ///     Provides high-performance metadata collection without expensive FindObjectsOfType calls.
    /// </summary>
    public static class ConvaiWorldObjectRegistry
    {
        private static readonly HashSet<ConvaiWorldObject> _registeredMetadata = new();
        private static readonly object _lock = new();

        /// <summary>
        ///     Total number of registered metadata components
        /// </summary>
        public static int Count
        {
            get
            {
                lock (_lock) return _registeredMetadata.Count;
            }
        }

        /// <summary>
        ///     Registers a metadata component with the registry
        /// </summary>
        /// <param name="metadata">The metadata component to register</param>
        public static void RegisterMetadata(ConvaiWorldObject metadata)
        {
            if (metadata == null)
            {
                ConvaiLogger.Warning("Attempted to register null metadata", LogCategory.SDK);
                return;
            }

            bool registered = false;
            lock (_lock)
            {
                registered = _registeredMetadata.Add(metadata);
            }

            if (registered)
            {
                ConvaiLogger.Debug(
                    $"Registered metadata for '{metadata.ObjectName}' on {metadata.gameObject.name}",
                    LogCategory.SDK);
                MarkSceneMetadataDirty();
            }
        }

        /// <summary>
        ///     Unregisters a metadata component from the registry
        /// </summary>
        /// <param name="metadata">The metadata component to unregister</param>
        public static void UnregisterMetadata(ConvaiWorldObject metadata)
        {
            if (metadata == null) return;

            bool unregistered = false;
            lock (_lock)
            {
                unregistered = _registeredMetadata.Remove(metadata);
            }

            if (unregistered)
            {
                ConvaiLogger.Debug(
                    $"Unregistered metadata for '{metadata.ObjectName}' on {metadata.gameObject.name}",
                    LogCategory.SDK);
                MarkSceneMetadataDirty();
            }
        }

        /// <summary>
        ///     Gets all registered metadata components
        /// </summary>
        /// <returns>Array of all registered metadata components</returns>
        public static ConvaiWorldObject[] GetAllMetadata()
        {
            lock (_lock) return _registeredMetadata.ToArray();
        }

        /// <summary>Replaces <paramref name="results" /> with all registered components, without allocating.</summary>
        internal static void CopyAllMetadata(List<ConvaiWorldObject> results)
        {
            results.Clear();
            lock (_lock)
                foreach (ConvaiWorldObject metadata in _registeredMetadata)
                    results.Add(metadata);
        }

        /// <summary>
        ///     Gets all valid metadata components (those that should be included and have valid data)
        /// </summary>
        /// <returns>Array of valid metadata components</returns>
        public static ConvaiWorldObject[] GetValidMetadata()
        {
            lock (_lock)
            {
                return _registeredMetadata
                    .Where(m => m != null && m.IncludeInMetadata && m.IsValid && ConvaiSceneObjectProjection.Include(m))
                    .ToArray();
            }
        }

        /// <summary>
        ///     Gets all metadata as SceneMetadata objects for RTVI messaging
        /// </summary>
        /// <returns>List of SceneMetadata objects</returns>
        public static List<Protocol.Messages.SceneMetadata> GetSceneMetadataList()
        {
            ConvaiWorldObject[] validMetadata = GetValidMetadata();
            List<Protocol.Messages.SceneMetadata> sceneMetadataList = new(validMetadata.Length);

            foreach (ConvaiWorldObject metadata in validMetadata)
            {
                try
                {
                    sceneMetadataList.Add(metadata.ToSceneMetadata());
                }
                catch (Exception ex)
                {
                    ConvaiLogger.Error(
                        $"Failed to convert metadata for '{metadata.ObjectName}': {ex.Message}",
                        LogCategory.SDK);
                }
            }

            return sceneMetadataList;
        }

        /// <summary>
        ///     Clears all registered metadata (useful for testing or scene cleanup)
        /// </summary>
        public static void Clear()
        {
            lock (_lock)
            {
                int count = _registeredMetadata.Count;
                _registeredMetadata.Clear();
                ConvaiLogger.Debug($"Cleared {count} registered metadata components",
                    LogCategory.SDK);
            }
        }

        internal static void MarkSceneMetadataDirty() =>
            ConvaiWorldObjectUtility.ForEachCharacter(character => character.MarkPendingSceneMetadataSync());
    }
}
