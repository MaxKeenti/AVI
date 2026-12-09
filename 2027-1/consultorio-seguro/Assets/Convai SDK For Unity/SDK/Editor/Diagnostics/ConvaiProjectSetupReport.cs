using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Settings.Services;
using Convai.Editor.Utilities;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using UnityEditor;

namespace Convai.Editor.Diagnostics
{
    /// <summary>
    ///     Project and scene setup checks shared by the SDK’s editor tools.
    ///     Complements the scene-level checks in <see cref="ConvaiSceneSetupApi.ValidateCurrentScene" />.
    /// </summary>
    internal static class ConvaiProjectSetupReport
    {
        private const string SettingsAssetPath = "Assets/Resources/ConvaiSettings.asset";
        private const string DefaultMicUsageDescription = "Convai uses the microphone so players can speak with AI characters.";

        /// <summary>Builds the project checks followed by the scene checks.</summary>
        internal static List<ConvaiSetupFinding> Everything()
        {
            ApiKeyValidationService.CheckSavedKeyIfStale();
            var items = new List<ConvaiSetupFinding>
            {
                CheckSettingsAsset(),
                CheckCredentials(),
                CheckAppleMicrophoneUsageDescription(),
                CheckIosPrepareForRecording(),
                CheckAndroidMicrophonePermission()
            };

            AddInputHandlingWarning(items);
            items.AddRange(CheckDefineDrift());
            AddPlatformCaveats(items);
            items.AddRange(ConvaiSceneSetupApi.ValidateCurrentScene().Findings);
            return items;
        }

        /// <summary>The saved credentials and the current scene findings, in display order.</summary>
        internal static List<ConvaiSetupFinding> CredentialsAndScene()
        {
            ApiKeyValidationService.CheckSavedKeyIfStale();
            var rows = new List<ConvaiSetupFinding> { CheckCredentials() };
            rows.AddRange(ConvaiSceneSetupApi.ValidateCurrentScene().Findings);
            return rows;
        }

        /// <summary>Reads the saved project's current authentication mode and credentials status.</summary>
        internal static ConvaiSetupFinding CheckCredentials()
        {
            var settings = ConvaiSettings.Instance;
            if (settings == null)
                return new ConvaiSetupFinding("api-key", ConvaiModuleFindingSeverity.Error, "API Key",
                    "Convai settings could not be loaded.", "Create", ConvaiSettings.EnsureSettingsAssetExists);

            if (settings.AuthMode == ConvaiAuthMode.AuthToken) return CheckAuthTokenConfiguration(settings);

            ApiKeyValidationResult? result = null;
            if (settings.HasApiKey && ApiKeyValidationService.TryGetCachedResult(settings.ApiKey,
                    settings.ApiEnvironment, settings.RestBaseUrlOverride, out ApiKeyValidationResult cached))
                result = cached;

            return ApiKeyFinding(settings.HasApiKey, result, settings);
        }

        /// <summary>Maps a key's presence and validation result to its shared editor finding.</summary>
        internal static ConvaiSetupFinding ApiKeyFinding(bool hasKey, ApiKeyValidationResult? result) =>
            ApiKeyFinding(hasKey, result, null);

        private static ConvaiSetupFinding ApiKeyFinding(bool hasKey, ApiKeyValidationResult? result, ConvaiSettings settings)
        {
            if (!hasKey)
                return ApiKeyRow(ConvaiModuleFindingSeverity.Error,
                    "Missing. Set it in Edit > Project Settings > Convai SDK.", settings: settings);
            if (!result.HasValue || !result.Value.IsDefinitive)
                return ApiKeyRow(ConvaiModuleFindingSeverity.Warning,
                    "Configured but not yet validated. Use Validate in Project Settings > Convai SDK > Credentials.");
            return result.Value.IsValid
                ? ApiKeyRow(ConvaiModuleFindingSeverity.Ok, "Configured and validated.")
                : ApiKeyRow(ConvaiModuleFindingSeverity.Error, $"Configured but failed validation: {result.Value.Message}",
                    settings: settings);
        }

        private static ConvaiSetupFinding CheckAuthTokenConfiguration(ConvaiSettings settings)
        {
            if (ConvaiSceneReadiness.AreCredentialsConfigured(settings))
            {
                return ApiKeyRow(
                    ConvaiModuleFindingSeverity.Ok,
                    "A runtime auth-token source is configured. The token will be resolved when a room connection starts.",
                    "Auth Token", settings);
            }

            if (!string.IsNullOrWhiteSpace(settings.AuthTokenEndpointUrl))
            {
                return ApiKeyRow(
                    ConvaiModuleFindingSeverity.Error,
                    "The token endpoint URL is invalid. Use HTTPS, or HTTP only for loopback development, or register an IConvaiAuthTokenProvider before connecting.",
                    "Auth Token", settings);
            }

            return ApiKeyRow(
                ConvaiModuleFindingSeverity.Error,
                "No token endpoint is configured. Set one in Project Settings > Convai SDK > Credentials or register an IConvaiAuthTokenProvider before connecting.",
                "Auth Token", settings);
        }

        private static ConvaiSetupFinding ApiKeyRow(ConvaiModuleFindingSeverity severity, string message,
            string title = "API Key", ConvaiSettings settings = null) =>
            new("api-key", severity, title, message,
                locate: severity == ConvaiModuleFindingSeverity.Error ? settings : null,
                locateHint: severity == ConvaiModuleFindingSeverity.Error && settings != null ? "Credentials" : null);

        /// <summary>Summarizes the most severe project or scene check.</summary>
        internal static string Verdict(IReadOnlyList<ConvaiSetupFinding> checks) =>
            ConvaiSetupStatus.Worst(checks) switch
            {
                ConvaiModuleFindingSeverity.Error => "Something here stops a conversation from starting. Fix what is marked Blocked.",
                ConvaiModuleFindingSeverity.Warning => "Nothing stops a conversation, but some checks are worth a look.",
                _ => "Ready. You can test a conversation now."
            };

        // The Editor compiles with the same Active Input Handling as the player, so the define
        // is exact. No automated fix: changing the setting restarts the Editor.
        private static void AddInputHandlingWarning(List<ConvaiSetupFinding> items)
        {
#if !ENABLE_INPUT_SYSTEM
            items.Add(new ConvaiSetupFinding(
                "input-handling", ConvaiModuleFindingSeverity.Warning, "Active Input Handling",
                "Convai reads input through the Input System. Set Player Settings > Active Input Handling to Input System Package (New) or Both."));
#endif
        }

        private static ConvaiSetupFinding CheckSettingsAsset()
        {
            bool exists = AssetDatabase.LoadAssetAtPath<ConvaiSettings>(SettingsAssetPath) != null;
            if (exists)
            {
                return new ConvaiSetupFinding(
                    "settings-asset", ConvaiModuleFindingSeverity.Ok, "Settings Asset",
                    $"Present at {SettingsAssetPath}.");
            }

            return new ConvaiSetupFinding(
                "settings-asset", ConvaiModuleFindingSeverity.Error, "Settings Asset",
                $"Missing at {SettingsAssetPath}. Runtime code cannot load project defaults.",
                "Create",
                ConvaiSettings.EnsureSettingsAssetExists);
        }

        private static ConvaiSetupFinding CheckAppleMicrophoneUsageDescription()
        {
            bool configured = !string.IsNullOrWhiteSpace(PlayerSettings.iOS.microphoneUsageDescription);
            return new ConvaiSetupFinding(
                "apple-mic-usage",
                configured ? ConvaiModuleFindingSeverity.Ok : ConvaiModuleFindingSeverity.Warning,
                "macOS / iOS Microphone Usage Description",
                configured ? "Set in Player Settings." : "Click Set Up before building for macOS or iOS.",
                "Set Up",
                () =>
                {
                    Undo.RecordObject(Unsupported.GetSerializedAssetInterfaceSingleton("PlayerSettings"),
                        "Set Up Microphone Usage Description");
                    PlayerSettings.iOS.microphoneUsageDescription = DefaultMicUsageDescription;
                });
        }

        private static ConvaiSetupFinding CheckIosPrepareForRecording()
        {
            if (!IosPlayerSettings.TryGetPrepareForRecording(out bool enabled))
            {
                return new ConvaiSetupFinding(
                    "ios-prepare-recording", ConvaiModuleFindingSeverity.Warning, "Prepare iOS for Recording",
                    "Unavailable in this Unity version. Verify the iOS audio setting in Player Settings.");
            }

            if (enabled)
            {
                return new ConvaiSetupFinding(
                    "ios-prepare-recording", ConvaiModuleFindingSeverity.Ok, "Prepare iOS for Recording",
                    "Enabled for Convai microphone recording and speaker playback.");
            }

            return new ConvaiSetupFinding(
                "ios-prepare-recording", ConvaiModuleFindingSeverity.Warning, "Prepare iOS for Recording",
                "Disabled. Enable this for Convai microphone recording and speaker playback on iOS.",
                "Enable",
                () => IosPlayerSettings.TrySetPrepareForRecording(IosPlayerSettings.DefaultPrepareForRecording));
        }

        private static ConvaiSetupFinding CheckAndroidMicrophonePermission()
        {
            // Unity injects RECORD_AUDIO when Microphone APIs are referenced, but custom
            // manifests can strip it - there is no reliable editor-side check, so inform only.
            return new ConvaiSetupFinding(
                "android-mic-permission", ConvaiModuleFindingSeverity.Ok, "Android Microphone Permission",
                $"RECORD_AUDIO must be present in the merged manifest. See {ConvaiEditorLinks.DocsHomeUrl} if you use a custom manifest.");
        }

        private static IEnumerable<ConvaiSetupFinding> CheckDefineDrift()
        {
            foreach ((string symbol, string label, _) in ScriptingDefineToggleService.FeatureDefines)
            {
                IReadOnlyList<BuildTargetGroup> drifting = ScriptingDefineToggleService.GetDriftingGroups(symbol);
                if (drifting.Count == 0) continue;

                string symbolCopy = symbol;
                yield return new ConvaiSetupFinding(
                    $"define-drift-{symbol}", ConvaiModuleFindingSeverity.Warning, $"Define Drift: {label}",
                    $"{symbol} differs from the active build target on: {string.Join(", ", drifting)}.",
                    "Sync All",
                    () => ScriptingDefineToggleService.SyncToAllGroups(symbolCopy));
            }
        }

        private static void AddPlatformCaveats(List<ConvaiSetupFinding> items)
        {
            if (EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL)
            {
                items.Add(new ConvaiSetupFinding(
                    "webgl-caveats", ConvaiModuleFindingSeverity.Warning, "WebGL Platform",
                    "WebGL uses the browser transport path; microphone enumeration and some native features differ from desktop."));
            }
        }
    }

    /// <summary>
    ///     Accesses Unity's serialized iOS recording switch. Unity exposes this setting in the
    ///     Player Settings inspector but does not provide a public strongly typed API for it.
    /// </summary>
    internal static class IosPlayerSettings
    {
        internal const bool DefaultPrepareForRecording = true;

        private const string PlayerSettingsAssetPath = "ProjectSettings/ProjectSettings.asset";
        private const string PrepareForRecordingPropertyPath = "Prepare IOS For Recording";

        internal static bool TryGetPrepareForRecording(out bool enabled)
        {
            if (!TryFindPrepareForRecordingProperty(out _, out SerializedProperty property))
            {
                enabled = DefaultPrepareForRecording;
                return false;
            }

            enabled = property.boolValue;
            return true;
        }

        internal static bool TrySetPrepareForRecording(bool enabled)
        {
            if (!TryFindPrepareForRecordingProperty(out SerializedObject settings,
                    out SerializedProperty property))
                return false;

            if (property.boolValue == enabled) return true;

            property.boolValue = enabled;
            settings.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(settings.targetObject);
            return true;
        }

        private static bool TryFindPrepareForRecordingProperty(
            out SerializedObject settings,
            out SerializedProperty property)
        {
            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath(PlayerSettingsAssetPath);
            if (assets.Length == 0)
            {
                settings = null;
                property = null;
                return false;
            }

            settings = new SerializedObject(assets[0]);
            settings.Update();
            property = settings.FindProperty(PrepareForRecordingPropertyPath);
            return property != null && property.propertyType == SerializedPropertyType.Boolean;
        }
    }
}
