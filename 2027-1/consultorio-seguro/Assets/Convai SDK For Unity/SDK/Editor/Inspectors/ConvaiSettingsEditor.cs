using Convai.Editor.UI;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.ConfigurationWindow;
using Convai.Editor.Inspectors.Framework;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai inspector for the <see cref="ConvaiSettings" /> asset — the project-wide defaults
    ///     every Convai scene starts from: which Convai service to talk to, how audio behaves, how much
    ///     the SDK logs, and which optional systems are on.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Most people should never open this asset. Project Settings &gt; Convai SDK edits the
    ///         same values with validation, an API-key field that does not show the key, and a setup
    ///         health check — so the purpose strip here points there rather than pretending this is
    ///         the intended route.
    ///     </para>
    ///     <para>
    ///         This inspector deliberately shows exactly the fields the default one showed, which
    ///         excludes the stored API key. Narrowing it further would strip a working escape hatch
    ///         from anyone who scripts against the asset or is debugging a project whose settings page
    ///         will not open.
    ///     </para>
    /// </remarks>
    [CustomEditor(typeof(ConvaiSettings))]
    internal sealed class ConvaiSettingsEditor : ConvaiInspectorEditor
    {
        private const string OpenSettingsButton = "Open Settings";

        // Two field names ran past the label column; the tooltips are the fields' own.
        private static readonly GUIContent CustomCharacterApiUrlLabel = new(
            "Custom Character API URL",
            "Overrides the Character API URL when the environment is Custom.");

        private static readonly GUIContent MicrophoneDeviceIdLabel = new(
            "Microphone Device ID", "Default microphone device ID. Empty = system default device.");

        protected override GUIContent FieldLabel(string fieldName) => fieldName switch
        {
            "_customCharacterApiBaseUrl" => CustomCharacterApiUrlLabel,
            "_defaultMicrophoneDeviceId" => MicrophoneDeviceIdLabel,
            _ => null
        };

        protected override string Title => "Convai SDK";

        protected override string Subtitle => "Project-wide defaults";

        protected override string Purpose =>
            "The defaults every Convai scene in this project starts from. " + ConvaiEditorMenu.SettingsPage + " " +
            "edits the same values with validation and a safer credentials field — prefer it over " +
            "editing this asset by hand.";

        protected override string EditorStateHostId => "ConvaiSettingsEditor";

        /// <summary>
        ///     Reports whether the selected auth mode is configured, which is the one thing about this
        ///     asset that can stop every Convai scene from working.
        /// </summary>
        /// <remarks>
        ///     Never prints or logs the key — a credential that reaches the screen reaches screenshots
        ///     and bug reports with it.
        /// </remarks>
        protected override ConvaiChipFacts? ChipFacts =>
            SetupFacts(true, HasValidAuthConfig ? ConvaiModuleFindingSeverity.Ok : ConvaiModuleFindingSeverity.Error);

        private bool HasValidAuthConfig => ((ConvaiSettings)target).HasValidAuthConfig;

        protected override void DrawHeaderExtras()
        {
            if (HasValidAuthConfig)
                return;

            ConvaiEditorTheme.WarningBox(
                "Credentials Not Set Up",
                "Convai characters cannot connect until this project has an API key, or an auth-token " +
                "endpoint in Auth Token mode. Set them up in " + ConvaiEditorMenu.SettingsPage + ", which " +
                "stores the key without ever showing it back.",
                OpenSettingsButton,
                OpenSettingsWindow);
        }

        /// <summary>
        ///     Opens the settings window on the next editor tick.
        /// </summary>
        /// <remarks>
        ///     Deferred because this runs from a button inside a layout scope, and anything that opens
        ///     a window or a dialog from there corrupts the surrounding layout for the rest of the
        ///     session.
        /// </remarks>
        private static void OpenSettingsWindow() =>
            EditorApplication.delayCall += ConvaiConfigurationWindowEditor.OpenSettingsWindow;
    }
}
