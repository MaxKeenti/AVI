# Samples

The package contains optional sample scenes plus shared sample assets. The SDK's default embodiment profiles and female clip library live in the package-root `Defaults/` folder, not here. Do not delete `SamplesShared/` wholesale: the `Defaults/Animations/Female/` clips copy their Humanoid Avatar from `Characters/Sofia/Sofia.Fbx`, and the sample scenes reference the rest.

If you are integrating Convai, start with:

- [Setup](../Documentation/setup.md)
- [Source reference](../Documentation/source-reference.md): a map from each feature to its scripts for the whole package

## Choose a sample

| What you are trying to do | Start here |
| --- | --- |
| Get a native “hello world” scene working | Basic Sample: `Scenes/Basic Sample.unity` |
| Validate browser permission/connect flow (WebGL build) | Basic Sample: `Scenes/Basic Sample.unity` |
| Try the cinematic LipSync demo | LipSync Sample: `Scenes/LipSync Sample.unity` |
| Hook transcripts into gameplay triggers/actions | [Sample behaviors](Behaviors/README.md), [Actions](../Documentation/actions.md), [Actions integration tutorial](../Documentation/actions-integration-tutorial.md) |
| Compare the engineer, newcomer, and designer event paths | [Working with events](../Documentation/working-with-events.md) and `SamplesShared/Scripts/Events/` |

## Folder overview

- `SamplesShared/`: shared sample-owned code and assets.
- `SamplesShared/Profiles/Character/`: Sofia's emotion and gaze profiles.
- `Defaults/Embodiment/` (package root): the SDK's default embodiment module profiles (Body Animation, Body Language, Conversation Flow, Emotion, Gaze), their dependencies (clip set, overlay mask, emotion taxonomy) and the shared character preset; `Defaults/Animations/Female/` holds the clip library. It is deliberately not a `Resources` folder: nothing loads them by resource path, and a `Resources` folder would force-include the whole motion library into every player build.
- `SamplesShared/Characters/Sofia/`: the Sofia character used by the LipSync and Multi-Character samples.
- Basic Sample: minimal single-character demo and its Basic-only scene assets.
- LipSync Sample: LipSync demo scene for the Universal Render Pipeline (URP) and its sample-local assets.
- Multi-Character Sample: shared-room and group-conversation scenes.
- Scene Auto Tagger sample: Scene Auto Tagger authoring walkthrough.
- `SamplesShared/Behaviors/`: shared sample behavior and action-executor implementations; use [Actions](../Documentation/actions.md) for current action runtime semantics.
- `SamplesShared/Scripts/Events/`: event-surface examples (`TypedEventLoggerSample`, `TranscriptListenerSample`, relay-driven samples).
- `SamplesShared/Scripts/Runtime/`: runtime examples (`RuntimeCharacterSpawner`).
- `SamplesShared/Scripts/UI/Settings/`: sample settings-panel bootstrap (`SettingsHandler`).
- `SamplesShared/Scripts/UI/DynamicContext/`: Sample Debug Hub dynamic-context drawer (`DynamicContextDebugPanel`).
- `SamplesShared/Prefabs/UI/Debug/`: drag-in runtime panels for emotion and dynamic-context visualization.
- `SamplesShared/Scripts/UI/Utilities/`: sample interaction and billboard helpers.

For WebGL validation, build `Scenes/Basic Sample.unity` from the Basic Sample to WebGL and follow the browser gesture/HTTPS requirements in [Platforms](../Documentation/platforms.md).

> **Note:** The LipSync sample depends on the Unity Universal Render Pipeline (URP). The Convai package manifest does not declare a URP dependency, so the project that opens the sample must have URP installed.

> **Note:** Reusable UI prefabs (settings panel, transcript UI, notifications) ship with the package under `Prefabs/` (from the package root, same folder that contains `SDK/` and `Samples/`).

Event-system reference scripts live under `SamplesShared/Scripts/Events/`:

- engineer path: typed `ConvaiManager.Events`
- newcomer path: transcript UI/listener path
- designer path: relay-driven UnityEvent examples

Shared UI reference scripts live under `SamplesShared/Scripts/UI/`:

- `Settings/SettingsHandler.cs` wires the package `SettingsPanel` prefab to the `ConvaiManager` settings services; the panel stays inactive and logs a warning when the scene has no `ConvaiManager`.
- `DynamicContext/DynamicContextDebugPanel.cs` powers the Sample Debug Hub dynamic-context drawer.
- `SamplesShared/Prefabs/UI/Debug/Sample Debug Hub.prefab` is the recommended sample debug launcher (emotion, dynamic context, vision, body-language drawers).
- `SamplesShared/Prefabs/UI/Debug/Emotion State Debug Panel.prefab` shows emotion events from the Convai service beside resolved face output.
- `SamplesShared/Prefabs/UI/Debug/Dynamic Context Debug Panel.prefab` sends and inspects dynamic-context state, events, attention, raw updates, and acknowledgments (ACKs) from the Convai service; [Dynamic context](../Documentation/dynamic-context.md) explains each control.

## For developers

Treat these as reference implementations. Copy what you need into your project, then customize.

All sample code lives under the `Convai.Sample` namespace root. Shared scripts are in the `Convai.Sample` and `Convai.Sample.Camera` assemblies; Multi-Character scripts are in `Convai.Sample.MultiCharacter`. The sample assemblies:

- reference core SDK assemblies
- are intended to remain sample-owned

Sample ownership is intentionally explicit:

- The Basic Sample should only own Basic-sample-specific scenes/assets.
- The LipSync Sample should only own LipSync-sample-specific scenes/assets.
- Anything reused across both samples should live in `SamplesShared/` or remain a deliberate core package asset.
- Basic and LipSync should not reference each other directly.

## Local server authentication demo

A zero-dependency Python token server, its tests, and step-by-step setup are in [Auth token server example](../Documentation/examples/auth-token-server/README.md). Unity connects to it through the auth-token endpoint in Project Settings, so no sample script is needed. The Python process holds the Convai API key; Unity never does.
