using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Runtime.Components;
using Convai.Runtime.Logging;
using Convai.Shared.Compatibility;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Convai.Editor.AI
{
    internal static partial class ConvaiMcpTools
    {
        private static object[] DescribeComponents<T>(T[] components) where T : Component
        {
            var descriptions = new object[components.Length];
            for (int i = 0; i < components.Length; i++)
            {
                T component = components[i];
                descriptions[i] = new
                {
                    instanceId = ConvaiMcpEntityRef.ToToolId(component.gameObject),
                    componentInstanceId = ConvaiMcpEntityRef.ToToolId(component),
                    name = component.gameObject.name,
                    activeInHierarchy = component.gameObject.activeInHierarchy,
                    scene = component.gameObject.scene.name
                };
            }

            return descriptions;
        }

        private static object[] DescribePlayers(ConvaiPlayer[] players)
        {
            var descriptions = new object[players.Length];
            for (int i = 0; i < players.Length; i++)
            {
                ConvaiPlayer player = players[i];
                descriptions[i] = new
                {
                    instanceId = ConvaiMcpEntityRef.ToToolId(player.gameObject),
                    componentInstanceId = ConvaiMcpEntityRef.ToToolId(player),
                    name = player.gameObject.name,
                    // Presence only: in Play Mode the name can come from the player's account.
                    hasPlayerName = !string.IsNullOrEmpty(player.PlayerName),
                    activeInHierarchy = player.gameObject.activeInHierarchy,
                    scene = player.gameObject.scene.name
                };
            }

            return descriptions;
        }

        private static object[] DescribeCharacters(ConvaiCharacter[] characters)
        {
            var descriptions = new object[characters.Length];
            for (int i = 0; i < characters.Length; i++)
            {
                ConvaiCharacter character = characters[i];
                descriptions[i] = new
                {
                    instanceId = ConvaiMcpEntityRef.ToToolId(character.gameObject),
                    componentInstanceId = ConvaiMcpEntityRef.ToToolId(character),
                    name = character.gameObject.name,
                    characterId = character.CharacterId,
                    activeInHierarchy = character.gameObject.activeInHierarchy,
                    scene = character.gameObject.scene.name,
                    modules = DescribeModules(character.gameObject)
                };
            }

            return descriptions;
        }

        /// <summary>
        ///     What each Convai module makes of this character, so an assistant inspecting a scene
        ///     can see a capability exists at all before it knows which tool to reach for. Empty
        ///     when no module has registered.
        /// </summary>
        private static object[] DescribeModules(GameObject characterRoot)
        {
            IReadOnlyList<ConvaiSetupHealthResult> results = ConvaiSetupHealthRegistry.InspectAll(characterRoot);
            var descriptions = new object[results.Count];
            for (int i = 0; i < results.Count; i++)
            {
                ConvaiSetupHealthResult result = results[i];
                descriptions[i] = new
                {
                    moduleId = result.ModuleId,
                    name = result.DisplayName,
                    readiness = result.Readiness.ToString(),
                    present = result.Readiness != ConvaiCapabilityReadiness.NotInstalled,
                    working = result.Readiness == ConvaiCapabilityReadiness.Working,
                    summary = result.Summary,
                    blocker = result.Blocker,
                    findingCount = result.ErrorCount + result.WarningCount
                };
            }

            return descriptions;
        }

        /// <summary>
        ///     Folds every registered module's view of every character in the active scene into the
        ///     validation report, so a blocked capability is visible from the one tool an assistant
        ///     already calls before and after any change. Blocking findings are errors; everything
        ///     else worth acting on is a warning with the module's own next step.
        /// </summary>
        private static void AddModuleFindings(
            List<string> errors, List<string> warnings, List<string> nextSteps)
        {
            ConvaiCharacter[] characters = ConvaiObjectFind.All<ConvaiCharacter>(FindObjectsInactive.Include);
            for (int i = 0; i < characters.Length; i++)
            {
                ConvaiCharacter character = characters[i];
                if (character.gameObject.scene != SceneManager.GetActiveScene()) continue;

                IReadOnlyList<ConvaiSetupHealthResult> results =
                    ConvaiSetupHealthRegistry.InspectAll(character.gameObject);
                for (int s = 0; s < results.Count; s++)
                {
                    ConvaiSetupHealthResult result = results[s];
                    if (result.Readiness == ConvaiCapabilityReadiness.NotInstalled ||
                        result.ModuleId == ConvaiCharacterSetupHealthProvider.CharacterModuleId) continue;

                    IReadOnlyList<ConvaiSetupFinding> findings = result.Findings;
                    for (int f = 0; f < findings.Count; f++)
                    {
                        ConvaiSetupFinding finding = findings[f];
                        if (finding.Severity < ConvaiModuleFindingSeverity.Warning) continue;

                        string line = $"{result.DisplayName} on '{character.gameObject.name}': {finding.Message}";
                        if (finding.Severity == ConvaiModuleFindingSeverity.Error)
                        {
                            AddUnique(errors, new[] { line });
                            AddUnique(nextSteps, new[] { line });
                        }
                        else
                        {
                            AddUnique(warnings, new[] { line });
                        }
                    }
                }
            }
        }

        private static void AddUnique(List<string> destination, IEnumerable<string> source)
        {
            foreach (string value in source)
            {
                if (!destination.Contains(value)) destination.Add(value);
            }
        }
    }
}
