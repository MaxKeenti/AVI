# Microphone

The SDK captures the player's microphone and sends it to the Convai service so characters can hear the player. This page covers the processing applied to that capture, which device is used, permission, and sessions that never open the microphone. Read it when you tune echo or noise, pick an input device, or run a session with typed input only.

## Quick start

1. Select the GameObject with the Convai Room Manager and open **Listening** > **Microphone**.
2. Leave **Allow Microphone** on for voice input, or turn it off for a text-only room.
3. Turn on **Echo Cancellation** if the game plays through device speakers, especially on Android and iOS.
4. On iOS and macOS, click **Set Up** on the microphone usage description row under **Convai** > **Home** > **Welcome** > **Setup Health**.
5. Enter Play Mode and allow the microphone when the platform or browser asks. The character hears you once the room is connected.

## Microphone processing

Native platforms process the capture with LiveKit's Unity audio processor. **Convai Room Manager** > **Listening** > **Microphone** exposes these settings:

| Setting | Default | Effect |
| --- | --- | --- |
| **Echo Cancellation** | Off | Reduces speaker playback leaking into microphone capture. |
| **Noise Suppression** | On | Reduces background noise, including when echo cancellation is off. |
| **Automatic Gain Control** | Off | Adjusts microphone gain automatically. |

Processing settings are read when the room connects; edits made while connected take effect after reconnecting. Character audio stays in Unity for spatial playback, fades and lip sync. From code, set them on the turn-taking options you connect with:

```csharp
options.LocalAudioPolicy.EnableAcousticEchoCancellation = true;
options.LocalAudioPolicy.EnableNoiseSuppression = true;
options.LocalAudioPolicy.EnableAutomaticGainControl = false;
```

WebGL keeps the browser's microphone processing, and these native controls do not override it; the Inspector disables them while WebGL is the active build target. A custom microphone provider can implement `IMicrophoneAudioProcessing` to report noise suppression and gain settings, processing health, echo cancellation readiness and whether its capture can drain. The Convai Room Manager's `MicrophoneAudioProcessingEnabled`, `IsMicrophoneAudioProcessingAvailable` and `IsMicrophoneAcousticEchoCancellationActive` return null when the provider does not report them. Echo cancellation readiness is an estimate; it does not measure how much echo was removed.

## Device and permission

**Edit** > **Project Settings** > **Convai SDK** > **Runtime Defaults** > **Microphone** picks the default input device by name. **System Default** follows the operating system's device order; use a fixed device only for kiosk or lab setups. On WebGL the browser chooses the device, and the SDK's device list holds one entry, `Default Microphone`.

To ask whether the app may use the microphone, call `ConvaiManager.TryGetPermissionService`, then `GetMicrophoneAccess` or `RequestMicrophoneAccess`. The answer is `Unknown`, `NotRequested`, `Granted`, `Denied`, `NoMicrophone` or `Unavailable` on every platform. Reading it never prompts and never opens the microphone. Platform requirements, such as the iOS usage description and HTTPS on WebGL, are in [Native desktop and mobile](platforms.md#native-desktop-and-mobile) and [WebGL](platforms.md#webgl).

## Text-only sessions

A session whose microphone is not allowed is text-only. The SDK does not open or publish the microphone, so the platform or browser never asks for permission. Typed messages and the character's replies work as usual.

| Member | Use |
| --- | --- |
| `LocalAudioPolicy.AllowMicrophone` (default `true`) | **Allow Microphone** on the room, or `RoomSessionConnectOptions.TurnTaking` for one connect. |
| `ConvaiManager.Audio.SetMicrophoneAllowed(bool)` | Open or close the microphone for the current session, or the next one when none exists. Call it from the main thread. |
| `ConvaiManager.Audio.IsMicrophoneAllowed` | The value in force. With no session, what the next one starts with. |
| `ConvaiManager.Audio.OnMicrophoneAllowedChanged` | Raised on the main thread when the value changes. |

```csharp
// Start text-only, then open the microphone once the player has agreed to use it.
var options = new RoomSessionConnectOptions { TurnTaking = roomManager.EffectiveTurnTakingOptions };
options.TurnTaking.LocalAudioPolicy.AllowMicrophone = false;
await manager.ConnectAsync(options);

// Later, from the main thread:
manager.Audio.SetMicrophoneAllowed(true);
```

The room's setting is a floor. Connect options cannot turn the microphone on in a room that has it off, including a connect that only names the player or one that joins an existing multi-character room; they can still turn it off for one session in a room that allows it. To open the microphone of a text-only room, call `SetMicrophoneAllowed(true)`.

While the microphone is not allowed:

- The automatic microphone start after connecting is skipped, and the session does not enter the platform's voice-processing mode (call audio mode on Android).
- A push-to-talk press is refused: `ConvaiPushToTalkController.Press()` returns `false` and `BlockedReason` says why.
- `StartListeningAsync()` fails with `SessionErrorCodes.AudioMicNotAllowed` and opens nothing.
- `EnableAudioAndStartListening()` only enables audio playback.
- `SetConversationInputModeAsync` still works; the mode applies once the microphone is allowed.
- A device or route change does not reopen the microphone.
- The microphone test in the shipped settings panel requests no permission, disables its record button and reads `Microphone Is Off In This Session`.

`SetMicrophoneAllowed(false)` on a connected session ends a held push-to-talk press, stops listening and unpublishes the microphone. `SetMicrophoneAllowed(true)` opens it the way connecting would have for the active mode: hands-free listens, and push-to-talk prewarms muted or waits for the first press. Opening it can show the permission prompt, so allow it when the player has agreed. In a WebGL build, a session that becomes text-only also stops the browser's capture track, and allowing the microphone again asks the browser for the device again. A granted microphone is what usually lets the browser play the character's voice without a gesture, so a text-only WebGL session relies on a click or an explicit UI action to unlock audio.

The choice belongs to one session. It ends with that session, however it ends, and the next session (including one started by `ReconnectAsync` or `RetryPttAsync`) begins from its own `LocalAudioPolicy.AllowMicrophone`. An application that must stay text-only passes that policy in every connect, or sets the choice again from `OnMicrophoneAllowedChanged`.

## Common pitfalls

- Player transcripts never appear: permission is missing, the wrong device is selected or, on WebGL, the page is not on HTTPS. See [No microphone input](troubleshooting.md#no-microphone-input).
- On a phone in hands-free mode the character interrupts itself: the microphone hears the speaker. Turn on **Echo Cancellation** or use push-to-talk.
- A processing change has no effect: settings apply on the next connection. Reconnect.
- A session meant to stay text-only opens the microphone after a reconnect: the choice ends with its session. Pass `AllowMicrophone = false` in every connect.
- Echo cancellation and gain settings change nothing on WebGL: the browser processes the microphone there.

## See also

- [Turn-taking](turn-taking.md): hands-free and push-to-talk.
- [Barge-in](barge-in.md): interrupting a character, which depends on echo cancellation.
- [Platforms](platforms.md): microphone requirements on each platform.
- [Troubleshooting](troubleshooting.md): audio and connection problems.
