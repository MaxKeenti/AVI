# Setup

This page is the shortest path from package import to a working conversation, for anyone adding Convai characters to a Unity project.

[Source reference](source-reference.md) lists components and script paths for this package.

If setup fails, go to [Troubleshooting](troubleshooting.md).

## Prerequisites

- A Convai API key.
- At least one Character ID from the Convai dashboard.
- Unity 6000.0.80f1 or newer (see [Supported Unity versions](#supported-unity-versions)).
- [TextMesh Pro Essential Resources](#textmesh-pro-essential-resources) imported.

## Install the SDK

The SDK is published in two forms with the same SDK and samples: the Unity Asset Store package, which is the
main channel, and a UPM package. Paths in these pages are relative to the SDK root: `Assets/Convai SDK For Unity/`
for an Asset Store install, or `Packages/com.convai.convai-sdk-for-unity/` for a UPM install.

### Asset Store package

1. Add the Convai SDK to your assets on the Unity Asset Store.
2. In the Package Manager window, open **My Assets**, select the Convai SDK, then download and import it.
   The SDK installs under `Assets/Convai SDK For Unity/`. You can move or rename that folder afterward; the SDK's
   Editor features find it in its new place.
3. Check the Editor version in **Help** > **About Unity**. It must be 6000.0.80f1 or newer.
4. In Package Manager, confirm that these packages are installed at the listed version or newer, and add any that
   are missing by name:

   | Package | Version |
   |---|---|
   | `com.unity.ai.inference` (Inference Engine) | 2.2.1 |
   | `com.unity.collections` | 2.6.8 |
   | `com.unity.nuget.newtonsoft-json` | 3.2.2 |
   | `com.unity.ugui` | 2.0.0 |
   | `com.unity.inputsystem` | 1.19.0 |
   | `com.unity.modules.ai` (built-in AI module) | 1.0.0 |
   | `com.unity.modules.xr` (built-in XR module) | 1.0.0 |

The samples are already in the project; see [Open a sample](#open-a-sample).

To upgrade an Asset Store install from 4.x, follow
[Upgrading an Asset Store install from 4.x](troubleshooting.md#upgrading-an-asset-store-install-from-4x) first.

### UPM package

Add the package `com.convai.convai-sdk-for-unity` in Package Manager from the registry, Git URL or tarball you
were given. The package declares its minimum Unity version and its dependencies, so Package Manager refuses to
install it on an older Editor and installs the required packages with it. Import samples from the package's
**Samples** tab in Package Manager.

## TextMesh Pro Essential Resources

Convai's UI prefabs and fonts use TextMesh Pro. Unity does not ship TextMesh Pro's runtime shaders
and default font inside a package. Unity unpacks them into your own `Assets/TextMesh Pro/` folder on
request, once per project. This is a Unity step, and Convai's UI cannot render without it: opening a scene that contains Convai UI raises a `NullReferenceException` inside
TextMesh Pro instead of looking unstyled.

Import them with **Window** > **TextMeshPro** > **Import TMP Essential Resources**. Most projects already
have them, because Unity offers the import the first time you add any TextMesh Pro component.

**GameObject** > **Convai** > **Validate Scene Setup** checks for them and offers to run the importer.

## Supported Unity versions

The SDK requires Unity 6000.0.80f1 and is verified to compile on every Unity 6 stream up to
and including 6000.6.

| Editor | Status |
|---|---|
| 6000.0, the Unity 6 long-term support (LTS) release | Supported from 6000.0.80f1, the minimum and the version the SDK is developed on |
| 6000.1 | Supported |
| 6000.2 | Supported |
| 6000.3 | Supported |
| 6000.4 | Supported |
| 6000.5 | Supported |
| 6000.6 | Supported |

The SDK reads input only through the Input System, so **Edit** > **Project Settings** > **Player** > **Other Settings** > **Active Input Handling**
must be **Input System Package (New)** or **Both**. Projects set to **Input Manager (Old)** get a warning
in Setup Health. A push-to-talk key can be a keyboard key, `Mouse0` to `Mouse4`, or
`JoystickButton0` to `JoystickButton3` (gamepad A, B, X, Y). For any other input, call
`ConvaiPushToTalkController.SetPressed` from your own code.

## Open a sample

The SDK has four samples. In an Asset Store install they are already in the project under `Assets/Convai SDK For Unity/Samples/`. In a UPM install, import each one from the package's **Samples** tab in Package Manager, which usually copies it under `Assets/Samples/Convai ...`; if unsure, search the Project window for the scene name.

| Sample | Scene inside the sample folder | Use it to |
| --- | --- | --- |
| Basic Sample | `Scenes/Basic Sample.unity` | Get a first conversation working. Start here. |
| LipSync Sample | `Scenes/LipSync Sample.unity` | See lip sync on a high-quality character. It needs the Universal Render Pipeline (URP). |
| Multi-Character Sample | `Scenes/MultiCharacterSample.unity` and `Scenes/GroupConversationSample.unity` | Talk to several characters in one room, or listen to a group conversation. |
| Scene Auto Tagger | None; **Convai** > **Samples** > **Create Scene Auto Tagger Demo Scene** generates one | Try [Scene Auto Tagger](scene-auto-tagger.md) on a fixture scene. |

To run the Basic Sample:

1. Open `Scenes/Basic Sample.unity` inside the Basic Sample folder.
2. Set your API key in **Edit** > **Project Settings** > **Convai SDK**.
3. Select the sample `ConvaiCharacter` and set **Character ID**.
4. Press Play and connect.

[Samples](../SamplesShared/README.md) describes every sample and the shared sample assets.

## Integrating your own scene

### Step 1: Add the required scene objects

Run **GameObject** > **Convai** > **Add Required Components**.

This ensures the scene contains:

- `ConvaiManager`
- `ConvaiRoomManager`

Then add manually:

- `ConvaiPlayer` on the player object
- `ConvaiCharacter` on each character
- `ConvaiAudioOutput` on characters that should use Unity audio playback

More than one `ConvaiCharacter` in the scene needs no further setup. Every active one joins the
room, and the player addresses whichever they are looking at. See [Multi-character conversation](multi-character-conversation.md).

### Step 2: Configure project defaults

Open **Edit** > **Project Settings** > **Convai SDK** and set at least **API Key**.

Recommended while integrating:

- Set **Global Log Level** to **Info**.
- Keep **Environment** at **Production** unless Convai support directs otherwise. **Realtime Server URL** appears and applies only when **Environment** is **Custom**.

See [Project settings](project-settings.md) for the full reference.

Before shipping, switch to Auth Token mode so the account API key is not included in the player. If the game has its own player login system, follow [Server authentication](server-authentication.md) to exchange the player's login token through your game server for a short-lived Convai token.

### Step 3: Choose a conversation mode

On `ConvaiRoomManager`, use the Inspector as your main setup surface:

- **Hands Free**
  - Recommended starting point.
  - Uses SDK-default smart turn.
- **Push To Talk**
  - Exposes a scene-level push-to-talk key plus the common push-to-talk options.
  - The built-in runtime push-to-talk controller is driven automatically from the room settings.

From code, `PushToTalkPolicy.ReleaseTailMs` (default 1000 ms) is how long the microphone keeps capturing after the push-to-talk control is released, where the platform cannot report that its sent audio drained; see [Release tail](turn-taking.md#release-tail). For switching modes while a session runs, see [Turn-taking](turn-taking.md); for the microphone, see [Microphone](microphone.md); for interrupting a character, see [Barge-in](barge-in.md).

Use `ConvaiRoomManager` for normal scene setup. `ConvaiManager` stays in the scene as the runtime facade for connection, events, audio, and transcript APIs.

For low-level room/session controls, open `ConvaiRoomManager`.

### Step 4: Configure each character

On each `ConvaiCharacter`, set **Character ID** and an optional **Character Name**. To pin a released character
version, see [Character versioning](character-versioning.md).

A character configured this far talks but does not move or look at you. Add any of these components to the character:

- Body Animation (**Add Component** > **Convai** > **Embodiment** > **Body Animation**): idle, talking gestures and optional walking for a Humanoid rig. Press **Set Up This Character** in its Inspector. See [Body animation](body-animation.md).
- Gaze (**Add Component** > **Convai** > **Embodiment** > **Gaze**): the character looks at the player, glances away and blinks, with no further setup. See [Gaze](gaze.md).
- Body Language (**Add Component** > **Convai** > **Embodiment** > **Body Language**): breathing, weight shifts and posture while the character listens and talks. See [Body language](body-language.md).
- Convai Lip Sync (**Add Component** > **Convai** > **Lip Sync** > **Convai Lip Sync**): moves the face in time with the character's voice. See [Lip sync](lip-sync.md) for its setup.

### Step 5: Start a conversation

`ConvaiCharacter.StartConversationAsync` connects the room if needed and waits until that character is
ready. `ConvaiManager.DisconnectAsync` ends the conversation:

```csharp
using Convai.Runtime.Components;
using UnityEngine;

public sealed class StartStopExample : MonoBehaviour
{
    [SerializeField] private ConvaiManager manager;
    [SerializeField] private ConvaiCharacter character;

    public async void StartConversation() => await character.StartConversationAsync();
    public async void EndConversation() => await manager.DisconnectAsync();
}
```

For scene-level events, audio, room control, and transcript APIs, use `ConvaiManager`.

See [API entrypoints](api-entrypoints.md) for the recommended API by task and [Working with events](working-with-events.md) for the event-system integration guide.

## Room settings

Room and character settings live on `ConvaiRoomManager` and `ConvaiCharacter`. To reuse them across scenes, make a prefab.

For turn-taking specifically:

- `ConvaiRoomManager` is the scene setup surface.
- A per-call `ConvaiManager.ConnectAsync(RoomSessionConnectOptions)` overrides it when you need explicit runtime control.

For voice activity detection (VAD) on the Convai service specifically:

- Configure it under **Listening** > **Voice Detection** on `ConvaiRoomManager`.
- **Thresholds** set to **Server Default** (the default) omits `vad_params` from the connect payload, and the Convai service applies its own defaults. **Custom** sends your own thresholds.
- Custom values are sent as `vad_params` on connect only (not mid-session).
- This affects the Convai service's Silero VAD on the discrete large language model (LLM) and speech-to-text (STT) path; it is separate from the **Listening** > **End Of Turn** smart-turn settings and from push-to-talk turn ending.
- When hands-free smart turn is active, the Convai service may clamp `stop_secs` to 0.2 s even if you send a higher value.

## Long-term memory

A character can remember a player across sessions when it has long-term memory turned on and the game sends the same end-user ID for that player each time. See [Long-term memory](long-term-memory.md) for identifying the player, turning memory on and checking that it works.

## First successful run checklist

- The API key is set.
- The scene contains one `ConvaiManager`.
- The scene contains one `ConvaiPlayer`.
- At least one `ConvaiCharacter` has a valid **Character ID**.
- Characters that should play audio have an `AudioSource` or `ConvaiAudioOutput`.
- Microphone permission is granted on the target platform.

## See also

- [API entrypoints](api-entrypoints.md): the recommended API for each task.
- [Working with events](working-with-events.md): the event-system integration guide.
- [Project settings](project-settings.md): the full reference for project defaults.
- [Platforms](platforms.md): platform behavior, permissions and IL2CPP stripping.
- [Convai Home](convai-home.md): Setup Health, account, AI coding and help.
- [Long-term memory](long-term-memory.md): let characters remember players across sessions.
- [Troubleshooting](troubleshooting.md): problems where the scene looks correct but behavior is wrong.
- [Actions](actions.md): once conversation works, give the character actions it can perform in your scene.
- [Embodiment](embodiment.md): make the character look alive: where it looks, what it feels, how it moves.
- [Body animation](body-animation.md): idle, talk gestures, walking and pointing for a Humanoid character, from one
  button.
- [Body language](body-language.md): breathing, posture, weight shifts and co-speech gesturing that keep the body
  alive between and during those clips.
- [Gaze](gaze.md): where the character looks, and what it notices.
