# Session lifecycle

Use `ConvaiManager` for idle handling, explicit pause/resume/reconnect, and application background policy. This page is for integrators who handle idle players, pauses, reconnects or an application that goes to the background.

## Idle warning and deadline events

The Convai service warns before it closes an idle session and says how many seconds remain. Unity exposes the warning as:

- `ConvaiManager.Events.OnUserIdleWarningReceived`
- `ConvaiSessionEventRelay.OnUserIdleWarning`

The manager also calculates a one-shot local deadline from that explicit countdown and exposes:

- `ConvaiManager.Events.OnUserIdleTimeoutElapsed`
- `ConvaiSessionEventRelay.OnUserIdleTimeout`

`OnUserIdleTimeoutElapsed` is a client-side deadline signal for timeout UI and recovery workflows. It is not confirmation that the service closed the room. When the service ends an idle session it first announces it, exposed as `ConvaiManager.Events.OnSessionEndingReceived` with the reason (`idle_timeout`) and whether the conversation can be resumed. The room then closes; the SDK does not rejoin it, and the next connect starts a fresh room, resuming the character's conversation when session resume is on. Use `ConvaiManager.Events.OnSessionStateChanged` as the authoritative transport state.

Voice, text, trigger, and dynamic-context activity already reset the service's idle tracking. For UI-only activity after a warning, call `ResetIdleTimer()`:

```csharp
private void HandleIdleWarning(UserIdleWarningReceived warning)
{
    ShowIdlePrompt(warning.RemainingSeconds);
}

public async void ContinueSession()
{
    ServerCommandResult result = await manager.ResetIdleTimer();
    if (!result.WasSent)
        ShowReconnectPrompt();
}
```

The call completes with the service's answer. `WasSent` is false, and the result completes at once, when no connected room can accept the reset. `Unanswered` means no answer came in time, not that the reset was refused.

To reset the timer without code, add **Add Component** > **Convai** > **Convai Idle Reset Driver** to a GameObject in the scene. After an idle warning, and only then, it calls `ResetIdleTimer()` when the player presses a key, clicks or taps; voice and text already count as activity. **Monitor Keyboard Input**, **Monitor Mouse Input** and **Monitor Touch Input** (each default on) choose which input counts, **Retry Cooldown Seconds** (default 3) spaces retries while no room can accept the reset, and `ReportUiActivity()` reports activity from your own UI callbacks.

## Explicit session controls

```csharp
await manager.PauseAsync();
await manager.ResumeAsync();
await manager.ReconnectAsync();
```

- `PauseAsync` pauses Convai character audio, shipped transcript presentation, and runtime modules while leaving the room connected.
- `ResumeAsync` removes only the manual pause reason. A simultaneous application-background pause remains active until Unity reports foreground state.
- Disabling the `ConvaiManager` component or its GameObject after it has started adds a scene-transition pause reason, with the same effect as `PauseAsync`; enabling it again removes that reason. Destroying the manager clears every pause reason.
- Vision publishing pauses when the application goes to the background and for `PauseAsync` or any other pause reason except focus loss; focus loss alone does not pause it. See [Permission, pause and stalled capture](vision.md#permission-pause-and-stalled-capture).
- `ReconnectAsync` performs an explicit disconnect/connect cycle and uses the configured session-resume and reconnect settings.

## Background policy

Set the project default under **Edit** > **Project Settings** > **Convai SDK** > **Runtime Defaults** > **Background Policy**, or change the active manager at runtime:

```csharp
await manager.SetBackgroundPolicyAsync(RuntimeBackgroundPolicy.MuteButCatchUp);
```

Subscribe to `OnRuntimeBackgroundStateChanged` to observe the requested and effective policy. They can differ when a platform cannot implement the requested behavior.

| Policy | Character audio | Canonical transcript history | Shipped transcript presentation | Lip sync |
| --- | --- | --- | --- | --- |
| `ContinueAudibly` | Continues; background execution is requested | Continues | Continues | Continues against the live audio clock |
| `PauseTimeline` (**Pause Playback** in the Inspector) | Convai `AudioSource` playback pauses; unrelated game audio is untouched | Continues ingesting room events | Hidden while paused, then replays current state on resume | Presentation ticks pause; ingress remains bounded and resume re-anchors to available audio, so expired buffered data can be skipped |
| `MuteButCatchUp` | Locally muted while playback advances | Continues | Continues | Continues; returning to foreground resumes at live time rather than replaying missed presentation |

Platform behavior:

- `ContinueAudibly` and `MuteButCatchUp` set `Application.runInBackground` while active, but an operating system or browser may still suspend or mute the process.
- WebGL audio is browser-routed rather than owned by Unity `AudioSource`, so `PauseTimeline` uses the effective fallback `MuteButCatchUp`. The state-change event reports both values.
- `PauseTimeline` is a presentation pause, not a request to stop generation on the service or transcript ingestion.

The manager applies the selected policy to both `OnApplicationPause` and focus-loss transitions without double-pausing when Unity reports both callbacks.

## See also

- [Working with events](working-with-events.md): recipes for idle warnings and session state.
- [Project settings](project-settings.md): the project's default background policy.
- [Vision](vision.md): what pauses camera publishing.
- [Troubleshooting](troubleshooting.md): connection and reconnect problems.
