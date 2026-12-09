using Convai.Editor.Diagnostics;
using Convai.Editor.Settings.Services;
using Convai.Editor.UI;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Settings.Views
{
    /// <summary>
    ///     Credentials section: runtime authentication mode, API key entry with validation,
    ///     auth-token endpoint configuration, and service environment selection.
    /// </summary>
    internal sealed class CredentialsSectionView : ConvaiSettingsSection
    {
        private static readonly GUIContent AuthModeLabel = new(
            "Auth Mode",
            "API Key is intended for local development. Auth Token removes the account key from Auth Token builds.");

        private static readonly GUIContent ApiKeyLabel = new("API Key", "Your Convai dashboard API key.");
        private static readonly GUIContent ShowButton = new("Show");
        private static readonly GUIContent HideButton = new("Hide");
        private static readonly GUIContent ValidateButton = new("Validate & Save");
        private static readonly GUIContent ClearButton = new("Clear", "Remove the saved API key from this project.");

        private static readonly GUIContent EndpointLabel = new(
            "Token Endpoint URL",
            "HTTPS URL on your backend that returns a short-lived Convai auth token. HTTP is allowed only for loopback development.");

        private static readonly GUIContent MethodLabel =
            new("HTTP Method", "HTTP method used when requesting a token from your backend.");

        private static readonly GUIContent ResponseFieldLabel =
            new("Token Response Field", "JSON response field containing the token. Defaults to apiAuthToken.");

        private static readonly GUIContent HeadersLabel = new(
            "Request Headers",
            "Optional static headers sent to the token endpoint. Use a code provider for per-player session headers.");

        private static readonly GUIContent EnvironmentLabel =
            new("Environment",
                "Convai service environment. Production is the live service. Preview runs release candidates " +
                "against production data. Staging is a separate test stack with its own data. Custom takes raw URLs.");

        private static readonly GUIContent WorkspaceLabel =
            new("Character Workspace ID", "Optional Workspace UUID for Character and Narrative reads.");

        private static readonly GUIContent ServerUrlLabel =
            new("Realtime Server URL", "Realtime server used by every room connect request in this project.");

        private static readonly GUIContent RestBaseUrlLabel =
            new("REST Base URL", "REST API base URL. Empty uses the production URL.");

        private static readonly GUIContent CharacterApiUrlLabel = new(
            "Character API Base URL",
            "Base URL for character and narrative design requests. Empty uses the production URL.");

        private readonly SerializedProperty _authModeProperty;
        private readonly SerializedProperty _authTokenEndpointUrlProperty;
        private readonly SerializedProperty _authTokenHeadersProperty;
        private readonly SerializedProperty _authTokenHttpMethodProperty;
        private readonly SerializedProperty _authTokenResponseFieldProperty;
        private readonly SerializedProperty _environmentProperty;
        private readonly SerializedProperty _serverUrlProperty;
        private readonly SerializedProperty _customRestBaseUrlProperty;
        private string _apiKeyInput = string.Empty;
        private ConvaiSetupFinding _badge;
        private bool _validating;
        private bool _showApiKey;

        public CredentialsSectionView(ConvaiSettingsViewContext context)
            : base(context, "Credentials", Glyphs.Identity)
        {
            _authModeProperty = context.Settings.FindProperty("_authMode");
            _authTokenEndpointUrlProperty = context.Settings.FindProperty("_authTokenEndpointUrl");
            _authTokenHttpMethodProperty = context.Settings.FindProperty("_authTokenHttpMethod");
            _authTokenResponseFieldProperty = context.Settings.FindProperty("_authTokenResponseField");
            _authTokenHeadersProperty = context.Settings.FindProperty("_authTokenHeaders");
            _environmentProperty = context.Settings.FindProperty("_apiEnvironment");
            _serverUrlProperty = context.Settings.FindProperty("_serverUrl");
            _customRestBaseUrlProperty = context.Settings.FindProperty("_customRestBaseUrl");

            Context.CredentialsChanged += RefreshFromSettings;
        }

        public override void Activate() => OnShown();

        internal override void OnShown()
        {
            if (!HasValidSettings) return;

            ApiKeyValidationService.SavedKeyChecked += OnSavedKeyChecked;
            RefreshFromSettings();
        }

        public override void Deactivate() => OnClosed();

        internal override void OnClosed()
        {
            ApiKeyValidationService.SavedKeyChecked -= OnSavedKeyChecked;
            Context.Validation.CancelPending();
        }

        protected override void DrawBody()
        {
            Theme.InfoBox(
                "How Players Authenticate",
                "Choose how shipped players authenticate. API Key mode reads the project key locally. " +
                "Auth Token mode obtains a short-lived credential from your backend whenever a room connection starts.");

            SerializedObject settings = Context.Settings;

            // Every stored field here feeds the credential configuration, so any edit cancels an
            // in-flight validation and tells the Convai Home window the credentials changed.
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(_authModeProperty, AuthModeLabel);

            if (CurrentAuthMode == ConvaiAuthMode.AuthToken)
                DrawAuthTokenGroup();
            else
                DrawApiKeyGroup();

            // EnumPopup lists declaration order (Production, Preview, Staging, Custom); a PropertyField's
            // serialized names sort by value instead.
            _environmentProperty.intValue = (int)(ConvaiApiEnvironment)EditorGUILayout.EnumPopup(
                EnvironmentLabel, CurrentEnvironment);
            EditorGUILayout.PropertyField(settings.FindProperty("_characterWorkspaceId"), WorkspaceLabel);

            if (CurrentEnvironment == ConvaiApiEnvironment.Custom)
            {
                Theme.InfoBox(
                    "Custom Endpoints",
                    "Custom endpoints are active for this project. The Realtime Server URL below applies to every " +
                    "Room Manager; older scene-level URL values are ignored. Keep this only for local, dev slot, " +
                    "enterprise, or support-directed setups.");
                EditorGUILayout.PropertyField(_serverUrlProperty, ServerUrlLabel);
                EditorGUILayout.PropertyField(_customRestBaseUrlProperty, RestBaseUrlLabel);
                EditorGUILayout.PropertyField(settings.FindProperty("_customCharacterApiBaseUrl"), CharacterApiUrlLabel);
            }

            if (EditorGUI.EndChangeCheck())
                OnStoredCredentialConfigurationChanged();
        }

        private void DrawApiKeyGroup()
        {
            Theme.WarningBox(
                "Stored In The Project",
                "The key is stored obfuscated (not encrypted) in the project settings asset and is included in API Key builds.");

            // The key is typed into a local buffer, not the asset. Validate & Save and Clear store it
            // and notify on their own, so nothing here counts as an edit of the stored fields.
            using (new EditorGUI.ChangeCheckScope())
            {
                Rect keyRect = Theme.FieldWithActions(
                    _showApiKey ? HideButton : ShowButton, true, null, false, out int clicked);
                string input = _showApiKey
                    ? EditorGUI.TextField(keyRect, ApiKeyLabel, _apiKeyInput)
                    : EditorGUI.PasswordField(keyRect, ApiKeyLabel, _apiKeyInput);
                if (clicked == 0)
                    _showApiKey = !_showApiKey;
                if (input != _apiKeyInput)
                {
                    _apiKeyInput = input;
                    OnApiKeyInputChanged();
                }

                // Clear stays usable during a validation and cancels it; a second Validate is ignored.
                int pressed = Theme.GhostButtonRow(ValidateButton, ClearButton);
                if (pressed == 0) OnValidateClicked();
                else if (pressed == 1) OnClearClicked();

                GUI.changed = false;
            }

            if (_validating) Theme.CheckRow(Theme.StatusInfo, null, "API Key", "Validating…");
            else ConvaiSetupStatus.Row(_badge.Severity, _badge.Title, _badge.Message);
        }

        private void DrawAuthTokenGroup()
        {
            Theme.InfoBox(
                "Auth Token Endpoint",
                "The endpoint must return a short-lived Convai auth token. Keep the account API key only on your backend. " +
                "For player-specific authentication, register an IConvaiAuthTokenProvider before the first connection.");
            Theme.InfoBox(
                "Saved API Key",
                "Your saved API key remains available to Editor tools, but both stored key fields are cleared while an Auth Token player build is produced and restored afterwards.");

            EditorGUILayout.PropertyField(_authTokenEndpointUrlProperty, EndpointLabel);
            EditorGUILayout.PropertyField(_authTokenHttpMethodProperty, MethodLabel);
            EditorGUILayout.PropertyField(_authTokenResponseFieldProperty, ResponseFieldLabel);
            EditorGUILayout.PropertyField(_authTokenHeadersProperty, HeadersLabel, true);
        }

        protected override bool ConfirmReset() => ConvaiEditorFeedback.Confirm(
            "Reset Credentials?",
            "Clear the saved API key and auth-token configuration, then restore API Key mode and Production endpoint defaults?",
            "Reset");

        protected override void ResetToDefaults()
        {
            Context.Validation.CancelPending();
            _apiKeyInput = string.Empty;
            Context.Settings.FindProperty("_apiKeyObfuscated").stringValue = string.Empty;
            _authModeProperty.enumValueIndex = (int)ConvaiAuthMode.ApiKey;
            _authTokenEndpointUrlProperty.stringValue = string.Empty;
            _authTokenHttpMethodProperty.enumValueIndex = 0;
            _authTokenResponseFieldProperty.stringValue = "apiAuthToken";
            _authTokenHeadersProperty.ClearArray();
            Context.Settings.FindProperty("_characterWorkspaceId").stringValue = string.Empty;
            Context.Settings.FindProperty("_customCharacterApiBaseUrl").stringValue = string.Empty;
            _environmentProperty.intValue = (int)ConvaiApiEnvironment.Production;
            _serverUrlProperty.stringValue = ConvaiSettings.DefaultCoreServerUrl;
            _customRestBaseUrlProperty.stringValue = string.Empty;
        }

        protected override void OnResetApplied()
        {
            Context.NotifyCredentialsChanged();
        }

        // intValue, not enumValueIndex: the enum's values are not in declaration order.
        private ConvaiApiEnvironment CurrentEnvironment =>
            (ConvaiApiEnvironment)_environmentProperty.intValue;

        private ConvaiAuthMode CurrentAuthMode =>
            (ConvaiAuthMode)_authModeProperty.enumValueIndex;

        private string CurrentCustomRestBaseUrl => _customRestBaseUrlProperty.stringValue;

        private void RefreshFromSettings()
        {
            if (!HasValidSettings) return;

            Context.Settings.Update();
            var settings = (ConvaiSettings)Context.Settings.targetObject;
            _apiKeyInput = settings.ApiKey ?? string.Empty;
            RefreshBadgeForCurrentInput();
            Repaint();
        }

        private void OnApiKeyInputChanged()
        {
            Context.Validation.CancelPending();
            RefreshBadgeForCurrentInput();
        }

        private void OnStoredCredentialConfigurationChanged()
        {
            // Applied before the notification, which re-reads the asset and would drop the edit.
            ApplyAndSave();
            Context.Validation.CancelPending();
            RefreshBadgeForCurrentInput();
            Context.NotifyCredentialsChanged();
        }

        private void RefreshBadgeForCurrentInput()
        {
            if (!HasValidSettings) return;

            string key = _apiKeyInput.Trim();
            if (string.IsNullOrEmpty(key))
            {
                _validating = false;
                _badge = ConvaiProjectSetupReport.ApiKeyFinding(false, null);
                return;
            }

            string customBase = CurrentEnvironment == ConvaiApiEnvironment.Custom
                ? CurrentCustomRestBaseUrl
                : string.Empty;
            if (ApiKeyValidationService.TryGetCachedResult(key, CurrentEnvironment, customBase,
                    out ApiKeyValidationResult cached))
            {
                DisplayValidationResult(cached);
                return;
            }

            // The saved key's validation expires; re-check it rather than asking for another click.
            _validating = Context.Validation.IsValidating ||
                (key == ((ConvaiSettings)Context.Settings.targetObject).ApiKey && ApiKeyValidationService.CheckSavedKeyIfStale());
            _badge = ConvaiProjectSetupReport.ApiKeyFinding(true, null);
        }

        private void OnSavedKeyChecked()
        {
            // A Validate click in flight owns the badge until its own result arrives.
            if (Context.Validation.IsValidating) return;

            RefreshBadgeForCurrentInput();
            Repaint();
        }

        private void OnValidateClicked()
        {
            if (!HasValidSettings || Context.Validation.IsValidating) return;

            string key = _apiKeyInput.Trim();
            if (string.IsNullOrEmpty(key))
            {
                _validating = false;
                _badge = ConvaiProjectSetupReport.ApiKeyFinding(false, null);
                return;
            }

            ConvaiApiEnvironment environment = CurrentEnvironment;
            string customBase = environment == ConvaiApiEnvironment.Custom ? CurrentCustomRestBaseUrl : string.Empty;

            _validating = true;

            Context.Validation.Validate(key, environment, customBase, result =>
            {
                Repaint();
                if (!HasValidSettings) return;

                if (result.IsValid)
                {
                    var settings = (ConvaiSettings)Context.Settings.targetObject;
                    settings.SetApiKey(key);
                    EditorUtility.SetDirty(settings);
                    Context.Settings.Update();
                    Context.RequestSave();
                    Context.NotifyCredentialsChanged();
                }

                // A definitive rejection also updates the cached verdict for the existing saved key.
                if (!result.IsValid && result.IsDefinitive && key == ((ConvaiSettings)Context.Settings.targetObject).ApiKey)
                    Context.NotifyCredentialsChanged();

                DisplayValidationResult(result);
            });
        }

        private void DisplayValidationResult(ApiKeyValidationResult result)
        {
            _validating = false;
            _badge = ConvaiProjectSetupReport.ApiKeyFinding(true, result);
        }

        private void OnClearClicked()
        {
            if (!HasValidSettings) return;

            Context.Validation.CancelPending();
            _apiKeyInput = string.Empty;

            var settings = (ConvaiSettings)Context.Settings.targetObject;
            settings.SetApiKey(string.Empty);
            EditorUtility.SetDirty(settings);
            Context.Settings.Update();
            Context.RequestSave();
            Context.NotifyCredentialsChanged();
            RefreshBadgeForCurrentInput();
        }
    }
}
