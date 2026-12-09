# Turn-taking

Turn-taking decides when the player is talking. In hands-free mode the microphone stays open and the character replies when the player stops talking. In push-to-talk mode the player holds a key or button, and letting go ends the turn. Read it when you choose a mode, build your own push-to-talk control, handle a release that does not complete, or switch modes while playing. For interrupting a character see [Barge-in](barge-in.md), and for capture and text-only sessions see [Microphone](microphone.md).

## Choose a mode

1. Select the GameObject with the Convai Room Manager.
2. Under **Conversation** > **How The Player Talks**, choose **Hands Free** or **Push To Talk**.
3. For push-to-talk, set **Push To Talk Key**. It can be a keyboard key, `Mouse0` to `Mouse4`, or `JoystickButton0` to `JoystickButton3` (gamepad A, B, X, Y). For any other input, see [Push-to-talk input](#push-to-talk-input).
4. Enter Play Mode. In push-to-talk, hold the key while you speak and let go when you finish.

| Setting | What it does |
| --- | --- |
| **Interrupt On Press** (default on) | Pressing the key while the character speaks cuts it off. |
| **Wait For Reply To Finish** (default on) | Ignores the key until the character has finished its reply. |
| **Wait Timeout (ms)** (default 5000) | Unlocks the key when nothing of the reply has been heard for this long. The wait pauses while the character speaks. |
| **Prepare Microphone** (default **Before First Press**) | **Before First Press** opens the microphone muted when the room connects, so the first press is instant. **On First Press** waits for the key. |

To set the mode for one connection from code, pass `TurnTakingOptions` in the connect options. The room must be disconnected:

```csharp
await manager.ConnectAsync(new RoomSessionConnectOptions
{
    TurnTaking = TurnTakingOptions.CreatePushToTalkDefault()
});
```

## Push-to-talk input

The Convai Manager drives push-to-talk from **Push To Talk Key** through a `ConvaiPushToTalkController` on its GameObject. To use your own input, an on-screen button or a rebindable key, call the controller yourself:

| Member | Use |
| --- | --- |
| `Press()`, `Release()`, `SetPressed(bool)` | Start and end a turn. They return whether the press was accepted locally; the result of the release arrives later. |
| `Press(keepThroughFocusLoss: true)` | Keep the press held when the application loses focus, for a talk control held outside the application (a global hotkey). A pause still ends it. |
| `BlockedReason` | Why the last press was refused, for example while the previous release is still finishing or the character is not ready. |
| `IsPressed`, `State`, `StateChanged` | Whether a press is held and what push-to-talk is doing (`Idle`, `Preparing`, `Capturing`, `Draining`, `AwaitingCommit`, `AwaitingBotTurn`, `Error`). |
| `ConvaiManager.AcquirePushToTalkInput()` | Takes input away from the manager until you dispose the returned lease, so the key no longer presses. |

```csharp
using System;
using Convai.Runtime.Components;
using UnityEngine;
using UnityEngine.EventSystems;

public sealed class TalkButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler
{
    [SerializeField] private ConvaiManager manager;
    private IDisposable _lease;

    private void OnEnable() => _lease = manager.AcquirePushToTalkInput();
    private void OnDisable() { Controller()?.Release(); _lease?.Dispose(); }

    public void OnPointerDown(PointerEventData e)
    {
        ConvaiPushToTalkController ptt = Controller();
        if (ptt != null && !ptt.Press()) Debug.Log(ptt.BlockedReason);
    }

    public void OnPointerUp(PointerEventData e) => Controller()?.Release();

    // A scene that starts hands-free adds the controller later, so look it up on each press.
    private ConvaiPushToTalkController Controller() => manager.GetComponent<ConvaiPushToTalkController>();
}
```

The SDK still ends a press on its own when the application loses focus (unless pressed with `keepThroughFocusLoss`) or pauses, the controller is disabled, the conversation target or input mode changes, or the session disconnects. Follow `IsPressed` and `StateChanged` instead of assuming your press is still held. Push-to-talk needs the Convai Room Manager on the Convai Manager's GameObject.

## Push-to-talk results and recovery

On release, the SDK closes the capture and sends the release to the Convai service under one release ID. The result arrives on `ConvaiRoomManager.PttCommitCompleted` (and `ConvaiPushToTalkController.CommitCompleted`) as a `PttCommitResult`; `ConvaiRoomManager.LastPttCommitResult` keeps the latest.

| Field | Meaning |
| --- | --- |
| `ReleaseId` | The ID of this release. |
| `Status` | `Committed`, `Empty` (nothing was said) or `Failed`. A committed result stays committed even if the service later reports a speech recognition reconnect failure; do not replay that speech. |
| `ResponseId` | The service's response ID, when it sends one. |
| `Reason` | Why a release failed. |
| `ReconnectRequired` | Whether push-to-talk needs a fresh room before the next press. |

| Reason | Meaning | Next press |
| --- | --- | --- |
| `stt_reset_failed`, `stt_reconnect_failed` | Speech recognition on the service failed. | Needs a reconnect. |
| `stt_unmute_superseded` | Another mute replaced the press's unmute. | Accepted. |
| `microphone_not_allowed` | The session became text-only while the press was opening the microphone. | Accepted once the microphone is allowed. |
| `bot_turn_timeout` | **Wait Timeout (ms)** (`TurnCompletionTimeoutMs`) ran out with nothing of the reply heard. `0` turns the timeout off. | Accepted. |
| `llm_no_response` | The character declined to answer. | Accepted. |
| `moderation_flagged` | Moderation blocked the player's input. | Accepted. |
| `session_error` | A service error the SDK does not recover from, or a usage limit. | Depends on the error. |

The wait reasons are also on `ConvaiRoomManager.PttError` and the controller's `BlockedReason` until the next press. A reply that calls tools keeps the wait open until its last round finishes. With `PushToTalkPolicy.AllowSpeechStoppedFallbackAfterSpeechStart` set from code, the reply going silent for 1.5 s after it started speaking also ends the wait.

After a failure that requires a reconnect, call `RetryPttAsync()` on the Convai Room Manager or `RetryAsync()` on the controller. Either ends the session and connects a fresh room; the failed speech is not replayed. In Play Mode the controller's Inspector shows the current state and, when a reconnect is needed, a **Push To Talk Blocked** warning with a **Reconnect** button.

## Release tail

A microphone that can confirm its audio was sent stops as soon as the player lets go. One that cannot, such as the browser microphone in a WebGL build, keeps capturing for `PushToTalkPolicy.ReleaseTailMs` (default 1000 ms, at most 5000 ms) after the release, then mutes and stays ready for the next press. The tail is a safety margin, not a guarantee that the last words arrive. Setting it to `0` mutes at once, which can clip the end of what the player said. Set it in the turn-taking options you connect with:

```csharp
options.PushToTalkPolicy.ReleaseTailMs = 1000;
```

## Switch modes during a session

`ConvaiManager.SetConversationInputModeAsync` changes the mode of the connected room without reconnecting, and `ActiveConversationInputMode` reads the mode in force.

```csharp
public async void SwitchToPushToTalk()
{
    await manager.SetConversationInputModeAsync(ConversationInputMode.PushToTalk).AsTask();
}
```

- It works only while the room is connected. While the room is disconnected, connecting, reconnecting or disconnecting, it fails with `SessionErrorCodes.SessionInvalidState`.
- It is session-scoped. The Convai Room Manager's configured mode and the next session are unchanged, and connect-time overrides such as custom turn detection and the push-to-talk timeout survive the switch.
- `ConvaiRoomManager.ConversationInputModeChanged` reports each change, for UI hints, tooltips or tutorial prompts.

What the player notices:

- Switching to hands-free ends any held press, opens the microphone and starts listening.
- Switching to push-to-talk ends the player's current turn and stops listening until the next press.
- With **Prepare Microphone** on **Before First Press** (`PrewarmMuted`), the microphone stays open but muted; with **On First Press** (`OpenOnFirstPress`), it closes until the next press.

The switch does not reconnect, does not change the room's defaults, and does not turn character speech on or off; `ConvaiManager.SetTtsEnabled(bool)` stays a separate control.

## Common pitfalls

- A switch fails at once: the room is not connected yet, or is connecting or disconnecting. Wait for the connection and retry.
- A switch or target change is refused right after a release: the previous release is still finishing. Retry once `State` returns to `Idle`.
- The microphone does not reopen after a switch on WebGL or mobile: the platform still needs a user gesture before capture, or the device or route changed. Start the switch from a button press.
- The key does nothing: a lease from `AcquirePushToTalkInput()` is still held, or **Wait For Reply To Finish** is waiting for the reply. Check `BlockedReason`.
- The end of the player's sentence is cut off on WebGL: the release tail is too short. Restore the 1000 ms default, and keep holding until you finish speaking.
- When a switch misbehaves, check the session state (`ConvaiManager.Events.OnSessionStateChanged`), `ActiveConversationInputMode`, `ConvaiManager.Audio.IsMicMuted` and whether the platform currently allows audio capture.

## See also

- [Barge-in](barge-in.md): interrupting a character by speaking.
- [Microphone](microphone.md): processing, device, permission and text-only sessions.
- [Group conversation](group-conversation.md): push-to-talk with characters that talk among themselves.
- [Session lifecycle](session-lifecycle.md): pause, resume, reconnect and background policy.
