using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Convai.Editor.AI;
using Convai.Runtime.Components;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Diagnostics
{
    /// <summary>The character ID, scene manager and credentials checks shared by the inspector and Troubleshooter.</summary>
    [InitializeOnLoad]
    internal sealed class ConvaiCharacterSetupHealthProvider : IConvaiSetupHealthProvider
    {
        internal const string CharacterModuleId = "convai.character";

        private static readonly Regex GuidRegex = new(
            @"^[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12}$",
            RegexOptions.Compiled);

        static ConvaiCharacterSetupHealthProvider() =>
            ConvaiSetupHealthRegistry.Register(new ConvaiCharacterSetupHealthProvider());

        public string ModuleId => CharacterModuleId;
        public string DisplayName => "Convai Character";
        public int Order => 0;

        public bool AppliesTo(GameObject characterRoot) =>
            characterRoot != null && characterRoot.TryGetComponent<ConvaiCharacter>(out _);

        public ConvaiSetupHealthResult Inspect(GameObject characterRoot)
        {
            if (characterRoot == null || !characterRoot.TryGetComponent(out ConvaiCharacter character))
                return new ConvaiSetupHealthResult(ModuleId, DisplayName, ConvaiCapabilityReadiness.NotInstalled,
                    "No Convai Character on this object.", order: Order);

            var conflicts = new List<ConvaiCharacter>();
            ConvaiCharacterIdConflicts.FindOthersSharingId(character, conflicts);
            var findings = new List<ConvaiSetupFinding>(4);
            Evaluate(character, conflicts, ConvaiSceneReadiness.CheckSetupManager()?.Severity ?? ConvaiModuleFindingSeverity.Ok,
                ConvaiProjectSetupReport.CheckCredentials(), findings);
            foreach (ConvaiSetupFinding finding in findings)
                if (finding.Severity == ConvaiModuleFindingSeverity.Error)
                    return new ConvaiSetupHealthResult(ModuleId, DisplayName, ConvaiCapabilityReadiness.Blocked,
                        finding.Message, finding.Message, findings, Order);

            return new ConvaiSetupHealthResult(ModuleId, DisplayName, ConvaiCapabilityReadiness.Working,
                "Character ID, Convai Manager and credentials are in place.", findings: findings, order: Order);
        }

        /// <summary>Builds the checks from the caller's scene scans and credential finding.</summary>
        internal static void Evaluate(ConvaiCharacter character, IReadOnlyList<ConvaiCharacter> othersSharingId,
            ConvaiModuleFindingSeverity managerSeverity, in ConvaiSetupFinding credentials, List<ConvaiSetupFinding> into)
        {
            into.Clear();
            string idProblem = ValidateCharacterId(character.CharacterId);
            into.Add(new ConvaiSetupFinding("character.id",
                idProblem.Length == 0 ? ConvaiModuleFindingSeverity.Ok : ConvaiModuleFindingSeverity.Error,
                "Character ID", idProblem.Length == 0 ? "Set." : idProblem,
                locate: character, locateHint: "Convai Character → Character ID"));

            bool unique = othersSharingId.Count == 0;
            string uniqueMessage = "No other character in the loaded scenes uses it.";
            if (!unique)
            {
                string names = string.Join(", ", othersSharingId.Where(other => other != null)
                    .Select(other => $"'{other.gameObject.name}'"));
                uniqueMessage = $"Shared with {names}. The SDK keys ownership, participants and audio by " +
                    "Character ID, so the room routes both to whichever was registered first. Give this " +
                    "character its own ID from the Convai dashboard.";
            }

            into.Add(new ConvaiSetupFinding("character.id.unique",
                unique ? ConvaiModuleFindingSeverity.Ok : ConvaiModuleFindingSeverity.Error,
                "Unique ID", uniqueMessage, locate: character));
            bool managerReady = managerSeverity == ConvaiModuleFindingSeverity.Ok;
            into.Add(new ConvaiSetupFinding(ConvaiSceneSetupApi.ManagerMissingFindingId, managerSeverity,
                "Convai Manager", managerReady ? "In the scene." : "Add a Convai Manager so this character can connect.",
                fixLabel: managerReady ? null : "Add Convai Manager",
                fix: managerReady ? null : () => ConvaiSceneSetupApi.BootstrapScene()));
            into.Add(credentials);
        }

        /// <summary>Returns the problem with a Character ID, or an empty string when it is valid.</summary>
        internal static string ValidateCharacterId(string characterId)
        {
            if (string.IsNullOrEmpty(characterId))
                return "Character ID is required. Copy it from your character's page on the Convai dashboard.";

            if (characterId != characterId.Trim())
                return "Character ID has a space before or after it. Delete the extra spaces.";

            if (characterId.Length != 36)
                return $"Character ID should be 36 characters, and this one is {characterId.Length}. "
                       + "Copy the whole ID from the Convai dashboard.";

            if (!GuidRegex.IsMatch(characterId))
                return "Character ID is not in the expected form "
                       + "xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx. Copy it again from the Convai "
                       + "dashboard — it is easy to pick up a character's name by mistake.";

            return string.Empty;
        }
    }
}
