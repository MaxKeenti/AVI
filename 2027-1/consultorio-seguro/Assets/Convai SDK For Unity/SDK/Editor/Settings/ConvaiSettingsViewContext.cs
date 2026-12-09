using System;
using Convai.Editor.Settings.Services;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using UnityEditor;

namespace Convai.Editor.Settings
{
    /// <summary>
    ///     Shared state for one mounted set of settings section views.
    ///     The host owns the <see cref="SerializedObject" /> lifetime: it creates the
    ///     context on activate/attach and disposes it on deactivate/detach.
    /// </summary>
    public sealed class ConvaiSettingsViewContext : IDisposable
    {
        /// <summary>
        ///     Raised after any mounted context saves or clears credentials. The Convai Home window
        ///     listens so its API-key gated sections follow edits made in Project Settings.
        /// </summary>
        internal static event Action CredentialsChangedAnywhere;

        private bool _savePending;
        private bool _disposed;

        public ConvaiSettingsViewContext(SerializedObject settings)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            Validation = new ApiKeyValidationService();
            CredentialsChangedAnywhere += OnCredentialsChangedAnywhere;
        }

        /// <summary>Serialized view over <see cref="ConvaiSettings.Instance" />.</summary>
        public SerializedObject Settings { get; }

        /// <summary>Shared API key validation service for this mount.</summary>
        public ApiKeyValidationService Validation { get; }

        /// <summary>Raised after the API key is saved or cleared through the credentials view.</summary>
        public event Action CredentialsChanged;

        /// <summary>True once the context has been disposed by its host.</summary>
        public bool IsDisposed => _disposed;

        /// <summary>
        ///     Schedules a debounced settings-asset save so rapid edits
        ///     batch into a single disk write.
        /// </summary>
        public void RequestSave()
        {
            if (_savePending || _disposed) return;

            _savePending = true;
            EditorApplication.delayCall += FlushSave;
        }

        /// <summary>Notifies every mounted context and the Convai Home window that credentials changed.</summary>
        public void NotifyCredentialsChanged() => CredentialsChangedAnywhere?.Invoke();

        public void Dispose()
        {
            if (_disposed) return;

            _disposed = true;
            CredentialsChangedAnywhere -= OnCredentialsChangedAnywhere;
            EditorApplication.delayCall -= FlushSave;
            _savePending = false;
            SaveSettingsAsset();

            CredentialsChanged = null;
            Settings.Dispose();
        }

        private void OnCredentialsChangedAnywhere()
        {
            if (_disposed) return;

            Settings.Update();
            CredentialsChanged?.Invoke();
        }

        private void FlushSave()
        {
            if (!_savePending) return;

            _savePending = false;
            SaveSettingsAsset();
        }

        private void SaveSettingsAsset()
        {
            if (Settings.targetObject != null)
                AssetDatabase.SaveAssetIfDirty(Settings.targetObject);
        }
    }
}
