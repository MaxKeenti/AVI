using System.Collections.Generic;
using Convai.Editor.Diagnostics;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Logging;
using Convai.Runtime.Room;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using static Convai.Editor.AI.ConvaiMcpResponses;

namespace Convai.Editor.AI
{
    /// <summary>
    ///     Convai-specific tools. The optional Pipeline assembly exposes them to Unity CLI MCP clients.
    /// </summary>
    internal static partial class ConvaiMcpTools
    {
        private const int ToolContractVersion = 16;

        public static object GetGuidance(ConvaiGuidanceRequest request)
        {
            ConvaiGuidanceTopic topic = request?.Topic ?? ConvaiGuidanceTopic.Overview;
            Guidance guidance = BuildGuidance(topic);
            return Success(
                $"Loaded Convai guidance for {topic}.",
                new
                {
                    topic = topic.ToString(),
                    guidance.Summary,
                    guidance.SkillReference,
                    guidance.ConvaiTools,
                    guidance.Documentation
                });
        }

        public static object GetProjectStatus()
        {
            ConvaiSettings settings = ConvaiSettings.Instance;

            return Success(
                "Read Convai project status.",
                new
                {
                    sdkVersion = ConvaiSDK.Version.ToString(),
                    unityVersion = UnityEngine.Application.unityVersion,
                    pipelineVersion = ConvaiPipelineSupport.InstalledVersion() ?? "not installed",
                    toolContractVersion = ToolContractVersion,
                    credentialsConfigured = ConvaiSceneReadiness.AreCredentialsConfigured(settings),
                    serverUrl = settings != null && !string.IsNullOrEmpty(settings.ServerUrl)
                        ? LogRedaction.Url(settings.ServerUrl)
                        : string.Empty,
                    transcriptSystemEnabled = settings != null && settings.TranscriptSystemEnabled,
                    notificationSystemEnabled = settings != null && settings.NotificationSystemEnabled,
                    backgroundPolicy = settings?.BackgroundPolicy.ToString() ?? "unknown",
                    defaultMicrophoneDeviceId = settings?.DefaultMicrophoneDeviceId ?? string.Empty,
                    connectionTimeoutSeconds = settings?.ConnectionTimeout ?? 0f,
                    isPlaying = EditorApplication.isPlaying,
                    isCompiling = EditorApplication.isCompiling,
                    packageRoot = ConvaiSkillSourceResolver.ToInstructionPointer(
                        ConvaiSdkLocation.ProjectRoot, ConvaiSdkLocation.SdkRoot) ?? string.Empty
                });
        }

        public static object InspectScene(ConvaiSceneInspectionRequest request)
        {
            bool includeInactive = request?.IncludeInactive ?? true;
            FindObjectsInactive inactiveMode = includeInactive
                ? FindObjectsInactive.Include
                : FindObjectsInactive.Exclude;

            ConvaiManager[] managers = ConvaiObjectFind.All<ConvaiManager>(inactiveMode);
            ConvaiRoomManager[] rooms = ConvaiObjectFind.All<ConvaiRoomManager>(inactiveMode);
            ConvaiPlayer[] players = ConvaiObjectFind.All<ConvaiPlayer>(inactiveMode);
            ConvaiCharacter[] characters = ConvaiObjectFind.All<ConvaiCharacter>(inactiveMode);

            var openScenes = new List<object>(SceneManager.sceneCount);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                openScenes.Add(new
                {
                    handle = ConvaiSceneId.Of(scene),
                    scene.name,
                    scene.path,
                    scene.isLoaded,
                    scene.isDirty
                });
            }

            return Success(
                "Inspected open scenes for Convai components.",
                new
                {
                    includeInactive,
                    scenes = openScenes,
                    managers = DescribeComponents(managers),
                    rooms = DescribeComponents(rooms),
                    players = DescribePlayers(players),
                    characters = DescribeCharacters(characters),
                    counts = new
                    {
                        managers = managers.Length,
                        rooms = rooms.Length,
                        players = players.Length,
                        characters = characters.Length
                    }
                });
        }

        public static object ValidateSetup(ConvaiValidationRequest request)
        {
            ConvaiValidationScope scope = request?.Scope ?? ConvaiValidationScope.All;
            var errors = new List<string>();
            var warnings = new List<string>();
            var nextSteps = new List<string>();

            if (scope is ConvaiValidationScope.All or ConvaiValidationScope.Project)
            {
                // Error means missing, invalid or failed validation. A key that is configured but not
                // yet validated is a Warning there and is not reported here.
                if (ConvaiProjectSetupReport.CheckCredentials().Severity == ConvaiModuleFindingSeverity.Error)
                {
                    warnings.Add("Convai credentials not configured (Edit > Project Settings > Convai SDK)");
                    nextSteps.Add("Configure an API key, or Auth Token mode with a valid endpoint, manually in Edit > Project Settings > Convai SDK.");
                }
            }

            if (scope is ConvaiValidationScope.All or ConvaiValidationScope.Scene)
            {
                ConvaiSceneSetupApi.ValidationReport sceneReport = ConvaiSceneSetupApi.ValidateCurrentScene();
                AddUnique(errors, sceneReport.Errors);
                AddUnique(warnings, sceneReport.Warnings);
                AddUnique(nextSteps, sceneReport.NextSteps);
                AddModuleFindings(errors, warnings, nextSteps);
            }

            bool success = errors.Count == 0;
            return Envelope(
                success,
                success ? "Convai setup validation completed." : "Convai setup validation found blocking issues.",
                new
                {
                    scope = scope.ToString(),
                    errors,
                    warnings,
                    nextSteps
                });
        }
    }
}
