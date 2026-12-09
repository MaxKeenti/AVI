# Platforms

This page describes how the SDK behaves on native and WebGL targets, what each platform needs from your project, and how to keep a stripped IL2CPP player working. Read it when you build for a platform other than the Editor.

## Designed behavior

| Capability | Native desktop/mobile | WebGL |
| --- | --- | --- |
| Microphone capture | Unity/native transport | Browser capture; HTTPS or localhost required |
| Remote audio | Unity `AudioSource` | Browser-managed playback |
| User gesture for audio | Normally not required | Normally required |
| Video publishing | Texture/camera sources | Texture/camera sources, drawn into a hidden page canvas; the Game view without a frame source or on request; or a page canvas an `IVisionPageCanvasSource` names |
| Spatial audio | Supported by Unity audio routing | Not supported by browser-managed routing |
| Transcripts and built-in UI | Supported | Supported |

## Native desktop and mobile

The native transport is designed for microphone capture, Unity-routed remote audio, video publishing, and lip sync. Products must define when microphone permission is requested, what happens after denial, and how interruption or backgrounding affects the session. iOS requires `NSMicrophoneUsageDescription` in **Edit** > **Project Settings** > **Player**.

A text-only session never opens the microphone; see [Text-only sessions](microphone.md#text-only-sessions).

Test on the target architecture and scripting backend you ship. Only a stripped IL2CPP player shows that the transports are still found by name and that the `link.xml` entries hold; see [IL2CPP code stripping](#il2cpp-code-stripping).

### macOS microphone permission

The SDK checks microphone permission and waits for the macOS permission dialog before creating the conversation microphone. No demo-specific permission script is required. A denial reports `audio.mic_permission_denied`; enable the app under **System Settings** > **Privacy & Security** > **Microphone**, then retry voice capture (relaunch the app if macOS requests it). In Play Mode, the permission belongs to the Unity Editor.

Click **Set Up** on the **macOS / iOS Microphone Usage Description** row under **Convai** > **Home** > **Welcome** > **Setup Health**. This sets Unity's shared macOS and iOS Player Setting to `Convai uses the microphone so players can speak with AI characters.` Unity writes this text to `NSMicrophoneUsageDescription` in the app's `Info.plist`. Setup Health warns when it is missing.

### macOS native libraries

The SDK prepares LiveKit's native library before each Mac build. Intel-only and Apple-silicon-only builds include their matching library. Universal builds combine the downloaded Intel and Apple silicon libraries using macOS `lipo` and include the result as a player-only plugin. The Editor continues to use its matching original library. Generated files stay in the project's downloaded-plugin cache.

If a required library is missing, run **Convai** > **Platform Support** > **Download Native Libraries (All Platforms)** and wait for completion before rebuilding. This downloads both Intel and Apple silicon Mac libraries. On Unity versions where the downloader cannot detect the Mac build architecture, **Download Native Libraries (Active Build Target)** can omit the Apple silicon library when running an Intel Editor. Universal builds require a Mac with `lipo` available.

## WebGL

WebGL uses a distinct browser transport and audio path:

- Playback normally requires a user gesture.
- Microphone capture requires HTTPS or localhost.
- The browser chooses the microphone device. The SDK's device list holds one entry, `Default Microphone`, so the settings panel offers no other choice.
- Remote audio does not route through Unity `AudioSource`.
- Vision publishes the frame source's texture as on native platforms, by drawing it into a hidden canvas of the page that the browser captures. Without a frame source, or with the publisher's **WebGL Publishes** set to **Game View**, it publishes the visible Unity canvas, UI included. To publish a picture the page owns (a browser camera, a shared tab), give the publisher a frame source that implements `IVisionPageCanvasSource`: the canvas element of the page that it names is published. See [Vision](vision.md).

Provide an explicit UI action that calls `ConvaiManager.Audio.EnableAudioAndStartListening()`. Do not rely only on a background scene click in UI-heavy scenes.

A text-only session shows no browser microphone prompt, so it relies on the scene click or that UI action to unlock audio; see [Text-only sessions](microphone.md#text-only-sessions).

### Known limitation

Audio and lip sync timing can drift in browser builds even though both streams arrive. See [WebGL audio and lip sync alignment](troubleshooting.md#webgl-audio-and-lip-sync-alignment).

## Building for a build target that is not the active one

Build a player for the build target that is active in the Editor. Unity takes a player's startup methods only from the assemblies that fit the active build target, and the SDK's browser transport and native transport each exist on one side of the WebGL boundary. A WebGL player built while another platform is active, or another platform's player built while WebGL is active, therefore builds without an error and cannot connect.

The SDK stops such a build with an error. To build for a target that is not the active one:

- In batch mode, start the Editor with `-buildTarget <target>` (for example `-buildTarget WebGL`).
- In a script that builds several platforms in one Editor session, call `EditorUserBuildSettings.SwitchActiveBuildTarget` before each `BuildPipeline.BuildPlayer`.
- With Build Profiles, switch to the profile before building with it.

Builds between two platforms on the same side, such as Android from a Windows Editor, are not stopped.

## IL2CPP code stripping

IL2CPP players remove managed code the linker cannot see being called, and the **Managed Stripping Level** decides how much it removes. The SDK reaches some of its code in ways the linker cannot see: by type name through reflection, from startup methods in assemblies nothing references, and through Newtonsoft.Json, which creates data objects and reads or writes their properties by reflection. This section describes how that code is protected and how to check a build.

### What the SDK protects

The assemblies below are not referenced by `Convai.Runtime` but carry `[assembly: AlwaysLinkAssembly]`, so the linker processes them even when no scene uses them. The Silero client voice activity module, Conversation Flow, Gaze and Lip Sync are always linked because they register themselves from a `RuntimeInitializeOnLoadMethod`; the Silero module and Conversation Flow also carry `[assembly: Preserve]`. The native and WebGL transports and the LiveKit WebGL bridge (`Plugins/client-sdk-unity-web/Runtime/AssemblyInfo.cs`, in WebGL players only) are always linked and carry `[assembly: Preserve]`, because `ConvaiManager` finds the transports by type name and the bridge is reached only through the WebGL transport.

`[assembly: Preserve]`, and `[Preserve]` on a type, keep only the types and their default constructors. Members reached by reflection, such as a transport provider's static `Instance` property, need a `preserve="all"` entry in `link.xml`.

`SDK/link.xml` keeps the rest:

- the transport providers (including their static `Instance` property), controllers and factories that `ConvaiManager` finds by type name
- the Narrative design manager and the Vision publisher
- the protocol payloads, action commands and action configuration types that Newtonsoft.Json reads and writes, all of `Convai.PlatformApi`, `Convai.CoreApi` and `Convai.CharacterApi.Contracts`, and `ConvaiSDK`, whose version the REST client reads by reflection
- the whole LiveKit WebGL bridge

Platform-limited and optional assemblies are marked `ignoreIfMissing`, so a build without them is unaffected.

### What your project must protect

The SDK cannot list types in your own assemblies. At stripping levels that strip your code, check these cases:

- Action behaviors need no entry, because each action reaches its behavior through a scene or prefab reference.
- Connection metadata values are copied through Newtonsoft.Json. Your own classes used as values need the same preservation as any Newtonsoft data type.
- On Quest, `QuestVisionFrameSource` reads `GetTexture` and `IsPlaying` of the Meta XR `PassthroughCameraAccess` component by reflection. If your project never calls them, list them in a `link.xml`.

### How to check a build

For every target you ship, build a stripped IL2CPP player and hold a conversation on the device: connect, speak, hear the reply, and watch lip sync and gaze. If a feature is silent only in the stripped build, lower **Managed Stripping Level** by one step, rebuild, and report the feature to Convai support.

## Embodiment modules

Body Animation, Gaze and Body Language run only inside Unity, with no transport and no platform-specific code, so they behave the same on every platform, WebGL included. Each needs a suitable rig, and movement needs a baked NavMesh; see [Body animation](body-animation.md), [Gaze](gaze.md) and [Body language](body-language.md) for their requirements.

## Vision and camera privacy

If vision is enabled, define consent timing, player messaging, retention policy, and platform-specific permission behavior. See [Vision](vision.md) for setup.

On Android and iOS, `WebcamVisionFrameSource` asks for the camera when it starts and waits for the player's answer, with no fixed delay. A refusal ends in `Failed` with `VisionSourceErrorKind.PermissionDenied`, and the status message says whether the request was denied, denied for good (allow it in the system settings) or dismissed. The last two are Android only; iOS reports only granted or denied.

## See also

- [Microphone](microphone.md): device selection, permission and text-only sessions.
- [Vision](vision.md): publishing a camera or texture to the character.
- [Session lifecycle](session-lifecycle.md): what happens when the app loses focus or goes to the background.
- [Troubleshooting](troubleshooting.md): symptoms and fixes, including WebGL audio.
