# Dynamic vision context

Dynamic vision context lets the Convai service continuously sample your published video track into a
rolling frame buffer and attach the freshest frames to model turns. The character then "sees"
recent visuals whenever it replies. Frames ride along on turns and never start one. Read it when a character
should see your camera feed.

It builds on the same session model as [Dynamic context](dynamic-context.md): vision is one input
lane with its own *respond mode*. That mode applies to `TriggerVisionAsync` requests that set no
`RespondMode`, and decides whether they speak, let the model decide, or stay silent context.

## Enable it on the room

Set **Vision** under **Connection** on `ConvaiRoomManager`. This one setting decides the connection type and
every vision field of the connect request:

| Vision | Connection | `vision_input_config` | `vision_prompt_mode` |
| --- | --- | --- | --- |
| `Off` (default) | `audio` | omitted | `"disabled"` |
| `On` | `video` | sent | omitted, so the service uses its default |

Under `On` the service picks how the character's model sees: buffered frame injection, native realtime
video, or the `look` tool. Under `Off` the service turns all visual input off; dynamic text context,
scene descriptions and actions keep working. A group conversation room always connects with audio and
no vision. Start a new session for a change to take effect; joining a room that is already running
does not reconfigure it.

When **Vision** is `On`, the SDK sends `vision_input_config` with the room connect request.
`respond_modes` is always sent regardless of the vision mode. Its `context_update`, `trigger`,
and `scene_metadata` lanes govern non-vision features too. `ConvaiVisionPublisher` publishes its camera or webcam
source on the track named by its **Track Name**, and the connect request names that track for the service to sample. Publish frames already
correctly oriented, because the service never rotates or flips them. The Convai frame sources handle this
for you.

> **Note:** Buffered vision depends on the service's account feature gate and a supported non-realtime model.
> `vision_not_enabled` means this buffer is unavailable. It does not establish whether a native realtime
> model or the `look` tool can see video. The Convai service does not report the effective visual mode
> or its full capabilities in `vision-status`.

## Frame sampling settings

`ConvaiVisionInputSettings` mirrors the service's contract; every value is clamped into the
service's validated range so an Inspector-authored config is never rejected at connect:

| Setting | Wire field | Default | Range |
| --- | --- | --- | --- |
| **Frame Interval (s)** | `sample_interval_secs` | 1.0 | 0.1 to 60 |
| **Frames Per Reply** | `frames_per_turn` | 5 | 1 to 20 |
| **Frames Kept** | `buffer_frames` | 0 (the service default, equal to **Frames Per Reply**) | **Frames Per Reply** to 120 |
| **Custom Frame Spacing** | `sampling_windows` | empty (uniform sampling) | per window: count 1 to 20, interval 1 to 60,000 ms; total count at most **Frames Per Reply** |
| **Max Frame Age (s)** | `staleness_seconds` | 10 | 0.1 to 120 |
| **Max Image Size (px)** | `max_resolution` | 0 = provider default (Gemini 384 px, others 768 px) | 64 to 2048 |
| **Replace Old Frames** | `replace_previous_vision_context` | true | None |

While vision is enabled, the service can attach up to **Frames Per Reply** buffered frames to model turns. Token accounting and provider resolution are service behavior, not a stable Unity SDK contract; use the acknowledgement metadata and current service documentation when estimating cost. Raise **Frames Per Reply** or add sampling windows deliberately.

Sampling windows select non-uniform horizons. For example, two windows of `6 × 300 ms` and
`6 × 1000 ms` (with **Frames Per Reply** at least 12) give dense recent motion plus sparse older context. The service
captures at the fastest window's interval. If window counts exceed the **Frames Per Reply** budget, the
SDK trims them (warning once) instead of sending a config the service would reject.

## Respond modes

`ConvaiRespondMode` (namespace `Convai.Runtime`) is the same vocabulary the
[Dynamic context](dynamic-context.md) API uses. The Convai Room Manager sets the connect-time default for each input
lane under **Vision** > **When The Character Speaks Up**. Every lane, its default and the run-time
`UpdateRespondModeAsync` call are in [Choose a respond mode](dynamic-context.md#choose-a-respond-mode).

| Lane | Inspector row | Default | Meaning of values |
| --- | --- | --- | --- |
| Vision | **Vision Triggers** | `Silent` | Applies to a `TriggerVisionAsync` request that sets no `RespondMode`. `Silent` attaches the frames without speaking; `Auto` lets the model decide (only when idle); `MustRespond` requests a reply, subject to service availability and downgrades |

Sampled frames never start a reply on their own: the service buffers them and attaches them to
the next turn. A `TriggerVisionAsync` request without a `RespondMode` follows the Vision lane, so by
default it attaches frames silently. Set `RespondMode = ConvaiRespondMode.MustRespond` on the
request, as in the example below, when the character should answer.

For a vision trigger, `Auto` arriving while the character is busy or the player is speaking is downgraded
without attaching the requested frames or scheduling a later reply. The acknowledgement reports
`downgraded` and `downgrade_reason`. Dynamic text context has separate reply scheduling and may
report a deferred reply intent; do not infer its behavior from the Vision lane.

## Runtime API

`RequestVisionStatusAsync` and `TriggerVisionAsync` on `ConvaiManager` send a request and wait for
the service's acknowledgement of it. Both return `IConvaiOperation<ServerCommandResult>`. Build the typed
view of an acknowledgement from `result.Extras` with `VisionContextStatusReceived.Create` or
`VisionContextTriggerReceived.Create`. A group conversation refuses `TriggerVisionAsync`, because the
service decides who speaks there; the SDK logs a warning once and completes the operation as `Refused`
without sending the trigger.

```csharp
using Convai.Domain.DomainEvents.Vision;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;
using UnityEngine;

public async void InspectScene(ConvaiManager manager)
{
    // Query the service's frame buffer.
    ServerCommandResult statusResult = await manager.RequestVisionStatusAsync();
    VisionContextStatusReceived status = VisionContextStatusReceived.Create(null, null, statusResult.Extras);
    Debug.Log($"Vision buffer: {statusResult.Status}, {status.Outcome}");

    // Ask the character to look and respond.
    var request = new ConvaiVisionTriggerRequest
    {
        Text = "What changed on the table?",
        RespondMode = ConvaiRespondMode.MustRespond
    };
    request.SetFrameWindow(-5, -1); // the five most recent buffered frames
    ServerCommandResult result = await manager.TriggerVisionAsync(request);
    if (result.Status == ServerCommandStatus.Succeeded)
    {
        VisionContextTriggerReceived outcome = VisionContextTriggerReceived.Create("success", null, result.Extras);
        // Check outcome.Downgraded, AttachOutcome and LlmTriggered before claiming the character saw anything.
    }
}
```

These operations report `NotConnected`, `NotTarget`, `Refused`, `Failed` or `Unanswered` as appropriate.
They do not retry automatically or resend to a different conversation target. Acknowledgements without a matching
`update_id` still raise events, but cannot complete a Vision operation. A success can describe a silent
downgrade, so it does not by itself mean frames were attached or the model ran.

Frame selection on a trigger, in precedence order:

1. `FramePtsIds`: absolute pinning by presentation timestamp (nanoseconds, as echoed in
   `AttachedFramePts` and vision-status acknowledgements). Exempt from the staleness window; a timestamp
   that already left the buffer fails the trigger with `frame_id_evicted`. `null` means no pinned
   selection; an empty list stays empty on the wire and is rejected as `invalid_frame_ids` when frames
   are buffered. It never silently becomes a latest-frame selection.
2. `SetFrameWindow(start, end)`: relative window; negative indices count back from the newest
   frame (`-1` = newest), non-negative from the oldest retained frame. Out-of-range values clamp.
3. Nothing set: the latest fresh frames up to **Frames Per Reply**.

Reusing an `updateId` (constructor argument) makes a request idempotent: the service replays the
original acknowledgement instead of triggering twice while the ID remains in its bounded session cache.
Retry only in the same session and for the same target. A reused status-query ID also returns the cached
snapshot; use a new ID to measure current buffer state.

To change the Vision lane's mode mid-session without reconnecting, call
`manager.UpdateRespondModeAsync(ConvaiRespondModeLane.Vision, mode)`, as described in
[Choose a respond mode](dynamic-context.md#choose-a-respond-mode).

## Acknowledgement views

Await the operation and build a typed view of its acknowledgement, as in the example above. To watch every
vision acknowledgement, including ones no code awaits, subscribe to
`ConvaiManager.Events.OnServerCommandResultReceived` and filter on `CommandType` `vision-status` or
`vision-trigger` (see [Working with events](working-with-events.md)):

```csharp
manager.Events.OnServerCommandResultReceived += e =>
{
    if (e.CommandType != "vision-trigger") return;
    VisionContextTriggerReceived trigger = VisionContextTriggerReceived.Create(e);
    Debug.Log($"Vision trigger {trigger.Outcome}: {trigger.FramesAttached} frames, downgraded={trigger.Downgraded}");
};
```

- `VisionContextStatusReceived` holds the buffer state: `Outcome` (`frames_available`, `buffer_empty`,
  `no_active_video`, `vision_not_enabled`), the selected `ActiveSource`/`ActiveSourceLabel`, and
  `LastFrameAgeMs`. Check `HasLastFrameAge` first: a missing age also reads as zero.
- `VisionContextTriggerReceived` holds the trigger result: requested and actual respond mode and large language model (LLM)
  policy, `Downgraded`/`DowngradeReason`, `FramesAttached`, `AttachOutcome`, the
  `ImageTokensEstimate`, and the exact `AttachedFramePts` added to context. A silent attachment does not prove a model invocation.

Both views expose `VisionBuffer`, the service's frame buffer diagnostics: `RetainedFrames`,
`EvictedFrames`, the `FirstFramePts`/`LastFramePts` window, `LastFrameAgeMs`, `EffectiveFps`,
`SourceActive` and `SourceLabel`. Each is null when the service left it out, and `VisionBuffer` itself is
null when the acknowledgement carried no diagnostics.

A stalled or paused frame source publishes no frames, so the status outcome can drop from
`frames_available` while it lasts. [Permission, pause and stalled capture](vision.md#permission-pause-and-stalled-capture), on the Vision page, says
when the publisher pauses, waits for camera permission, or unpublishes a stalled source.

## Sample

The LipSync Sample ships a vision target rig (colored props in front of the character) and the
`DynamicVisionContextSceneTool` component, a minimal immediate mode GUI (IMGUI) overlay with context-menu actions for
sending status queries and triggers. To get the same checks in any scene, drag
`SamplesShared/Prefabs/UI/Debug/Sample Debug Hub.prefab` in and open its **Vision** drawer.

## Current scope

- Vision config is connect-time only; changing sampling settings requires a reconnect. Respond
  modes can be changed at runtime via `UpdateRespondModeAsync`.
- Group conversations connect with audio only and refuse `TriggerVisionAsync` and `UpdateRespondModeAsync`
  (see [Group conversation](group-conversation.md)).

## See also

- [Vision](vision.md): the publisher, frame sources, WebGL and camera permission
- [Dynamic context](dynamic-context.md): text context, respond modes for every lane
- [Working with events](working-with-events.md): `OnServerCommandResultReceived` and other runtime events
- [Platforms](platforms.md): what each platform publishes and what it needs
