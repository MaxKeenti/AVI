using System.Collections.Generic;
using System.Text;
using Convai.Domain.Logging;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using Convai.Editor.Utilities;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.Logging;
using Convai.Runtime.Room;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;

namespace Convai.Editor
{
    /// <summary>
    ///     Editor wizard for setting up required Convai SDK components in a scene.
    ///     Provides menu items to add missing components and validate scene setup.
    /// </summary>
    public static class ConvaiSetupWizard
    {
        /// <summary>
        ///     Adds all required Convai SDK components to the scene if they are missing.
        /// </summary>
        [MenuItem(ConvaiEditorMenu.AddRequiredComponents, false, ConvaiEditorMenu.AddRequiredComponentsPriority)]
        public static void SetupRequiredComponents()
        {
            ConvaiSceneSetupApi.BootstrapResult bootstrap = ConvaiSceneSetupApi.BootstrapScene();
            bool addedAny = bootstrap.AddedManager || bootstrap.AddedRoomManager;

            if (addedAny)
            {
                ConvaiEditorFeedback.Report(
                    "Scene Setup Complete",
                    "Required Convai SDK components have been added to the scene.\n\n" +
                    "Next steps:\n" +
                    "1. Configure your API key in " + ConvaiEditorMenu.SettingsPage + ".\n\n" +
                    "2. Select each character and use " + ConvaiEditorMenu.AddComponentPath(typeof(ConvaiCharacter)) + ".\n\n" +
                    "3. Select your player and use " + ConvaiEditorMenu.AddComponentPath(typeof(ConvaiPlayer)) + ".");
            }
            else
            {
                ConvaiEditorFeedback.Report(
                    "Scene Already Set Up",
                    "All required components are already in the scene!\n\n" +
                    "Your scene has:\n" +
                    $"{Glyphs.Status.Ok} Convai Manager\n" +
                    $"{Glyphs.Status.Ok} Room Manager");
            }
        }

        /// <summary>
        ///     Validates the current scene setup and reports any issues.
        /// </summary>
        [MenuItem(ConvaiEditorMenu.ValidateSceneSetup, false, ConvaiEditorMenu.ValidateSceneSetupPriority)]
        public static void ValidateSceneSetup()
        {
            // Offered before the report, and as a button rather than a sentence: this one is fixable
            // in place, and the alternative is a NullReferenceException on scene open that names
            // TextMeshPro and never mentions the missing import.
            if (!ConvaiTextMeshProEssentials.AreImported) OfferTextMeshProEssentialsImport();

            List<ConvaiSetupFinding> rows = ConvaiProjectSetupReport.Everything();
            var message = new StringBuilder(ConvaiProjectSetupReport.Verdict(rows));
            AppendGroup(ConvaiModuleFindingSeverity.Error);
            AppendGroup(ConvaiModuleFindingSeverity.Warning);
            int count = ConvaiObjectFind.All<ConvaiCharacter>(FindObjectsInactive.Exclude).Length;
            message.Append($"\n\nFound {count} Convai Character(s) in the scene.");

            ConvaiModuleFindingSeverity worst = ConvaiSetupStatus.Worst(rows);
            string title = worst switch
            {
                ConvaiModuleFindingSeverity.Error => "Setup Blocked",
                ConvaiModuleFindingSeverity.Warning => "Setup Ready With Warnings",
                _ => "Setup Ready"
            };
            string detail = message.ToString();
            ConvaiEditorFeedback.Report(title, detail);
            string log = "[Convai Validation] " + detail;
            if (worst == ConvaiModuleFindingSeverity.Error) ConvaiLogger.Error(log, LogCategory.Editor);
            else if (worst == ConvaiModuleFindingSeverity.Warning) ConvaiLogger.Warning(log, LogCategory.Editor);
            else ConvaiLogger.Debug(log, LogCategory.Editor);

            void AppendGroup(ConvaiModuleFindingSeverity severity)
            {
                bool first = true;
                foreach (ConvaiSetupFinding row in rows)
                {
                    if (row.Severity != severity) continue;
                    if (first) message.Append("\n\n").Append(ConvaiSetupStatus.Word(severity));
                    first = false;
                    message.Append("\n• ").Append(row.Title).Append(": ").Append(row.Message);
                }
            }
        }

        /// <summary>
        ///     Prompts to import TextMesh Pro's Essential Resources, which Convai's shipped UI
        ///     prefabs and font assets depend on and which Unity only unpacks on request.
        /// </summary>
        private static void OfferTextMeshProEssentialsImport()
        {
            bool importNow = ConvaiEditorFeedback.Confirm(
                "Import TextMesh Pro Resources?",
                "Convai's UI prefabs and fonts use TextMesh Pro, whose runtime shaders and default " +
                "font are imported per project rather than shipped in a package.\n\n" +
                "Without them, opening a scene that contains Convai UI throws a " +
                "NullReferenceException inside TextMeshPro.\n\n" +
                "Import them now?",
                "Import",
                "Not Now");

            if (!importNow) return;

            if (ConvaiTextMeshProEssentials.TryImport()) return;

            // The importer is a Unity menu item, so it can move. Say what to do rather than
            // reporting a success that did not happen.
            ConvaiLogger.Warning(
                "[Convai Setup] Could not start TextMesh Pro's importer automatically. " +
                ConvaiTextMeshProEssentials.ImportInstruction,
                LogCategory.Editor);
        }

        /// <summary>
        ///     Opens the Convai SDK documentation in a browser.
        /// </summary>
        /// <remarks>
        ///     Lives on the <c>Convai</c> menu rather than under <c>GameObject</c>: the GameObject
        ///     menu creates and configures objects in the open scene, and a documentation link is
        ///     neither. The two entries that remain under <c>GameObject/Convai</c> do act on the
        ///     scene, which is why they stayed.
        /// </remarks>
        [MenuItem(ConvaiEditorMenu.Documentation, false, ConvaiEditorMenu.DocumentationPriority)]
        public static void OpenDocumentation() =>
            UnityEngine.Application.OpenURL(ConvaiEditorLinks.DocsUnitySdkUrl);
    }
}
