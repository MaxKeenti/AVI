using UnityEngine.SceneManagement;
using static Convai.Editor.AI.ConvaiMcpResponses;

namespace Convai.Editor.AI
{
    internal static partial class ConvaiMcpTools
    {
        public static object ConfigureRoom(ConvaiConfigureRoomRequest request) =>
            AuthoringResponse(
                ConvaiConversationAuthoringService.ConfigureRoom(request),
                "Configured Convai room.",
                "Previewed Convai room configuration.");

        public static object ConfigurePlayer(ConvaiConfigurePlayerRequest request) =>
            AuthoringResponse(
                ConvaiConversationAuthoringService.ConfigurePlayer(request),
                "Configured Convai player.",
                "Previewed Convai player configuration.");

        public static object ConfigureCharacter(ConvaiConfigureCharacterRequest request) =>
            AuthoringResponse(
                ConvaiConversationAuthoringService.ConfigureCharacter(request),
                "Configured Convai character.",
                "Previewed Convai character configuration.");

        public static object SetupConversationScene(ConvaiSetupConversationSceneRequest request) =>
            AuthoringResponse(
                ConvaiConversationAuthoringService.SetupConversationScene(request),
                "Set up Convai conversation scene.",
                "Previewed end-to-end Convai conversation scene setup.");

        public static object DiagnoseConversation(ConvaiDiagnoseConversationRequest request)
        {
            ConvaiConversationDiagnosis diagnosis = ConvaiConversationHealthAnalyzer.Analyze(request);
            if (!diagnosis.Success)
                return Failure(diagnosis.FailureCode, diagnosis.FailureMessage, new { });
            return Success(
                diagnosis.ReadyToRun
                    ? "Convai conversation setup is ready."
                    : "Convai conversation diagnosis found readiness issues.",
                new
                {
                    mode = diagnosis.Mode,
                    readyToRun = diagnosis.ReadyToRun,
                    issues = diagnosis.Issues,
                    configuration = diagnosis.Configuration,
                    runtime = diagnosis.Runtime,
                    recentMultiCharacterEvents = request?.IncludeRecentMultiCharacterEvents == true
                        ? ConvaiRuntimeEventTrace.ReadRecentMultiCharacterEvents()
                        : null
                });
        }

        private static object AuthoringResponse(ConvaiAuthoringResult result, string appliedMessage,
            string previewMessage)
        {
            if (!result.Success)
                return Failure(result.FailureCode, result.FailureMessage, new { result.DryRun });
            return Success(
                result.DryRun ? previewMessage : appliedMessage,
                new
                {
                    dryRun = result.DryRun,
                    complete = result.Complete,
                    changes = result.Changes,
                    blockedSteps = result.BlockedSteps,
                    requiredInputs = result.RequiredInputs,
                    warnings = result.Warnings,
                    managerInstanceId = result.ManagerInstanceId,
                    roomInstanceId = result.RoomInstanceId,
                    playerInstanceId = result.PlayerInstanceId,
                    characterInstanceId = result.CharacterInstanceId,
                    sceneDirty = SceneManager.GetActiveScene().isDirty,
                    sceneSaved = false
                });
        }
    }
}
