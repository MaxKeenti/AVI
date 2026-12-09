using System;
using System.Collections.Generic;
using Convai.Domain.Logging;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using Convai.Runtime.Logging;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.ConfigurationWindow.Components.Sections
{
    /// <summary>
    ///     AI Coding page of Convai Home. Health checks, repairs and client
    ///     file actions come from <see cref="ConvaiAICodingSetup" />.
    /// </summary>
    internal sealed class ConvaiAICodingSection : ConvaiWindowSection
    {
        /// <summary>Navigation id of this section.</summary>
        internal const string SECTION_NAME = "ai-coding";

        private const double RefreshIntervalSeconds = 0.5d;

        private const string Intro =
            "Unity owns MCP client configuration. Convai adds SDK tools, a packaged skill, and optional managed project instructions.";

        private const string InstructionsHelp =
            "Install project instructions to help these clients find the packaged Convai skill. Writes only after an Install, Update, or Remove click. Existing non-Convai content stays intact.";

        private static readonly string[] ToolListingOptions = { "Grouped tools", "Individual tools" };
        private static readonly GUIContent Title = new("AI Coding");
        private static readonly GUIContent HealthTitle = new("Setup Health");
        private static readonly GUIContent OtherClientsTitle = new("Other AI Clients");
        private static readonly GUIContent RecheckButton = new(
            "Recheck", "Check setup health, project skills, and the Claude and Codex MCP configuration again.");
        private static readonly GUIContent FixButton = new("Fix");
        private static readonly GUIContent RemoveButton = new("Remove");
        private static readonly GUIContent CopyButton = new("Copy", "Copy this command to the clipboard.");
        private static readonly GUIContent ScratchLabel = new();
        private static readonly GUIContent ScratchAction = new();

        private static readonly ConvaiAgentClient[] SkillClients = { ConvaiAgentClient.ClaudeCode, ConvaiAgentClient.Codex };

        private readonly List<ClientRow> _otherClientRows = new();
        private readonly Dictionary<ConvaiAgentClient, ClientRow> _skillClientRows = new();
        private ConvaiAICodingSetupState _state;
        private string _claudeConfigMessage;
        private string _codexConfigMessage;
        private double _nextRefreshAt;

        internal ConvaiAICodingSection()
        {
            foreach (ConvaiAgentClient client in Enum.GetValues(typeof(ConvaiAgentClient)))
            {
                if (client is ConvaiAgentClient.ClaudeCode or ConvaiAgentClient.Codex)
                    _skillClientRows[client] = new ClientRow(client, "Project Instructions");
                else
                    _otherClientRows.Add(new ClientRow(client, ConvaiAICodingSetup.GetClientLabel(client)));
            }

            Refresh();
        }

        internal override void OnShown()
        {
            ConvaiAICodingSetup.InvalidateClientStatus();
            Refresh();
            EditorApplication.update -= PollSetupState;
            _nextRefreshAt = 0d;
            EditorApplication.update += PollSetupState;
        }

        internal override void OnHidden() => EditorApplication.update -= PollSetupState;

        internal override void Draw()
        {
            using (Theme.CardScope())
            {
                Theme.SectionHeader(Glyphs.Command, Title);
                Theme.Paragraph(Intro, Theme.MutedWrapped);
            }

            DrawHealthCard();
            foreach (ConvaiAgentClient client in SkillClients) DrawSkillClientCard(client);

            using (Theme.CardScope())
            {
                Theme.SectionHeader(Glyphs.Section, OtherClientsTitle);
                Theme.Paragraph(InstructionsHelp, Theme.MutedWrapped);
                foreach (ClientRow row in _otherClientRows) DrawClientRow(row);
            }
        }

        private void DrawHealthCard()
        {
            using (Theme.CardScope())
            {
                Theme.SectionHeader(Glyphs.Validation, HealthTitle);

                ConvaiUnityCliRouteStatus route = _state.UnityCliRoute;
                DrawStatusRow(
                    "Convai commands in this Editor",
                    route.HasHandlerResult,
                    $"{route.Label}. {route.Detail}",
                    ConvaiAICodingSetup.CanRepairPipeline(_state.PipelineVersion,
                        route.State == ConvaiUnityCliRouteState.CommandsAbsent),
                    ConvaiAICodingSetup.BeginPipelineRepair);
                DrawStatusRow(
                    "Packaged Convai Skill",
                    _state.SkillReady,
                    _state.SkillDetail,
                    !_state.SkillReady,
                    ConvaiAICodingSetup.BeginSkillRepair);
                DrawConfigRow("Claude Code MCP Configuration", _state.ClaudeConfig, _claudeConfigMessage);
                DrawConfigRow("Codex MCP Configuration", _state.CodexConfig, _codexConfigMessage);

                if (!string.IsNullOrWhiteSpace(_state.RepairMessage))
                {
                    if (_state.RepairMessageType == MessageType.Error)
                        Theme.ErrorBox("Repair", _state.RepairMessage);
                    else if (_state.RepairMessageType == MessageType.Warning)
                        Theme.WarningBox("Repair", _state.RepairMessage);
                    else
                        Theme.InfoBox("Repair", _state.RepairMessage);
                }

                Theme.Paragraph(ConvaiAICodingSetup.ClientSetupHelp, Theme.MutedWrapped);
                GUILayout.Space(Theme.SpaceS);
                if (ButtonRow(RecheckButton, true) == 0)
                {
                    // Re-reads project mirrors and client MCP configuration, which the poll deliberately does not.
                    ConvaiAICodingSetup.InvalidateClientStatus();
                    EditorApplication.delayCall += Refresh;
                }
            }
        }

        private void DrawStatusRow(string title, bool ready, string detail, bool canRepair, Action repair)
        {
            ConvaiSetupStatus.Row(ready ? ConvaiModuleFindingSeverity.Ok : ConvaiModuleFindingSeverity.Warning, title, detail);
            if (ready) return;

            if (ButtonRow(FixButton, canRepair && !_state.RepairRunning) == 0) EditorApplication.delayCall += () => repair();

            // The same gap ConvaiSetupStatus.Row leaves after its button, so the next row never touches it.
            GUILayout.Space(Theme.SpaceXS);
        }

        private static void DrawConfigRow(string title, ConvaiClientConfigStatus status, string message)
        {
            bool healthy = ConvaiAICodingSetup.IsClientConfigHealthy(status.State);
            ConvaiSetupStatus.Row(
                healthy ? ConvaiModuleFindingSeverity.Ok : ConvaiModuleFindingSeverity.Warning, title, message);
        }

        /// <summary>
        ///     A config row's message, built on refresh: the status word comes from ConvaiSetupStatus,
        ///     so what the state is goes here, before the files it reads.
        /// </summary>
        private static string ConfigMessage(ConvaiClientConfigStatus status, string files)
        {
            string state = ConvaiAICodingSetup.DescribeClientConfigState(status.State);
            return string.IsNullOrEmpty(status.Detail)
                ? $"{state}: {files}"
                : $"{state}: {files}\n{status.Detail}";
        }

        private void DrawSkillClientCard(ConvaiAgentClient client)
        {
            using (Theme.CardScope())
            {
                ScratchLabel.text = ConvaiAICodingSetup.GetClientLabel(client);
                ScratchLabel.tooltip = string.Empty;
                Theme.SectionHeader(Glyphs.Profile, ScratchLabel);

                DrawMirrorRow(client);
                DrawClientRow(_skillClientRows[client]);

                ScratchLabel.text = "Unity CLI Setup";
                ScratchLabel.tooltip = string.Empty;
                string shell = UnityEngine.Application.platform == RuntimePlatform.WindowsEditor ? "PowerShell" : "Terminal";
                Theme.KeyValueRow(ScratchLabel, shell);
                ClientRow row = _skillClientRows[client];
                row.ToolListingIndex = EditorGUILayout.Popup("Tool listing", row.ToolListingIndex, ToolListingOptions);
                string command = ConvaiAICodingSetup.GetUnityCliConfigureCommand(client, row.ToolListingIndex == 0);
                if (command == null)
                {
                    Theme.Paragraph("Open the project with Unity CLI installed, then click Recheck to get the setup command.", Theme.MutedWrapped);
                    return;
                }

                Theme.Paragraph(command, Theme.MutedWrapped);
                Theme.FieldWithActions(CopyButton, true, null, false, out int clicked);
                if (clicked == 0)
                {
                    EditorGUIUtility.systemCopyBuffer = command;
                    Toast("Command copied");
                }

                Theme.Paragraph(ConvaiAICodingSetup.GetUnityCliSetupHelp(client), Theme.MutedWrapped);
            }
        }

        private void DrawMirrorRow(ConvaiAgentClient client)
        {
            ConvaiSkillMirrorStatus status =
                client == ConvaiAgentClient.Codex ? _state.CodexMirrorStatus : _state.ClaudeMirrorStatus;
            ConvaiSkillMirrorState mirrorState = status.State;
            bool installed = mirrorState != ConvaiSkillMirrorState.NotInstalled;
            Color? tint = mirrorState == ConvaiSkillMirrorState.Installed
                ? Theme.StatusReady
                : mirrorState is ConvaiSkillMirrorState.LocallyModified or ConvaiSkillMirrorState.Unmanaged
                    ? Theme.StatusError
                    : (Color?)null;

            ScratchAction.text = ConvaiAICodingSetup.GetMirrorActionLabel(mirrorState);
            int clicked = DrawActionRow(
                "Project Skill",
                $"{ConvaiSkillMirror.GetSkillsRelativeRoot(client)}/{ConvaiSkillSourceResolver.SkillName}",
                ConvaiAICodingSetup.DescribeMirrorState(mirrorState),
                tint,
                status.Detail,
                ScratchAction,
                true,
                installed);

            if (clicked == 0)
                EditorApplication.delayCall += () => RunAction(() => ConvaiAICodingSetup.RunMirrorAction(status, client));
            else if (clicked == 1)
                EditorApplication.delayCall += () => RunAction(() => ConvaiAICodingSetup.RunMirrorRemoval(status, client));
        }

        private void DrawClientRow(ClientRow row)
        {
            ScratchAction.text = row.Installed ? "Update" : "Install";
            int clicked = DrawActionRow(
                row.DisplayName,
                row.RelativePath,
                row.StateText,
                row.Unreadable ? Theme.StatusError : row.Installed ? Theme.StatusReady : (Color?)null,
                row.Error,
                ScratchAction,
                !row.Unreadable,
                row.Installed && !row.Unreadable);

            ConvaiAgentClient client = row.Client;
            if (clicked == 0)
                EditorApplication.delayCall += () => RunAction(() =>
                    ConvaiAgentInstructionsInstaller.UpsertWithResolvedSkill(
                        ConvaiSdkLocation.ProjectRoot, client, ConvaiAICodingSetup.ResolveSkillPointer));
            else if (clicked == 1)
                EditorApplication.delayCall += () => RunAction(() =>
                    ConvaiAgentInstructionsInstaller.Remove(ConvaiSdkLocation.ProjectRoot, client));
        }

        /// <summary>A name and its state, then the path with the row's two actions beside it.</summary>
        private static int DrawActionRow(
            string name, string path, string state, Color? stateTint, string stateDetail,
            GUIContent action, bool actionEnabled, bool removeEnabled)
        {
            ScratchLabel.text = name;
            ScratchLabel.tooltip = stateDetail ?? string.Empty;
            Theme.KeyValueRow(ScratchLabel, state, stateTint);
            Rect field = Theme.FieldWithActions(action, actionEnabled, RemoveButton, removeEnabled, out int clicked);
            GUI.Label(field, path, Theme.CardSubtitle);
            GUILayout.Space(Theme.SpaceXS);
            return clicked;
        }

        private void RunAction(Action action)
        {
            try
            {
                action();
                ConvaiAICodingSetup.InvalidateClientStatus();
                AssetDatabase.Refresh();
                Refresh();
            }
            catch (Exception exception)
            {
                ConvaiLogger.Error($"AI Coding Setup failed: {exception.Message}", LogCategory.Editor);
                ConvaiEditorFeedback.Report("AI Coding Setup Failed", exception.Message);
            }
        }

        private void Refresh()
        {
            _state = ConvaiAICodingSetup.GetSetupState();
            _claudeConfigMessage = ConfigMessage(_state.ClaudeConfig, "~/.claude.json, .mcp.json");
            _codexConfigMessage = ConfigMessage(_state.CodexConfig, "~/.codex/config.toml, .codex/config.toml");
            foreach (ClientRow row in _skillClientRows.Values) row.Refresh();
            foreach (ClientRow row in _otherClientRows) row.Refresh();
            Repaint();
        }

        private void PollSetupState()
        {
            if (EditorApplication.timeSinceStartup < _nextRefreshAt) return;
            _nextRefreshAt = EditorApplication.timeSinceStartup + RefreshIntervalSeconds;
            Refresh();
        }

        /// <summary>One client's managed project-instructions block, read on each refresh.</summary>
        private sealed class ClientRow
        {
            internal ClientRow(ConvaiAgentClient client, string displayName)
            {
                Client = client;
                DisplayName = displayName;
                RelativePath = ConvaiAgentInstructionsInstaller.GetRelativePath(client);
            }

            internal ConvaiAgentClient Client { get; }
            internal string DisplayName { get; }
            internal string RelativePath { get; }
            internal int ToolListingIndex { get; set; }
            internal bool Installed { get; private set; }
            internal bool Unreadable { get; private set; }
            internal string Error { get; private set; }

            internal string StateText => Unreadable ? "Unreadable" : Installed ? "Installed" : "Not installed";

            internal void Refresh()
            {
                try
                {
                    Installed = ConvaiAgentInstructionsInstaller.ContainsManagedBlock(ConvaiSdkLocation.ProjectRoot, Client);
                    Unreadable = false;
                    Error = null;
                }
                catch (InvalidOperationException exception)
                {
                    Installed = false;
                    Unreadable = true;
                    Error = exception.Message;
                }
            }
        }
    }
}
