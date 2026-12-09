using System;
using System.Linq;
using Convai.Domain.Logging;
using Convai.Editor.UI;
using Convai.Runtime.Logging;
using UnityEditor;
using UnityEngine;
using CompilationPipeline = UnityEditor.Compilation.CompilationPipeline;
using PackageManagerClient = UnityEditor.PackageManager.Client;
using PackageStatusCode = UnityEditor.PackageManager.StatusCode;

namespace Convai.Editor
{
    /// <summary>Read-only snapshot the AI Coding section draws from.</summary>
    internal readonly struct ConvaiAICodingSetupState
    {
        internal ConvaiAICodingSetupState(
            bool skillReady,
            string skillDetail,
            ConvaiSkillMirrorStatus claudeMirrorStatus,
            ConvaiClientConfigStatus claudeConfig,
            bool repairRunning,
            string repairMessage,
            MessageType repairMessageType,
            ConvaiSkillMirrorStatus codexMirrorStatus,
            ConvaiClientConfigStatus codexConfig,
            string pipelineVersion,
            ConvaiUnityCliRouteStatus unityCliRoute)
        {
            SkillReady = skillReady;
            SkillDetail = skillDetail;
            ClaudeMirrorStatus = claudeMirrorStatus;
            ClaudeConfig = claudeConfig;
            RepairRunning = repairRunning;
            RepairMessage = repairMessage;
            RepairMessageType = repairMessageType;
            CodexMirrorStatus = codexMirrorStatus;
            CodexConfig = codexConfig;
            PipelineVersion = pipelineVersion;
            UnityCliRoute = unityCliRoute;
        }

        internal bool SkillReady { get; }

        /// <summary>Where the skill actually resolved, or why it did not.</summary>
        internal string SkillDetail { get; }

        /// <summary>Each client's project copy of the skill. Cached; recomputed on actions, not on refresh polls.</summary>
        internal ConvaiSkillMirrorStatus ClaudeMirrorStatus { get; }

        internal ConvaiSkillMirrorStatus CodexMirrorStatus { get; }

        /// <summary>Configuration evidence for each client's MCP entries, never a connection check.</summary>
        internal ConvaiClientConfigStatus ClaudeConfig { get; }

        internal ConvaiClientConfigStatus CodexConfig { get; }
        internal string PipelineVersion { get; }
        internal ConvaiUnityCliRouteStatus UnityCliRoute { get; }
        internal bool RepairRunning { get; }
        internal string RepairMessage { get; }
        internal MessageType RepairMessageType { get; }
    }

    /// <summary>Health checks, repairs and client file actions behind the AI Coding section.</summary>
    internal static class ConvaiAICodingSetup
    {
        private const string RepairMessageKey = "Convai.AICodingSetup.RepairMessage";
        private const string RepairMessageTypeKey = "Convai.AICodingSetup.RepairMessageType";
        private const string PipelineSignInHint = "Installing Pipeline needs a Unity sign-in. Sign in to Unity, then retry.";

        internal const string ClientSetupHelp =
            "Run the Unity CLI setup command in each client's card below, install its project skill, and optionally " +
            "add project instructions. Your client starts unity mcp itself, so no terminal has to stay open, but the " +
            "Unity Editor must be open on this project. Verify the connection in your client.";

        internal const string OnboardingMessage =
            "Unity CLI detected. Open Convai AI Coding Setup to configure external agents and inspect MCP readiness? No files are written automatically.";

        internal static readonly string[] ExpectedToolNames =
            ConvaiMcpToolCatalog.All.Select(toolId => toolId.Replace('.', '_')).ToArray();

        internal static int ExpectedToolCount => ExpectedToolNames.Length;

        private static ConvaiAICodingRepair Repair => ConvaiAICodingRepair.instance;
        private static long Now => DateTime.UtcNow.Ticks;

        #region Client skill mirrors and MCP configuration

        private static ConvaiSkillMirrorStatus _claudeMirrorStatus =
            new(ConvaiSkillMirrorState.NotInstalled, string.Empty, false, null);

        private static ConvaiSkillMirrorStatus _codexMirrorStatus =
            new(ConvaiSkillMirrorState.NotInstalled, string.Empty, false, null);

        private static ConvaiClientConfigStatus _claudeConfigStatus =
            new(ConvaiClientConfigState.NotConfigured, string.Empty, null, null);

        private static ConvaiClientConfigStatus _codexConfigStatus =
            new(ConvaiClientConfigState.NotConfigured, string.Empty, null, null);

        private static bool _clientStatusValid;
        private static string _unityCliExecutable;
        private static int _missingPipelineCommands;

        /// <summary>
        ///     Recomputes the skill and client configuration rows. Both read files — the mirror is hashed
        ///     and each client's configuration is parsed — so they run after user actions and explicit
        ///     refreshes, never from a status poll.
        /// </summary>
        internal static void RefreshClientStatus()
        {
            _clientStatusValid = true;
            string projectRoot = ConvaiSdkLocation.ProjectRoot;
            _claudeConfigStatus = ConvaiClaudeClientConfigProbe.Inspect(projectRoot);
            _codexConfigStatus = ConvaiCodexClientConfigProbe.Inspect(projectRoot);
            RefreshUnityCliProbe();

            // Inspect the destination even when the source cannot be resolved. Reporting a mirror
            // that exists as Not installed would disable its Remove button exactly when the SDK is
            // missing or moved, stranding content the user can no longer clean up from here.
            bool resolved = ConvaiSkillSourceResolver.TryResolve(out ConvaiSkillSource source, out string error);
            _claudeMirrorStatus = ConvaiSkillMirror.Inspect(projectRoot, source);
            _codexMirrorStatus = ConvaiSkillMirror.Inspect(projectRoot, source, ConvaiAgentClient.Codex);
            if (!resolved && _codexMirrorStatus.State == ConvaiSkillMirrorState.NotInstalled)
                _codexMirrorStatus = new ConvaiSkillMirrorStatus(ConvaiSkillMirrorState.NotInstalled, error, false, null);
            if (!resolved && _claudeMirrorStatus.State == ConvaiSkillMirrorState.NotInstalled)
                _claudeMirrorStatus = new ConvaiSkillMirrorStatus(ConvaiSkillMirrorState.NotInstalled, error, false, null);
        }

        /// <summary>Finds the CLI and reflects the commands. Cached like the rest of this status; a domain reload clears it.</summary>
        private static void RefreshUnityCliProbe()
        {
            _unityCliExecutable = ConvaiUnityCliProbe.FindExecutable(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                System.IO.Path.DirectorySeparatorChar == '\\');
            _missingPipelineCommands = ConvaiUnityCliProbe.CountMissingCommands(
                ExpectedToolNames,
                ConvaiUnityCliProbe.GetDeclaredCommandNames());
        }

        internal static void InvalidateClientStatus() => _clientStatusValid = false;

        private static void EnsureClientStatus()
        {
            if (!_clientStatusValid) RefreshClientStatus();
        }

        /// <summary>Copies the canonical skill into this project for the selected client. Nothing else is written.</summary>
        private static void InstallSkillMirror(bool replaceExisting, ConvaiAgentClient client)
        {
            try
            {
                if (!ConvaiSkillSourceResolver.TryResolve(out ConvaiSkillSource source, out string error))
                    throw new InvalidOperationException(error);
                ConvaiSkillMirror.Install(ConvaiSdkLocation.ProjectRoot, source, replaceExisting, client);
                ConvaiLogger.Info(
                    $"{GetClientLabel(client)} skill mirror synchronized to Convai SDK {source.SdkVersion}.",
                    LogCategory.Editor);
            }
            finally
            {
                InvalidateClientStatus();
            }
        }

        private static void RemoveSkillMirror(bool force, ConvaiAgentClient client)
        {
            try
            {
                // Removal reads the destination and its stamp, never the source payload. An
                // unresolvable source only means staleness is unknown, which is not a reason to
                // refuse deleting a mirror the user asked to remove.
                ConvaiSkillSourceResolver.TryResolve(out ConvaiSkillSource source, out _);
                ConvaiSkillMirror.Remove(ConvaiSdkLocation.ProjectRoot, source, force, client);
            }
            finally
            {
                InvalidateClientStatus();
            }
        }

        internal static string DescribeMirrorState(ConvaiSkillMirrorState state) => state switch
        {
            ConvaiSkillMirrorState.NotInstalled => "Not installed",
            ConvaiSkillMirrorState.Installed => "Installed",
            ConvaiSkillMirrorState.Stale => "Stale",
            ConvaiSkillMirrorState.LocallyModified => "Locally modified",
            ConvaiSkillMirrorState.Unmanaged => "Unmanaged",
            _ => state.ToString()
        };

        /// <summary>The one action that moves this state forward. Destructive states ask first.</summary>
        internal static string GetMirrorActionLabel(ConvaiSkillMirrorState state) => state switch
        {
            ConvaiSkillMirrorState.NotInstalled => "Install",
            ConvaiSkillMirrorState.Stale => "Update",
            ConvaiSkillMirrorState.LocallyModified => "Replace",
            ConvaiSkillMirrorState.Unmanaged => "Replace",
            _ => "Reinstall"
        };

        private static bool MirrorActionNeedsConfirmation(ConvaiSkillMirrorState state) =>
            state is ConvaiSkillMirrorState.LocallyModified or ConvaiSkillMirrorState.Unmanaged;

        internal static string DescribeClientConfigState(ConvaiClientConfigState state) => state switch
        {
            ConvaiClientConfigState.NotConfigured => "Not configured",
            ConvaiClientConfigState.UnityCliConfigured => "Configured",
            ConvaiClientConfigState.UnityCliWrongProject => "Other project",
            _ => "Unable to inspect"
        };

        internal static bool IsClientConfigHealthy(ConvaiClientConfigState state) =>
            state == ConvaiClientConfigState.UnityCliConfigured;

        /// <summary>
        ///     Runs the mirror action for the current state, asking before it overwrites or deletes
        ///     content Convai did not install or that someone edited.
        /// </summary>
        internal static void RunMirrorAction(ConvaiSkillMirrorStatus status, ConvaiAgentClient client)
        {
            bool destructive = MirrorActionNeedsConfirmation(status.State);
            if (destructive && !ConvaiEditorFeedback.Confirm(
                    $"Replace {GetClientLabel(client)} Skill Mirror?",
                    $"{status.Detail}\n\nReplace it with the packaged Convai skill?",
                    "Replace"))
                return;

            InstallSkillMirror(destructive, client);
        }

        internal static void RunMirrorRemoval(ConvaiSkillMirrorStatus status, ConvaiAgentClient client)
        {
            bool destructive = MirrorActionNeedsConfirmation(status.State);
            if (destructive && !ConvaiEditorFeedback.Confirm(
                    $"Remove {GetClientLabel(client)} Skill Mirror?",
                    $"{status.Detail}\n\nDelete it anyway?",
                    "Remove"))
                return;

            RemoveSkillMirror(destructive, client);
        }

        #endregion

        internal static bool IsRepairRunning => Repair.Progress.Running;

        internal static ConvaiAICodingSetupState GetSetupState()
        {
            string pipelineVersion = ConvaiPipelineSupport.InstalledVersion();
            bool skillReady = TryResolveSkillSource(out string skillDetail);
            EnsureClientStatus();
            return new ConvaiAICodingSetupState(
                skillReady,
                skillDetail,
                _claudeMirrorStatus,
                _claudeConfigStatus,
                IsRepairRunning,
                SessionState.GetString(RepairMessageKey, string.Empty),
                GetRepairMessageType(),
                _codexMirrorStatus,
                _codexConfigStatus,
                pipelineVersion,
                EvaluateUnityCliRoute(pipelineVersion, _claudeConfigStatus.State, _codexConfigStatus.State));
        }

        private static ConvaiUnityCliRouteStatus EvaluateUnityCliRoute(
            string pipelineVersion, ConvaiClientConfigState claudeConfigState, ConvaiClientConfigState codexConfigState) =>
            ConvaiUnityCliProbe.Evaluate(
                _unityCliExecutable != null,
                pipelineVersion,
                EditorApplication.isCompiling,
                ExpectedToolCount,
                _missingPipelineCommands,
                claudeConfigState,
                codexConfigState,
                SessionState.GetString(ConvaiUnityCliProbe.LastHandlerResultSessionKey, string.Empty),
                DateTime.UtcNow);

        internal static string GetUnityCliConfigureCommand(ConvaiAgentClient client, bool groupedTools) =>
            ConvaiUnityCliProbe.BuildConfigureCommand(
                client, _unityCliExecutable, ConvaiSdkLocation.ProjectRoot,
                UnityEngine.Application.platform == UnityEngine.RuntimePlatform.WindowsEditor, groupedTools);

        internal static string GetUnityCliSetupHelp(ConvaiAgentClient client)
        {
            return client == ConvaiAgentClient.Codex
                ? "Run the command, restart Codex, then click Recheck. This registers the server and preserves your Codex sandbox network policy."
                : "Run the command, restart Claude Code, then click Recheck. If the name is already registered, inspect it with claude mcp get unity-editor-mcp before replacing it.";
        }

        internal static bool CanRepairPipeline(string version, bool commandsMissing = false) =>
            commandsMissing || !ConvaiPipelineSupport.IsSupported(version);

        internal static void BeginPipelineRepair()
        {
            if (!CanStartRepair()) return;
            try
            {
                if (Repair.Progress.BeginPipeline(ConvaiPipelineSupport.IsSupported(ConvaiPipelineSupport.InstalledVersion()), Now))
                    Repair.Install = PackageManagerClient.Add(ConvaiPipelineSupport.PackageId);
                SetRepairStatus(Repair.Progress.Phase == ConvaiRepairPhase.Installing
                    ? $"Waiting for Unity Package Manager to install {ConvaiPipelineSupport.PackageId}."
                    : "Waiting to compile Convai commands.", MessageType.Info);
                ScheduleRepairCompletionPoll();
            }
            catch (Exception exception)
            {
                FinishRepair($"Could not start Unity Pipeline installation: {exception.Message} {PipelineSignInHint}", false);
            }
        }

        internal static void BeginSkillRepair()
        {
            if (!CanStartRepair()) return;
            if (Repair.Progress.Phase == ConvaiRepairPhase.InstallOverdue)
            {
                SetRepairStatus(InstallOverdueMessage, MessageType.Warning);
                return;
            }
            BeginRecompileRepair(ConvaiRepairPhase.CheckingSkill, "Refreshing package assets and locating the packaged Convai skill.");
        }

        private static void BeginRecompileRepair(ConvaiRepairPhase phase, string message)
        {
            try
            {
                Repair.Progress.Enter(phase, Now);
                SetRepairStatus(message, MessageType.Info);
                AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate);
                CompilationPipeline.RequestScriptCompilation();
                ScheduleRepairCompletionPoll();
            }
            catch (Exception exception)
            {
                FinishRepair($"Could not refresh package assets: {exception.Message}", false);
            }
        }

        private static bool CanStartRepair()
        {
            if (IsRepairRunning) return false;
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                SetRepairStatus("Exit Play Mode before repairing AI coding setup.", MessageType.Warning);
                return false;
            }

            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                SetRepairStatus("Unity is compiling or updating packages. Wait for it to finish, then click Fix again.", MessageType.Warning);
                return false;
            }
            return true;
        }

        private const string InstallOverdueMessage =
            "Unity Package Manager is still installing Pipeline after 60 seconds. Convai will keep checking. " +
            "Inspect Package Manager for errors. If it stays stuck, restart the Editor, check the installed version, then retry.";

        private static void ScheduleRepairCompletionPoll()
        {
            EditorApplication.update -= PollRepairCompletion;
            EditorApplication.update += PollRepairCompletion;
        }

        private static void PollRepairCompletion()
        {
            ConvaiRepairProgress progress = Repair.Progress;
            ConvaiRepairPhase phase = progress.Phase;
            if (phase == ConvaiRepairPhase.Idle)
            {
                EditorApplication.update -= PollRepairCompletion;
                return;
            }

            if (phase is ConvaiRepairPhase.Installing or ConvaiRepairPhase.InstallOverdue)
            {
                var request = Repair.Install;
                bool? succeeded;
                if (request == null)
                {
                    // If Unity lost the handle, only the actual installed package can confirm completion.
                    succeeded = ConvaiPipelineSupport.IsSupported(ConvaiPipelineSupport.InstalledVersion()) ? true : (bool?)null;
                }
                else
                {
                    succeeded = request.IsCompleted ? request.Status == PackageStatusCode.Success : (bool?)null;
                }

                progress.ObserveInstall(succeeded, Now);
                if (!succeeded.HasValue)
                {
                    if (progress.Phase != phase)
                        SetRepairStatus(request == null
                            ? "Unity lost the Pipeline install request. Check Package Manager. If installation stays unresolved, restart the Editor and retry."
                            : InstallOverdueMessage, MessageType.Warning);
                    return;
                }
                Repair.Install = null;
                if (!succeeded.Value)
                {
                    FinishRepair($"Unity Pipeline installation failed: {request?.Error?.message ?? "unknown Package Manager error"}. {PipelineSignInHint}", false);
                    return;
                }
                phase = progress.Phase;
                SetRepairStatus("Pipeline installed. Waiting for Unity to finish importing before compiling Convai commands.", MessageType.Info);
            }

            if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                if (progress.FinishCheck(false, Now))
                    FinishRepair("Unity is still busy or in Play Mode. Finish importing or compiling, exit Play Mode, then recheck and retry.", false);
                return;
            }

            if (phase == ConvaiRepairPhase.WaitingToCompile)
            {
                BeginRecompileRepair(ConvaiRepairPhase.CheckingPipeline, "Compiling Convai command declarations.");
                return;
            }

            if (phase == ConvaiRepairPhase.CheckingSkill)
            {
                bool ready = HasPackagedSkill();
                if (progress.FinishCheck(ready, Now))
                    FinishRepair(ready ? "Packaged Convai skill ready." :
                        "The packaged Convai skill is still missing. Reimport or update the Convai SDK package, then retry.", ready);
                return;
            }

            string version = ConvaiPipelineSupport.InstalledVersion();
            bool supported = ConvaiPipelineSupport.IsSupported(version);
            int missing = supported ? ConvaiUnityCliProbe.CountMissingCommands(ExpectedToolNames,
                ConvaiUnityCliProbe.GetDeclaredCommandNames()) : ExpectedToolCount;
            bool complete = ConvaiRepairProgress.PipelineReady(version, ExpectedToolCount, missing);
            if (progress.FinishCheck(complete, Now))
            {
                string message = complete ? $"Unity Pipeline {version} ready. All {ExpectedToolCount} Convai command declarations compiled." :
                    supported ? $"Unity Pipeline {version} loaded, but {missing} of {ExpectedToolCount} command declarations are missing. Check the Console for compile errors, then retry." :
                    $"A supported Unity Pipeline version is still unavailable. Check Package Manager. {PipelineSignInHint}";
                FinishRepair(message, complete);
            }
        }

        private static void FinishRepair(string message, bool success)
        {
            Repair.Progress.Enter(ConvaiRepairPhase.Idle, Now);
            EditorApplication.update -= PollRepairCompletion;
            InvalidateClientStatus();
            SetRepairStatus(message, success ? MessageType.Info : MessageType.Error);
            if (success) ConvaiLogger.Info(message, LogCategory.Editor);
            else ConvaiLogger.Error(message, LogCategory.Editor);
        }

        private static void SetRepairStatus(string message, MessageType messageType)
        {
            SessionState.SetString(RepairMessageKey, message);
            SessionState.SetInt(RepairMessageTypeKey, (int)messageType);
        }

        private static MessageType GetRepairMessageType()
        {
            int value = SessionState.GetInt(RepairMessageTypeKey, (int)MessageType.Info);
            return Enum.IsDefined(typeof(MessageType), value) ? (MessageType)value : MessageType.Info;
        }

        internal static string GetClientLabel(ConvaiAgentClient client) => client switch
        {
            ConvaiAgentClient.Codex => "ChatGPT / Codex",
            ConvaiAgentClient.ClaudeCode => "Claude Code",
            ConvaiAgentClient.Copilot => "VS Code Copilot",
            _ => client.ToString()
        };

        private static bool HasPackagedSkill() => TryResolveSkillSource(out _);

        /// <summary>
        ///     Resolves the physical skill source for every supported layout: the Asset Store folder,
        ///     an embedded package, or the package cache. A PackageCache install resolves through
        ///     Unity's own resolved path, never a hand-built cache suffix.
        /// </summary>
        private static bool TryResolveSkillSource(out string detail)
        {
            if (!ConvaiSkillSourceResolver.TryResolve(out ConvaiSkillSource source, out string error))
            {
                detail = error;
                return false;
            }

            string pointer = ConvaiSkillSourceResolver.ToInstructionPointer(ConvaiSdkLocation.ProjectRoot, source.SkillFilePath);
            detail = string.IsNullOrEmpty(source.Warning) ? pointer : $"{pointer} ({source.Warning})";
            return true;
        }

        /// <summary>
        ///     Resolves the instruction pointer at click time. It throws the resolver's own error so the
        ///     caller reports that operation's failure instead of writing a broken path.
        /// </summary>
        internal static string ResolveSkillPointer()
        {
            if (!ConvaiSkillSourceResolver.TryResolve(out ConvaiSkillSource source, out string error))
                throw new InvalidOperationException(error);
            return ConvaiSkillSourceResolver.ToInstructionPointer(ConvaiSdkLocation.ProjectRoot, source.SkillFilePath);
        }

        [InitializeOnLoadMethod]
        private static void ScheduleOnboardingPrompt()
        {
            // Upgrading the SDK can itself reload the domain during an older repair. Its static Add
            // handle is gone. Observe the package registration before permitting another install.
            const string previousPendingKey = "Convai.AICodingSetup.RepairPending";
            if (SessionState.GetBool(previousPendingKey, false))
            {
                if (Repair.Progress.Phase == ConvaiRepairPhase.Idle)
                {
                    bool pipeline = SessionState.GetInt("Convai.AICodingSetup.RepairGoal", 0) == 1;
                    Repair.Progress.Enter(pipeline ? ConvaiRepairPhase.Installing : ConvaiRepairPhase.CheckingSkill, Now);
                }
                SessionState.EraseBool(previousPendingKey);
            }
            if (Repair.Progress.Phase != ConvaiRepairPhase.Idle)
                ScheduleRepairCompletionPoll();
            if (!UnityEngine.Application.isBatchMode)
                EditorApplication.delayCall += ShowOnboardingPromptOnce;
        }

        private static void ShowOnboardingPromptOnce()
        {
            string key = "Convai.AICodingSetup.Shown." + Hash128.Compute(UnityEngine.Application.dataPath);
            if (EditorPrefs.GetBool(key, false)) return;
            RefreshUnityCliProbe();
            // Whether a client is configured does not matter here: setting that up is what the prompt offers.
            ConvaiUnityCliRouteStatus route = EvaluateUnityCliRoute(
                ConvaiPipelineSupport.InstalledVersion(),
                ConvaiClientConfigState.NotConfigured,
                ConvaiClientConfigState.NotConfigured);
            if (!route.IsUsable || !HasPackagedSkill()) return;
            EditorPrefs.SetBool(key, true);
            if (ConvaiEditorFeedback.Confirm(
                    "Open AI Coding Setup?",
                    OnboardingMessage,
                    "Open Setup",
                    "Later"))
                ConfigurationWindow.ConvaiConfigurationWindowEditor.OpenAICodingWindow();
        }
    }
}
