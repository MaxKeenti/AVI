# AI coding

This page is for developers who use an AI coding agent on a Unity project with the SDK. Convai adds SDK-aware tools to Unity CLI MCP, the Unity CLI's Model Context Protocol (MCP) server (`unity mcp`, with `com.unity.pipeline` `0.10.0-exp.1` up to but not including `0.11.0`). The integration is optional.

## Responsibilities

- Convai tools inspect, validate, and configure Convai-specific components and settings.
- Unity's own tools in Unity CLI MCP own generic GameObjects, scripts, assets, and scene operations.
- Convai tools never accept or return API keys.
- Scene-authoring tools use Unity Undo and do not save scenes automatically. Live-room tools preview
  by default, require Play Mode plus `dryRun=false`, and never enter or exit Play Mode themselves.

## Foundation tools

The packaged skill lists every Convai tool with its inputs, outputs, and boundaries in [Convai foundation tool reference](../AgentSkills/convai-unity-sdk/resources/foundation-tools.md). With the Unity Editor open, `unity command --query Convai` lists every Convai tool.

The skill links progressive quickstart, custom-actions, runtime-debugging, dynamic-context, scene-tagging, narrative, multiple-characters, embodiment, and exact tool-contract references. `Convai.GetGuidance` returns a topic's skill reference, Convai tools, and documentation paths, and carries no workflow text of its own. `Convai.GetProjectStatus` reports the tool contract version; the packaged skill manifest records its matching skill version.

## Safe setup workflow

1. Load `Setup` guidance.
2. Read project status.
3. Inspect the open scene.
4. Validate setup.
5. Preview `Convai.SetupConversationScene` with `dryRun=true`, then apply when needed. An explicit setup request already authorizes this safe, undoable mutation.
6. Let the orchestrator reuse one unambiguous target or create standalone `Convai Player` and visible Capsule `Convai Character` placeholders.
7. Default to Audio, hands-free input, automatic connection, inline configuration, and recommended character audio output unless requested otherwise.
8. Follow returned `requiredInputs` only after all independent work is complete; multiple authored candidates are never guessed.
9. Reinspect, validate, and run `Convai.DiagnoseConversation`. Save the scenes you changed, then verify the connection in Play Mode when credentials are configured. Honor explicit restrictions on saves and mode changes.

MCP clients do not discover the skill inside the SDK root on their own, whether you have an Asset Store install under `Assets/Convai SDK For Unity/` or a Unity Package Manager (UPM) install. Open **Convai** > **Home** and pick **AI Coding** from its navigation to:

- check the packaged skill, the compiled Pipeline command declarations and the last Convai handler result in this Editor
- repair unhealthy checks from their inline **Fix** buttons
- manage Claude Code and Codex in the matching **Claude Code** and **ChatGPT / Codex** cards, each with a project skill, project instructions (`CLAUDE.md` or `AGENTS.md`), and the exact **Unity CLI Setup** command for that client
- inspect the Claude and Codex MCP configuration in the shared **Setup Health** section
- explicitly install, update, or remove a sentinel-delimited Convai instruction block for the other clients, in `.cursor/rules/convai-unity-sdk.mdc`, `GEMINI.md`, or `.github/copilot-instructions.md`

## Where the tools come from

| Component | What it provides |
| --- | --- |
| Unity CLI (`unity mcp`) and `com.unity.pipeline` | Generic Editor commands and the Convai tools |
| The `convai-unity-sdk` skill | Task guidance: `/convai-unity-sdk` in Claude, `$convai-unity-sdk` in Codex |

The skill provides workflow guidance. The client needs its own connection to `unity mcp`. MCP can expose Convai tools through groups or as individual tools. From a shell, the same tools are available as `unity command Convai X --arg value`. For failures, object IDs, and timeouts, see the [Convai foundation tool reference](../AgentSkills/convai-unity-sdk/resources/foundation-tools.md).

## Set up the Unity CLI route in an existing project

The Convai tools compile with Pipeline versions from `0.10.0-exp.1` up to but excluding `0.11.0`. The grouped setup below was verified on macOS with Unity CLI `1.0.0`, Pipeline `0.10.0-exp.1`, and Unity `6000.3.21f1`.

You need:

- the Unity CLI (`unity`)
- a Unity sign-in, because installing Pipeline from the registry requires one
- Unity 6000.0.80f1 or later

1. Install Pipeline in the project:

   ```sh
   unity pipeline install --project-path <path> --version 0.10.0-exp.1
   ```

2. Open the matching client card in **Convai** > **Home** > **AI Coding** and copy **Unity CLI Setup**. The command registers the absolute paths to the detected Unity CLI and the open project. Review both paths, especially if you have several CLI versions installed. Run the command in your terminal (PowerShell on Windows). The card defaults to **Grouped tools**. If your CLI lacks `--tool-groups`, select **Individual tools** under **Tool listing** and copy the updated command.

   For Claude Code, the command creates a user-scoped registration. Check the result with `claude mcp get`.

   ```sh
   claude mcp add --scope user --transport stdio unity-editor-mcp -- "/absolute/path/to/unity" mcp --tool-groups --project-path "/absolute/path/to/project"
   claude mcp get unity-editor-mcp
   ```

   For Codex, the command adds only an MCP server entry and preserves your sandbox network policy.

   ```sh
   codex mcp add unity -- "/absolute/path/to/unity" mcp --tool-groups --project-path "/absolute/path/to/project"
   codex mcp get unity
   ```

   If that name already exists, inspect its executable and project path first. Use the chosen name when checking the entry.

3. Keep the Editor open on the target project and start a fresh session in your client. Follow [Verify the connection in your client](#verify-the-connection-in-your-client).

The client starts `unity mcp` itself. You can close the terminal you used for setup.

### Verify the connection in your client

1. In the client's tool list, look for the Convai tool `Convai.GetProjectStatus`.

   - With grouped tools, open the schema for the Convai group that lists `GetProjectStatus` and call that group with `{"command":"GetProjectStatus","args":{}}`. Discover the group by its schema each time you set up a client, because group numbers can change.
   - With individual tools, call `Convai_GetProjectStatus` with no arguments.

2. Check that `pipelineVersion` matches the installed Pipeline package and that `toolContractVersion` matches the highest-numbered `toolContracts` entry in the packaged `skill-manifest.json`.

3. Discover and call `InspectScene` and `ValidateSetup` the same way. Check that the scenes returned by `InspectScene` match the intended project's open scenes. A validation result can report scene issues and still confirm that the client reached the Editor.

If you use both Claude Code and Codex, run these checks from a fresh session in each. Approve the read-only checks if the client prompts. The result of a direct `unity command` call confirms the CLI can reach the Editor, and each client's calls confirm its own connection.

When migrating from Unity AI Assistant, keep the old registration until the new one passes these checks in that client. Then remove the entry whose command launches the legacy relay, reconnect the client, and repeat `GetProjectStatus`.

### The Convai commands in this Editor row

**Setup Health** has one **Convai commands in this Editor** row. Its state always comes with the next step.

CLI detection searches `PATH`, including the stored user and machine `PATH` on Windows, then the usual install folders such as `~/.unity/bin` and `/opt/homebrew/bin`. Click **Recheck** after installing the CLI. The client card shows which executable it selected.

| State | Meaning | Next step |
| --- | --- | --- |
| Unity CLI not found | `unity` is not on `PATH` or in the usual install folders, and no call has reached Convai | Install the CLI, then **Recheck** |
| Pipeline missing | `com.unity.pipeline` is not in the project | **Fix**, which needs a Unity sign-in |
| Pipeline version unsupported | The installed Pipeline is outside the supported range | **Fix** installs the supported version |
| Scripts compiling | Unity is compiling | Wait; the commands are checked when it finishes |
| Convai commands absent | The compiled Pipeline adapter is missing declarations from the shipped catalog | Check the Console for compile errors, then use **Fix** to refresh and recompile |
| Client not configured | Setup Health found no effective Claude Code or Codex entry for this project | Check each client row and register the Unity CLI server where needed |
| Client configuration unreadable | Neither the Claude Code nor the Codex configuration could be read | See the **Claude Code MCP Configuration** and **Codex MCP Configuration** rows |
| Client on a different project | No client is configured for this project, and a Claude Code or Codex `unity mcp` entry is pinned to another project | Run that client's setup command, then **Recheck** |
| Waiting for a Convai result | A client has a matching registration and the Editor is waiting for a Convai handler to return | Verify the connection in that client |
| Convai handler returned a result | Pipeline received a result from a Convai handler in this Editor session | Verify each client you use from its own session |

For a missing or unsupported Pipeline, **Fix** on the **Convai commands in this Editor** row explicitly installs the supported `com.unity.pipeline` package through Unity Package Manager, which needs a Unity sign-in. Unity updates the project manifest/lockfile, recompiles, and may reload the Editor domain. Repair checks the installed version and the compiled declarations against the shipped catalog. With a supported package already installed, **Fix** refreshes and recompiles missing declarations. Repair progress survives an assembly reload. After a minute with a package install still pending, the window shows how to inspect Package Manager. Clicking **Fix** again checks the same request. If Package Manager stays stuck, restart the Editor and check the installed version before retrying. Repair never exits Play Mode automatically.

## ChatGPT / Codex

Open **Convai** > **Home** > **AI Coding** > **ChatGPT / Codex** and install the project skill to `<UnityProject>/.agents/skills/convai-unity-sdk/`. This uses the same stamped installation, updates, rollback, and local-edit protection described in [Claude Code](#claude-code), independently for each client. Removing one client's copy leaves the other intact. The skill includes OpenAI display metadata and the same canonical Convai workflows and references.

Optionally install the managed `AGENTS.md` block. With a verified project mirror, it refers to the skill by name; otherwise it points to the resolved packaged skill. Existing instructions are preserved.

Unity's ChatGPT plugin is optional. Connect Codex to Unity CLI MCP using [Set up the Unity CLI route in an existing project](#set-up-the-unity-cli-route-in-an-existing-project). Complete any connection or trust steps in the client, then invoke `$convai-unity-sdk` and [Verify the connection in your client](#verify-the-connection-in-your-client) before scene authoring.

**Setup Health** reports **Codex MCP Configuration** alongside **Claude Code MCP Configuration**. Both client cards contain **Project Skill**, **Project Instructions** and **Unity CLI Setup**. The Codex row reads `config.toml` in `CODEX_HOME`, or `~/.codex/` when that is not set, and the project's `.codex/config.toml`, where a project value replaces the user value at the same key. It shows **Configured** when an enabled `[mcp_servers.<name>]` entry starts the `unity mcp` server and either has no `--project-path` or pins this project, **Other project** when every such entry pins another project, and **Unable to inspect** when a file cannot be read or parsed. Codex reads a project's `.codex/config.toml` only for a trusted project, which this row does not check. The files are read when the section opens and when you press **Recheck**; raw configuration is never logged. Like the Claude row, it reports configuration only and does not check the connection.

The project skill follows OpenAI's local skill discovery locations. It is for ChatGPT desktop or Codex with access to the project, not a browser-only connection to a local Editor. Installing it does not publish a separate Convai ChatGPT plugin. Verify the actual tool connection in the client. Convai does not modify Codex's MCP configuration.

## Claude Code

Claude discovers skills from the project, not from the SDK root, so the canonical skill needs an explicit project copy. The canonical source stays read-only at `AgentSkills/convai-unity-sdk/` inside the SDK.

**Install** copies that skill to `<UnityProject>/.claude/skills/convai-unity-sdk/` and writes a `.convai-skill.json` stamp beside it that records the skill and SDK versions and a hash of the copied files. A failed install or update restores the previous copy, and line-ending differences do not count as local edits.

| State | Meaning | Action |
| --- | --- | --- |
| Not installed | No mirror in this project | **Install** |
| Installed | Matches its stamp and the installed SDK and skill | **Remove** |
| Stale | Matches its stamp, but the installed SDK version or the source content changed | **Update** |
| Locally modified | Differs from its stamped files | **Replace** or **Remove**, each confirmed |
| Unmanaged | A skill folder Convai did not install, or one with a missing or unreadable stamp | **Replace** or **Remove**, each confirmed |

**Update** always synchronizes the mirror and stamp to the currently installed SDK, whether that version is newer or older. There is no separate downgrade flow and no metadata-only refresh. Locally modified or unmanaged content is never silently overwritten or deleted. **Remove** takes only the verified Convai mirror and leaves other skills, `.claude/skills`, and MCP configuration untouched.

Importing or updating the SDK writes no mirror, modifies no instruction file, and configures no MCP server. Every mutation needs its own button click.

### The mirror is a generated file in your project: commit it or ignore it

The mirror is written into your project root, so on an Asset Store, registry, Git, or tarball install it
shows up as untracked files. Convai does not edit your `.gitignore`; that file is yours. Either choice works:

- Commit it. Teammates get the skill without opening Convai Home, and the stamp still
  reports **Stale** when the SDK moves, so a checked-in copy cannot rot silently.
- Ignore it. Add `.claude/skills/convai-unity-sdk/` or `.agents/skills/convai-unity-sdk/`
  to your `.gitignore` for the clients you use and let each developer install their own copies.

Commit it only as a whole. A mirror missing its `.convai-skill.json` reads as **Unmanaged**, because
without the stamp there is no way to tell a Convai copy from someone's hand-written skill.

### Skill and instruction block do different jobs

Each client has an independent mirror for discovery: Claude uses `.claude/skills/convai-unity-sdk/`
and `/convai-unity-sdk`; Codex uses `.agents/skills/convai-unity-sdk/` and `$convai-unity-sdk`.
The optional `CLAUDE.md` and `AGENTS.md` blocks provide project instructions even when the skill
is not loaded, including for repository refactors, test edits, and documentation work. They point
to the skill, name the [Set up the Unity CLI route in an existing project](#set-up-the-unity-cli-route-in-an-existing-project) section, and keep the two rules on API keys and
transcript text. Every other rule lives only in the skill.

With a verified mirror installed for that client, its instruction block names the skill without a
filesystem path. Otherwise, the block points to the resolved packaged skill. Each client's skill
and instruction controls live together in its own card. Cursor, Gemini, and Copilot have no
Convai-managed mirror destination; their instruction blocks point to the packaged skill.

### Where Claude's MCP configuration is checked

Convai reads, and never writes, the three locations Claude uses:

| Scope | File and entry |
| --- | --- |
| Project-local | `projects[<project path>].mcpServers` in `~/.claude.json` |
| User | Top-level `mcpServers` in `~/.claude.json` |
| Project-shared | `mcpServers` in `<UnityProject>/.mcp.json` |

Entries are enumerated rather than matched by key, so the key is not the contract, and a user-scope registration is recognized with no project-local entry present. Same-name entries follow local over project over user precedence, so an overridden lower-scope entry is not reported as effective.

Both client rows recognize commands that start the `unity mcp` server. Setup and help commands exit without serving tools. A project pin can use `--project-path <path>` or `--project-path=<path>`. Setup Health checks either form against the open project. An omitted pin is allowed. A pin with a missing value is invalid.

**Configured** describes Claude Code’s server entry. To check that Claude Code can use the tools, follow [Verify the connection in your client](#verify-the-connection-in-your-client) in a fresh Claude Code session. Use the Unity CLI to write the client configuration.

## Play Mode, scene saves, and NavMesh bakes

The skill's rule 7 states the policy: enter or exit Play Mode, save the scenes you changed, and bake a NavMesh whenever the task needs it; these need no separate request unless the user restricts them.

A request to set up, configure, or fix a scene authorizes these actions when the task needs them, for example to verify a fix at runtime. Explicit restrictions on these actions still apply. A diagnosis-only request may reproduce a problem in Play Mode but does not authorize repairs or gameplay actions. A repair started from the AI Coding surface refuses to run in Play Mode rather than leaving it.

Update the project skill mirror and managed instructions separately for each client; updating one does not update the other.

The AI Coding surface never starts a repair or writes managed instruction files automatically; each mutation requires its own button click. Managed instruction updates preserve unrelated content, line endings, and Cursor frontmatter.

## Runtime trace privacy

`Convai.TraceRuntimeEvents` stores at most 256 entries in Editor memory. It clears on Play Mode exit and domain reload. Transcript entry changes and spoken lines, and entry text, are excluded unless `captureTranscripts=true` is explicitly requested; spoken lines record only their length. Prefer narrow manager, character, and event filters; stop tracing after reproduction.

## Feature authoring results

The feature Configure tools, Mark Gaze Target, and the two personality-tuning tools share one result contract. `complete` describes whether the request is applied or can be applied in preview; `readiness` describes the current feature state. Read `blockers` for remaining work and `requiredInputs` for missing request fields. Feature-specific values are under `details`, and affected objects are listed in `affectedInstanceIds`. Failures provide `code`, `details`, and `nextSteps`. See [Feature authoring results](../AgentSkills/convai-unity-sdk/resources/foundation-tools.md#feature-authoring-results) for the ordered fields and per-tool details.

## See also

- [Convai Home](convai-home.md): the AI Coding page and Setup Health.
- [Setup](setup.md): the scene setup that the Convai tools automate.
- [Scene Auto Tagger](scene-auto-tagger.md): the Scene Auto Tagger tools and their upload rules.
