# Convai SDK for Unity documentation

This page lists every page of the SDK documentation, in the order a new user or AI coding agent would read them. Most pages cover one feature or module: what it is, its components and menus, its main API, an example and common pitfalls.

The SDK is published as a Unity Asset Store package, which installs under `Assets/Convai SDK For Unity/`, and as a UPM package, `com.convai.convai-sdk-for-unity`. Paths in these pages are relative to the SDK root, which is one of those two folders. These pages are in the `Documentation` folder under the SDK root: `Assets/Convai SDK For Unity/Documentation/` or `Packages/com.convai.convai-sdk-for-unity/Documentation/`. [Install the SDK](setup.md#install-the-sdk) covers both installs.

## Getting started

- [Setup](setup.md): install from the Asset Store or as a UPM package, open a sample, and set up your own scene for a first conversation.
- [Convai Home](convai-home.md): the **Convai** > **Home** window, with Setup Health, your account, AI coding setup, long-term memory and help.
- [Project settings](project-settings.md): each section of **Edit** > **Project Settings** > **Convai SDK** and the `ConvaiSettings` asset it edits.
- [API entrypoints](api-entrypoints.md): the public entrypoints by task, with examples for the common ones.
- [Working with events](working-with-events.md): choosing the right event surface to react to runtime activity, with recipes.
- [Troubleshooting](troubleshooting.md): a scene that builds and runs but does not behave as expected, with links to each module's pitfalls.

## Conversation

- [Turn-taking](turn-taking.md): hands-free and push-to-talk, your own push-to-talk control, release results and switching modes during a session.
- [Microphone](microphone.md): microphone processing, input device, permission and text-only sessions.
- [Barge-in](barge-in.md): letting the player interrupt a reply, smooth interruption and optional client speech detection.
- [Transcripts](transcripts.md): chat history, live captions, the transcript UI components and service limits.
- [Session lifecycle](session-lifecycle.md): idle warnings, pause, resume and reconnect, and background policy.
- [Multi-character conversation](multi-character-conversation.md): rooms with more than one character, choosing who the player talks to, and changing the roster.
- [Group conversation](group-conversation.md): two to four characters that talk among themselves while the player listens and joins with push-to-talk.
- [Long-term memory](long-term-memory.md): identifying the player, turning memory on for a character and checking that it works.
- [Character versioning](character-versioning.md): pinning a character to a released version, which requests use it, and its limits.

## Context and knowledge

- [Dynamic context](dynamic-context.md): sending game state, events and the attention object to a character during a session.
- [Vision](vision.md): publishing a camera, webcam, passthrough or WebGL game view as a video track, with permission and privacy.
- [Dynamic vision context](dynamic-vision-context.md): service-side frame sampling, respond modes and vision triggers.
- [Narrative design](narrative-design.md): following a character's Narrative Design graph, reacting to section changes and firing triggers.
- [Scene Auto Tagger](scene-auto-tagger.md): naming and describing scene objects as reviewed world objects, in the Editor window or from Editor code.

## Actions

- [Actions](actions.md): the hub, with the concept, the runtime flow, where actions are configured, the 10-minute path and what to check when nothing happens.
- [Actions integration tutorial](actions-integration-tutorial.md): a step-by-step walkthrough from components to your own action behaviors.
- [Actions authoring](actions-authoring.md): the Actions Editor, Scene Knowledge, dynamic action targets and the Troubleshooter's action checks.
- [Actions catalog](actions-catalog.md): every built-in action behavior, grouped into packs.
- [Extending actions](actions-extending.md): the API reference, with every public Actions type and the executor contract for your own action behaviors.

## Embodiment

- [Embodiment](embodiment.md): making a character look alive, presets, character types, shared settings and the map of the modules.
- [Conversation flow](conversation-flow.md): the dialogue state the other modules read, turn-end timing, noticing the player and reactions.
- [Gaze](gaze.md): eye and head contact, what a character looks at, walking gaze and scripted looks.
- [Emotion](emotion.md): facial expression and mood, setting up, tuning and debugging a character's face.
- [Body animation](body-animation.md): idle, talk gestures, walking and pointing on a Humanoid rig.
- [Body language](body-language.md): breathing, posture, weight shifts and co-speech gesturing without clips.
- [Lip sync](lip-sync.md): adding lip sync to a character, profiles and maps, and the drift monitor.

## Tools

- [AI coding](ai-coding.md): the SDK-aware Convai tools for Unity CLI MCP, for Codex, Claude and other AI coding agents.

## Before you ship

- [Server authentication](server-authentication.md): letting authenticated players connect without shipping the Convai account API key in the player.
- [Auth token server example](examples/auth-token-server/README.md): a development-only Python server that mints tokens for the SDK.
- [Platforms](platforms.md): what each native and WebGL target needs, and keeping a stripped IL2CPP player working.
- [Logging](logging.md): custom loggers, log sinks and log context.

## Reference

- [REST API](rest-api.md): which REST client to call for each request, its host and credential, and reading characters from code.
- [Source reference](source-reference.md): where each feature's public types and scripts live in the SDK.

## Sample guides

- [Samples](../SamplesShared/README.md): the sample scenes and the shared sample assets.
- [Sample behaviors](../SamplesShared/Behaviors/README.md): small scripts that react to Convai events, and a minimal action behavior example.
- Multi-character sample: several characters in one room, addressed by looking at them. Its guide is the `README.md` in the sample's folder: `Samples/MultiCharacterSample/` in an Asset Store install, or the folder Package Manager imports the sample into.
- Scene Auto Tagger sample: the Scene Auto Tagger workflow on a generated fixture scene. Its guide is the `README.md` in `Samples/SceneTagger/`, or in the imported sample folder.
- [Runtime debug panels](../SamplesShared/Prefabs/UI/Debug/README.md): sample helpers for inspecting live SDK state.
