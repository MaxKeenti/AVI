# Troubleshooting

This page covers problems where the scene looks correct but behavior is wrong at run time. Use it when a Convai scene builds and runs but does not behave as you expect.

To find the script for a component, see [Source reference](source-reference.md).

For choosing the right runtime event surface before debugging event behavior, see [Working with events](working-with-events.md).

## Check first

1. Read the Console.
2. Open **Edit** > **Project Settings** > **Convai SDK**.
3. Run **GameObject** > **Convai** > **Validate Scene Setup**.
4. Open **Convai** > **Troubleshooter**, pick the character, and read its findings, each with a one-click fix where one is safe.
5. Check the `ConvaiRoomManager` and `ConvaiCharacter` values in the Inspector.

## Common problems

### The package will not install, or disappears from the project

Symptoms:

- Package Manager reports that the package is not compatible with this version of Unity.
- The package appears to install but no Convai components exist in **Add Component**.
- Errors about the package failing to resolve appear.
- After an Asset Store import, the Console shows compile errors in scripts under `Assets/Convai SDK For Unity/`.

Fix:

- Check your Unity Editor version in **Help** > **About Unity**. The SDK requires Unity 6000.0.80f1 or newer, so
  an earlier 6000.0 patch is refused. See [Supported Unity versions](setup.md#supported-unity-versions).
- After an Asset Store import, confirm the required packages are installed. [Asset Store package](setup.md#asset-store-package)
  lists them. A missing package shows up as compile errors about missing namespaces or types.
- If you imported the Asset Store package over a 4.x install, follow
  [Upgrading an Asset Store install from 4.x](#upgrading-an-asset-store-install-from-4x).

### API key missing or invalid

Symptoms:

- The connection fails immediately.
- Authentication or token errors appear in the logs.

Fix:

- Set the API key in **Edit** > **Project Settings** > **Convai SDK**.

### Character ID missing

Symptoms:

- The character never becomes ready.
- Starting a conversation fails.

Fix:

- Set **Character ID** on the `ConvaiCharacter`.

### No microphone input

Symptoms:

- Player transcripts never appear.
- Microphone publish fails.

Fix:

- Grant microphone permission.
- Confirm the correct input device.
- On WebGL, run over HTTPS or localhost.
- On WebGL, start audio and the microphone from a user gesture.
- On WebGL, if the session reports `audio.mic_permission_denied`, allow the microphone for the site in the browser's
  site settings and start listening again.
- On WebGL inside an iframe, the host page must grant the microphone with `allow="microphone"` on the `<iframe>`;
  without it the browser refuses access without prompting. Hosts you do not control, such as play.unity.com, do not
  grant it, so builds there run with text input only.

### No character audio playback

Symptoms:

- Text and transcripts work, but the character is silent.

Fix:

- Ensure remote audio is enabled for that character.
- Ensure the character has `ConvaiAudioOutput` or a valid `AudioSource` on native platforms.
- On WebGL, playback is browser-routed, not Unity `AudioSource` routed.

### Connect succeeds but the character never becomes ready

Symptoms:

- The room connects.
- No ready event arrives.

Fix:

- Re-check the active Character ID.
- Inspect the logs around session state and character-ready timing.
- Raise **Ready Timeout (s)** on the Convai Character if the environment is slow.

### The model says an action but nothing happens

Symptoms:

- The reply text or transcript says the character did something ("I'll turn on the light").
- Nothing changes in the scene, and there is no error in the Console.

Cause: nothing is set up to run the commands, so the service's command is dropped without an error.

Fix:

- Check **Convai** > **Actions Editor** > **Character Settings**. If the Convai Action Runner
  (`ConvaiActionDispatcher`) is missing, it offers **Add Action Runner**. If your own script runs the
  commands, confirm its subscription to `ConvaiCharacter.OnActionsReceived` is alive.
- Look in the Console for `Received N action command(s) but nothing is set up to run them`, which
  confirms this cause.
- See [When there is no Action Runner](actions.md#when-there-is-no-action-runner).

### The character's body, face or eyes misbehave

Each embodiment feature lists its own symptoms and fixes:

- Body Animation (no idle, never walks, a feature never fires, Console noise): [Common pitfalls](body-animation.md#common-pitfalls).
- Gaze (never looks at the player, stares to one side, eyes never move, ignores an object): [Common pitfalls](gaze.md#common-pitfalls).
- Body Language (never breathes, misplaced component, moves too little): [Common pitfalls](body-language.md#common-pitfalls).
- Emotion (the face does not move or looks frozen): [Common pitfalls](emotion.md#common-pitfalls).
- Lip sync (the mouth does not move or drifts): [Common pitfalls](lip-sync.md#common-pitfalls).

### Handle runtime errors in code or the Inspector

Use:

- `ConvaiManager.Events.OnSessionError` for typed code-driven error handling.
- `ConvaiSessionEventRelay` for Inspector-driven UnityEvent reactions.

Use `OnSessionError` when you want to show fallback UI, trigger telemetry, or react to recoverable versus non-recoverable failures at runtime.

### Background behavior does not match the selected policy

See [Session lifecycle](session-lifecycle.md). `ConvaiManager.Events.OnRuntimeBackgroundStateChanged` reports both the requested and the effective policy.

### A component says "The associated script cannot be loaded" after upgrading

The message means the component's script no longer exists in the project. If it appeared after upgrading the SDK, the component belonged to a part of the SDK that was removed in that release.

Three character modules were removed in 4.5.0, taking six components with them. Select the broken GameObject and check which component it was:

| Was on the character | Replaced by |
|---|---|
| Attention Controller, Focus Target Provider (Default), Attention Dynamic Context Bridge | Convai Gaze (**Add Component** > **Convai** > **Embodiment** > **Gaze**) |
| Dialogue Animation | Convai Body Animation (**Add Component** > **Convai** > **Embodiment** > **Body Animation**) |
| Facial Clip Player, Facial Clip Runtime Player | Convai Emotion micro-expressions (**Add Component** > **Convai** > **Embodiment** > **Emotion**) |

Read the migration notes for 4.5.0 in the [Changelog](../CHANGELOG.md) before removing anything. Each entry says which of your authored assets to keep, which to delete, and which settings have to be re-tuned rather than copied across.

Do not delete the missing component and save. Unity strips a missing script silently on save, which loses the record of what was configured there.

## Upgrading an Asset Store install from 4.x

Importing 5.0 over a 4.x Asset Store install leaves scripts that 5.0 removed in the project, and they stop the
project compiling. Remove the old SDK root first:

1. Back up the project, or commit it to version control.
2. Delete the old SDK root, `Assets/Convai SDK For Unity`. If you moved or renamed it, delete it where it is now.
3. Do not delete `Assets/Convai`. It holds your project's own generated Convai assets and the downloaded native
   libraries.
4. Import 5.0 from **My Assets** in Package Manager.
5. Confirm the Editor version and the required packages, as described in [Asset Store package](setup.md#asset-store-package).
6. Close and reopen the project.

If components then show "The associated script cannot be loaded", see
[A component says "The associated script cannot be loaded" after upgrading](#a-component-says-the-associated-script-cannot-be-loaded-after-upgrading) and read the
migration notes in the [Changelog](../CHANGELOG.md) before removing anything.

## WebGL audio and lip sync alignment

Symptoms:

- WebGL receives audio and lip sync data.
- Playback timing and lip sync animation do not stay aligned.

Cause:

- WebGL lip sync follows the attached `HTMLAudioElement.currentTime`, not Unity `AudioSource` playback.
- A Web Audio analyzer finds the start of each reply; if Web Audio is unavailable or suspended, binding falls back after 500 ms and records `browser_signal_timeout` in lip sync diagnostics.
- Before the browser clock binds, lip sync follows wall-clock time since audio start.
- See [Lip sync](lip-sync.md).

Fix:

- Timing can drift in browser builds, as [Known limitation](platforms.md#known-limitation) states, so check alignment on your target browsers with realistic speech cadence.
- If replies keep binding late, make sure audio was unlocked by a user gesture before the first reply.

## If the Editor behaves strangely

- Recompile scripts.
- Reopen the affected Inspector.
