# Vision

Vision lets a character see your game. The SDK publishes a video track to the conversation room from a Unity camera, a webcam, a Quest passthrough feed or, in a WebGL build, the game view, and the character can talk about what it sees. Read it when a character should see the scene or the player. What the Convai service does with the frames is on [Dynamic vision context](dynamic-vision-context.md).

## Quick start

1. Select the GameObject with the Convai Room Manager, open **Connection** and set **Vision** to **On**.
2. In the **Convai Vision Setup** dialog, choose **Add Components**. The SDK adds a Convai Vision Publisher and a Camera Vision Frame Source on a child GameObject. If you chose **Later**, the Inspector shows **Vision Needs A Camera Feed**; choose **Add Missing Components** there.
3. On the Camera Vision Frame Source, set **Target Camera** to the camera the character should see through. Left empty, it uses the camera on its own GameObject, then the scene's main camera.
4. Enter Play Mode. Publishing starts after the room connects. The Vision Publisher's **Live** section shows the source and whether it is capturing.

## Components and menus

| Component | Type | Where | What it does |
| --- | --- | --- | --- |
| Vision Publisher | `ConvaiVisionPublisher` | **Add Missing Components** on the Convai Room Manager, or search **Add Component** for Convai Vision Publisher | Publishes its frame source to the room |
| Camera Vision Frame Source | `CameraVisionFrameSource` | **Add Component** > **Convai** > **Vision** > **Camera Vision Frame Source** | Captures a Unity camera; owns the capture **Preset** (**Low Overhead**, **Balanced**, **High Detail**, **Custom**) |
| Webcam Vision Frame Source | `WebcamVisionFrameSource` | **Add Component** > **Convai** > **Vision** > **Webcam Vision Frame Source** | Captures a physical webcam; asks for camera permission on Android and iOS |
| Quest Vision Frame Source | `QuestVisionFrameSource` | **Add Component** > **Convai** > **Vision** > **Quest Vision Frame Source** | Publishes the Quest passthrough camera |
| Vision Debug Preview | `VisionDebugPreview` | **Add Component** > **Convai** > **Vision** > **Vision Debug Preview (Editor Only)** | Shows the picture being published, in the Editor |
| Your frame source | `IVisionFrameSource` | Your own script | Provides any `RenderTexture` as frames |
| Your page canvas source | `IVisionPageCanvasSource` | Your own script | In a WebGL build, names a canvas of the page to publish (a browser camera, a shared tab) |

## Use it from code

| Member | What it does |
| --- | --- |
| `ConvaiVisionPublisher.EnablePublishing(bool)` | Starts or stops publishing without changing the policy |
| `SetPublishPolicy(VisionPublishPolicy)`, `PublishPolicy` | Selects the publish budget, or `Manual` |
| `SetWebGLPublishSource(VisionWebGLPublishSource)`, `WebGLPublishSource` | Selects what a WebGL build publishes: `FrameSource` or `GameView` |
| `publishFrameRateOverride`, `publishBitrateOverride` | Caps on the frame rate and bitrate; 0 uses the policy default |
| `IsPublishing`, `FrameSource` | Whether a track is published, and the source in use |
| `IVisionFrameSourceStatusProvider.State`, `ErrorKind`, `StatusMessage`, `StatusChanged` | A frame source's status, for example `AwaitingPermission` or `Failed` |

Each policy sets a frame rate in frames per second (fps) and a bitrate in bits per second (bps):

| `VisionPublishPolicy` | Frame rate | Bitrate |
| --- | --- | --- |
| `AutoCompatible` (default) | 10 fps | 750,000 bps |
| `HighResponsiveness` | 15 fps | 1,000,000 bps |
| `LowOverhead` | 5 fps | 350,000 bps |
| `Manual` | `AutoCompatible` values | Publishes only after `EnablePublishing(true)` |

The policy controls only what the client sends. It does not reveal which model the Convai service uses.

```csharp
using Convai.Modules.Vision;
using Convai.Runtime.Vision.Publishing;
using UnityEngine;

public sealed class CameraShareToggle : MonoBehaviour
{
    [SerializeField] private ConvaiVisionPublisher publisher;

    private void Start()
    {
        // Wait for the player's consent before the first frame is sent.
        publisher.SetPublishPolicy(VisionPublishPolicy.Manual);
    }

    // Bind to a UI toggle.
    public void SetShared(bool shared) => publisher.EnablePublishing(shared);
}
```

## Settings

| Setting | Component | What it does |
| --- | --- | --- |
| **Publish Mode** (default **Auto Compatible**) | Vision Publisher | The publish policy |
| **Max Publish FPS**, **Max Bitrate (bps)** (default 0) | Vision Publisher | Upper limits on top of the policy; 0 leaves them uncapped |
| **WebGL Publishes** (default **Frame Source**) | Vision Publisher | What a WebGL build publishes |
| **Track Name** (default `unity-scene`) | Vision Publisher | The published track's name; change it only when you publish more than one track |
| **Preset** (default **Balanced**, 1280 x 720 at 15 fps) | Camera Vision Frame Source | Capture size and rate; **Custom** shows **Width**, **Height** and **Frame Rate** |

Leave **Capture Method** on its automatic choice. The other fields explain themselves in their tooltips.

## WebGL

**WebGL Publishes** selects what a WebGL build publishes. Other platforms and Play Mode in the Editor always publish the frame source.

- **Frame Source** (default): the frame source's picture, as on other platforms, published as a camera track. Without a frame source the game view is published.
- **Game View**: the whole game view as the browser shows it, UI included, published as a screen share. The frame source is not started.

What is in the picture of a Camera Vision Frame Source:

- UI drawn on the screen (a **Screen Space - Overlay** canvas) is not in it.
- UI the captured camera draws (a **Screen Space - Camera** or **World Space** canvas) is in it.
- The texture may have any format, linear and high dynamic range (HDR) included. Its alpha is not published: the picture is opaque.

A Webcam Vision Frame Source works in WebGL too. The browser asks the player for the camera, and the page must be served over HTTPS or from localhost. A frame source that implements `IVisionPageCanvasSource` is published from the canvas of the page that it names; its remarks list what the page code must do.

## Permission, pause and stalled capture

Camera permission (Webcam Vision Frame Source on Android and iOS):

- The source asks for the camera when it starts and waits for the player's answer, however long the dialog stays open. While it waits, its `State` is `AwaitingPermission` and the publisher does not time out.
- A refusal ends in `Failed` with `VisionSourceErrorKind.PermissionDenied` and `LastErrorCode` `vision.permission_denied`. The status message says whether the request was denied, denied for good (only the system settings can allow it then) or dismissed without an answer. The last two are Android only; iOS reports only granted or denied.
- Stopping the source while the dialog is open ends the wait. A later answer is ignored and opens no device.

Pause and resume (the SDK's default policy):

- Vision pauses when the application goes to the background and when the runtime is paused for any reason except focus loss, for example by `ConvaiManager.PauseAsync()` or the `PauseTimeline` background policy. Focus loss alone does not pause it, because a permission dialog or a system overlay takes the focus while the camera is wanted.
- A pause unpublishes the track and stops a frame source the publisher started. A frame source your code started keeps running.
- A source still waiting for a permission answer keeps waiting during a pause. A grant that arrives during the pause starts the camera only on resume; a refusal stays, and resuming does not ask again.
- Vision publishes again once the application is in the foreground and every pause other than focus loss has ended.

Stalled capture (texture sources; not a page canvas or the WebGL game view):

- While a texture is published, the publisher checks on every rendered frame that its source raised `FrameReady` within the last 3 s, or three frame intervals at the source's `TargetFrameRate` if that is longer.
- When it did not (an unplugged webcam, a camera that stops delivering), the track is unpublished, one warning is logged, and the source keeps running. Its next frame publishes again.
- Publishing never starts from a frame older than that window, so the character is not shown an old image as live.
- A custom `IVisionFrameSource` must therefore raise `FrameReady` for every new frame, also when the scene is still.

## Privacy

Vision sends pictures of your game, and with a webcam pictures of the player, to the Convai service. Before you ship, decide when the player consents, what the game tells the player while the camera is shared and what your retention policy is, and check each platform's permission behavior. The `Manual` policy lets you publish only after consent.

## Common pitfalls

- The character connects but sees nothing: the room has **Vision** on but no Vision Publisher or no frame source. Choose **Add Missing Components** on the Convai Room Manager.
- The wrong camera is published: more than one frame source is under the publisher. Assign **Source** on the Vision Publisher explicitly.
- A WebGL build shows the camera view, not the game view with its UI: WebGL builds publish the frame source by default. Set **WebGL Publishes** to **Game View** to publish the game view, as earlier versions did.
- No audio in WebGL while video publishes: browsers need a user gesture before audio plays. Start the conversation from a click or a key press.
- The webcam does not start in a WebGL build: the page is not served over HTTPS or from localhost.
- Vision Debug Preview stays empty in WebGL: it previews a frame source, not the game view that a WebGL build publishes without one.
- Capture size is not a project setting: it lives on each Camera Vision Frame Source.
- A group conversation connects with audio only, whatever **Vision** says.

## Working with an AI coding agent

| Tool | What it does |
| --- | --- |
| `Convai.ConfigureRoom` | Sets **Vision** with `visionMode` (`Off` or `On`); refuses `On` while the publisher or frame source is missing |
| `Convai.GetGuidance` | With the topic `Vision`, returns the vision skill reference and documentation paths |

## See also

- [Dynamic vision context](dynamic-vision-context.md): frame sampling, vision triggers and acknowledgements
- [Platforms](platforms.md): what each platform publishes and needs
- [Session lifecycle](session-lifecycle.md): pause, resume and background policy
- [Dynamic context](dynamic-context.md): respond modes for every input lane
