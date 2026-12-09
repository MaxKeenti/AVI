# Lip sync

Lip sync drives a character's face blendshapes from its voice. The Convai service sends mouth animation alongside the audio, and the Convai Lip Sync component plays it in time with what the player hears. Read it when you add lip sync to a character, map it onto a mesh with unusual blendshape names, or check that the mouth keeps up with the voice.

## Quick start

1. Select your Convai character and add **Add Component** > **Convai** > **Lip Sync** > **Convai Lip Sync**.
2. In **Core Setup**, pick the **Profile** that matches the blendshape convention your face mesh uses: **ARKit**, **CC4 Extended** or **MetaHuman**.
3. Add the face meshes to **Target Meshes**, or press **Auto-Find**.
4. Leave **Lip Sync Map** empty to use the profile's default map, or assign your own.
5. Read the component's setup findings and fix anything marked as an error.
6. Enter Play Mode and talk to the character. The mouth moves with the voice, and the **Live** rows show the playback state.

## Components and menus

| Component | Type | Where | What it does |
| --- | --- | --- | --- |
| Convai Lip Sync | `ConvaiLipSyncComponent` | **Add Component** > **Convai** > **Lip Sync** > **Convai Lip Sync** | Plays the service's mouth animation on the target meshes. |
| Lip Sync Map | `ConvaiLipSyncMapAsset` | **Assets** > **Create** > **Convai** > **Lip Sync** > **Lip Sync Map**, or **Create New** in the component's **Core Setup** | Maps a profile's channels onto the blendshape names of one mesh. |
| Default Lip Sync Maps | `ConvaiLipSyncDefaultMapRegistry` | **Assets** > **Create** > **Convai** > **Lip Sync** > **Default Lip Sync Maps** | One default map per profile, plus **Alternative Maps** the Inspector can suggest. The SDK ships one. |
| Lip Sync Validator | Editor window | **Open Lip Sync Validator** in the component's **Core Setup** | Checks a profile's blendshapes against the character's meshes and Lip Sync Map. |
| Lip Sync Drift Monitor | Editor window | **Open Lip Sync Drift Monitor** in the component's **Streaming & Latency** section | Charts how far the mouth runs ahead of or behind the voice while you play. |

Lip sync shares the face with Emotion and Gaze through the Facial Composition Profile, so speech owns the mouth while the rest of the face keeps its expression. See [Facial Composition Profile](embodiment.md#facial-composition-profile).

## Profiles and maps

A profile names the blendshape convention the service animates. The built-in profile IDs are `arkit`, `cc4_extended` and `metahuman`. A map then says which blendshape on your mesh each channel drives.

- The SDK ships a default map for each profile under `SDK/Modules/LipSync/Resources/LipSync/DefaultMaps/` in the SDK root, for example `ConvaiLipSyncDefaultMap_ARKit`.
- A mesh can use a different convention from the profile it is animated with. `ConvaiLipSyncDefaultMap_ARKitToCC4Extended` maps ARKit animation onto a Character Creator 4 mesh, and it is listed under **Alternative Maps** in the shipped Default Lip Sync Maps asset.
- The Inspector counts how many of the current map's channels reach blendshapes your mesh has. When a default or alternative map for the same profile reaches decisively more, it reports **Mapping Does Not Fit This Character** and offers **Use It**. It never switches on its own.
- A map you assign by hand always wins.

## Use it from code

Lip sync runs on its own once the component is set up. These read-only members help with your own UI or checks:

| Member | What it returns |
| --- | --- |
| `ActiveProfile` | The profile the component is running. |
| `EffectiveMapping` | The map in use after falling back to the profile default. |
| `IsPlaying`, `IsFadingOut`, `EngineState` | Playback state: `Idle`, `Buffering`, `Playing`, `Starving` or `FadingOut`. |
| `GetHeadroom()`, `GetTotalBufferedDuration()` | Seconds of animation buffered ahead of playback. |

```csharp
using Convai.Modules.LipSync;
using UnityEngine;

public sealed class LipSyncStatus : MonoBehaviour
{
    [SerializeField] private ConvaiLipSyncComponent lipSync;

    private void Update()
    {
        if (lipSync.EngineState == PlaybackState.Starving)
            Debug.Log($"Lip sync waiting for data, map: {lipSync.EffectiveMapping?.name}");
    }
}
```

## Settings

| Setting | What it does |
| --- | --- |
| **Fade Transition** (default 0.2 s) | How quickly the mouth returns to neutral when the character is interrupted or a reply is canceled. |
| **A/V Sync Offset** (default 0 s) | A fixed shift of the animation against the audio, for stable device or render latency. |
| **Lip Smoothing** (default 0.5) | Reduces high-frequency jitter in lip movements. |
| **Latency Mode** (default **Balanced**) | How much animation to buffer before playing. **Custom** shows **Max Buffered (s)** and **Resume Headroom (s)**. |
| Settle duration (default 0.35 s) | How long the mouth takes to come to rest after the last word. Not shown in the Inspector. |
| Fade-in duration (default 0.1 s) | The ramp into the first frames of a reply; 0 disables it. Not shown in the Inspector. |

## Drift Monitor

The Lip Sync Drift Monitor shows whether the mouth keeps time with the voice.

1. Press **Open Lip Sync Drift Monitor** in the Lip Sync component's **Streaming & Latency** section.
2. Pick the character from the **Character** menu, or enable **Follow Selection**.
3. Enable **Monitor** in the toolbar, enter Play Mode, and talk to the character.
4. Read the readout (the audio timeline target, the clock driving it, engine state, buffered seconds and headroom) and the event log.
5. Drag **Offset Override (Live)** to try an offset in real time. It is restored when cleared or when the window closes.
6. Press **Export CSV** to save every sample and event for offline analysis.

Outside Play Mode the window shows **Not Running**. The monitor is off by default and safe to leave in builds.

## Common pitfalls

- The mouth does not move and the Console warns about the map: the assigned map targets another profile. The component uses the profile's default map instead. Assign a map made for the selected profile.
- No blendshapes move at all: the profile has no default map and none is assigned, or **Target Meshes** is empty. Add the meshes and assign a map; the setup findings name which.
- `mha` does not work as a profile: `mha` is MetaHuman's transport format, not a profile ID. Use `metahuman`.
- The mouth moves only slightly on a Character Creator rig animated as ARKit: the default ARKit map expects ARKit names. Accept **Use It** on the fit suggestion, or assign `ConvaiLipSyncDefaultMap_ARKitToCC4Extended`.
- You need to see what lip sync is doing: set the `LipSync` log category to `Debug` (see [Logging](logging.md)). A reply summary logged at `Warning` means animation frames were missing for that reply.
- Timing drifts in a WebGL build: browser playback follows the page's audio element. See [WebGL audio and lip sync alignment](troubleshooting.md#webgl-audio-and-lip-sync-alignment).

## Working with an AI coding agent

| Tool | What it does |
| --- | --- |
| `Convai.ConfigureLipSync` | Previews or configures lip sync on a character with its existing meshes, a built-in profile and an optional existing map. Never creates or changes assets. |
| `Convai.DiagnoseLipSync` | Reports the component, meshes, blendshape compatibility, map, profile and runtime buffer state. Read-only. |

## See also

- [Embodiment](embodiment.md): how lip sync fits with the other face and body features.
- [Conversation flow](conversation-flow.md): how lip sync tells the character when its reply has ended.
- [Platforms](platforms.md): browser audio and lip sync limits.
