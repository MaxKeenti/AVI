# ChatGPT / Codex setup

Use the local Unity project workspace in ChatGPT desktop or Codex. The project skill lives at `.agents/skills/convai-unity-sdk/SKILL.md`; Unity's package skill directory alone is not a Codex discovery location.

In **Convai > Home > AI Coding > ChatGPT / Codex**:

1. Install the project skill. This copies the canonical skill and its references; Update refreshes it after SDK changes. Local edits require an explicit Replace choice.
2. Optionally install the project instructions in `AGENTS.md`. The managed Convai block preserves existing project instructions.
3. Optionally, open the [Unity plugin](https://chatgpt.com/plugins/plugins_6aa1c02597c081918e358d72f65bd772) in the desktop app for Unity's general workflows. It does not affect Convai readiness, and the AI Coding section does not check it.
4. Follow “Set up the Unity CLI route in an existing project” in the SDK's `Documentation/ai-coding.md`. Register the server with `codex mcp add` to keep the existing sandbox network policy. Complete any connection or trust steps in the client. The **Codex MCP Configuration** row shows the effective registration detected in user and project configuration.
5. In a fresh Codex session, invoke `$convai-unity-sdk`. Find the Convai group whose schema lists `GetProjectStatus` and call it with `{"command":"GetProjectStatus","args":{}}`, or call the individual `Convai_GetProjectStatus` tool. Run `InspectScene` and `ValidateSetup` from the same session and confirm the intended scene. If you also use Claude Code, repeat these calls in a fresh Claude Code session.

If only generic Unity tools are available, check that the client launches `unity mcp` for this project and the Editor has a supported `com.unity.pipeline`. A legacy relay, an installed plugin, or a copied skill can appear before the Convai commands are reachable. Continue repository work that can proceed without an Editor connection.

The **Convai commands in this Editor** row records when a handler returns to Pipeline. Any client or the shell can produce that result. To confirm Codex connectivity, require a response in Codex itself. This setup targets a desktop client with access to the local Unity project and CLI server.
