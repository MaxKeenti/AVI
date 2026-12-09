# Convai Home

**Convai** > **Home** is the first row of the **Convai** menu. The Convai Home window shows whether the project and the open scene are ready, your account and usage, the AI coding setup, the long-term memory of your characters, and help links. Read it when you start with the SDK or when something in the project setup looks wrong.

## Quick start

1. Open **Convai** > **Home**. The window opens on the **Welcome** page.
2. Follow **Quick Start**: set your API key with **Open Settings**, then run **Add Required Components** and **Validate Scene Setup** under **Scene Setup**.
3. Read **Setup Health**. Each row shows a state and, where the SDK can fix it, a button such as **Create**, **Set Up**, **Enable** or **Sync All**.
4. Press the button on each row that needs attention, then press **Recheck**.
5. Enter Play Mode and talk to a character once Setup Health reports no blockers.

## Components and menus

| Component | Type | Where | What it does |
| --- | --- | --- | --- |
| Convai Home window | None (Editor window) | **Convai** > **Home** | Welcome, Account, AI Coding, Long-Term Memory and Help pages |
| Project Settings page | `ConvaiSettings` | **Convai** > **Settings**, or **Edit** > **Project Settings** > **Convai SDK** | Credentials, runtime defaults and diagnostics; see [Project settings](project-settings.md) |
| Add Required Components | None (menu command) | **GameObject** > **Convai** > **Add Required Components** | Adds `ConvaiManager` and `ConvaiRoomManager` to the open scene |
| Validate Scene Setup | None (menu command) | **GameObject** > **Convai** > **Validate Scene Setup** | Checks the open scene, including TextMesh Pro Essential Resources |

## Welcome and Setup Health

**Setup Health** on the **Welcome** page runs these project checks, with a one-click fix where the SDK can make the change, and then the open scene's checks:

- **API Key** or **Auth Token**: runtime authentication is configured for the selected **Auth Mode**.
- **Settings Asset**: `Assets/Resources/ConvaiSettings.asset` is present. **Create** makes it.
- **Active Input Handling**: the Player setting reads input through the Input System.
- **macOS / iOS Microphone Usage Description**: **Set Up** writes the microphone usage text into the Player Settings. See [macOS microphone permission](platforms.md#macos-microphone-permission).
- **Prepare iOS for Recording**: **Enable** turns on the iOS audio setting that recording and speaker playback need.
- **Android Microphone Permission**: guidance on `RECORD_AUDIO` for projects with a custom manifest.
- **Define Drift**: a Convai scripting define differs between build target groups. **Sync All** sets it everywhere.
- **WebGL Platform**: notes on how the browser transport differs from desktop.

Every fix records an Undo step. **Recheck** runs the project and scene checks again.

## Account

The **Account** page shows **Account Details** (**Plan**, **Plan Expiry** and **Quota Renewal**), the state of your **API Key**, and **Usage** for each metered service. When the usage fails to load, **Refresh** tries again. **Manage In Settings** opens the Convai SDK page in Project Settings, where you enter and validate the key.

## AI Coding

The **AI Coding** page sets up an AI coding agent, such as Claude Code or Codex, to work on the project through Convai tools. It checks the packaged skill and the Unity CLI MCP connection, installs a project copy of the skill for each client, and gives the exact setup command to run. See [AI coding](ai-coding.md).

## Long-Term Memory

The **Long-Term Memory** page needs a saved API key. Paste a character ID from the Convai dashboard under **Character**, and the page lists its **End Users** and, for one end user, their **Memories**:

- **Add**, **Delete Selected** and **Delete All Memories** change the memories of the selected end user.
- **Deactivate End User** and **Deactivate Selected** deactivate end users. Their memories are not deleted.
- **Forget End User…** asks the Convai service to delete the end user's memories with every character you own. **Memory Deletion Requests** lists requests still running, and **Check** asks what is left.
- **Select Character** selects that character so you can change its memory settings in the Inspector.

New memories can take a few seconds to appear after a conversation. See [Long-term memory](long-term-memory.md).

## Help

The **Help** page shows the SDK and Unity versions, links to the Convai dashboard, the documentation, the changelog, the forum and YouTube, and the support email. **Copy Support Info** copies environment details for a support ticket. The copied details never include the API key.

## Common pitfalls

- Opening Long-Term Memory reports **API Key Required** and the window stays on Welcome: no API key is saved. Save a key in **Edit** > **Project Settings** > **Convai SDK**, then open the page again.
- A Setup Health row still shows a problem after its fix: some fixes change Player Settings or defines and recompile scripts. Wait for the compile to finish, then press **Recheck**.
- Memories you just made are missing: memories are written in the background after each reply. Wait a few seconds and press **Refresh** on the **Memories** list.

## See also

- [Setup](setup.md): install the SDK and build your first scene.
- [Project settings](project-settings.md): every field on the Convai SDK page in Project Settings.
- [AI coding](ai-coding.md): connect an AI coding agent through Unity CLI MCP.
- [Long-term memory](long-term-memory.md): identify the player and turn memory on for a character.
- [Platforms](platforms.md): platform permissions and native libraries.
