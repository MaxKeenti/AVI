# API entrypoints

This page lists the public entrypoints of the SDK by task, with examples for the common ones. Use the highest-level API that solves your task.

To find the script that defines a type, see [Source reference](source-reference.md).

## Recommended entrypoint by task

| Goal | Use | Notes |
| --- | --- | --- |
| Scene-level runtime, room, audio, and event ownership | `ConvaiManager` | Default Unity entrypoint |
| Connect, disconnect and reconnect the room | `ConvaiManager.ConnectAsync`, `DisconnectAsync`, `ReconnectAsync` | The one connection path; `ConnectAsync(RoomSessionConnectOptions)` overrides the Inspector setup for one connect |
| Idle handling, pause/resume, and background policy | `ConvaiManager` | See [Session lifecycle](session-lifecycle.md) |
| Room audio controls, microphone mute, and WebGL audio unlock | `ConvaiManager.Audio` | High-level room audio facade |
| Show the microphone level, a weak connection, or "waiting for the reply" in your own UI | `ConvaiManager.Audio.MicrophoneLevel`, `ConvaiManager.ConnectionQuality`, `ConvaiManager.IsAwaitingReply` | Live readings; their changes are on `ConvaiManager.Events`; see [Use `ConvaiManager` for the live readings a conversation UI shows](#use-convaimanager-for-the-live-readings-a-conversation-ui-shows) |
| Typed room-wide events (session, speech, turns, emotions, actions) | `ConvaiManager.Events` | Primary reactive event surface; transcript text is on `ConvaiManager.Transcripts` |
| No-code event reactions in the Inspector | `ConvaiSessionEventRelay`, `ConvaiTranscriptEventRelay`, `ConvaiCharacterEventRelay` | Recommended designer path |
| Switch between hands-free and push-to-talk on an active session | `ConvaiManager.SetConversationInputModeAsync` | No reconnect; see [Switch modes during a session](turn-taking.md#switch-modes-during-a-session) |
| Run a session text-only, with the microphone never opened | `ConvaiManager.Audio.SetMicrophoneAllowed` | See [Text-only sessions](microphone.md#text-only-sessions) |
| Scene setup in the Inspector | `ConvaiRoomManager` | Configure conversation mode, push-to-talk, room source, and advanced room defaults here |
| Wait until one character is ready to talk | `ConvaiCharacter.StartConversationAsync` | Connects the room if needed, then waits for this character. End the conversation with `ConvaiManager.DisconnectAsync` |
| Drive a visual or a meter from a character's voice | `ConvaiAudioOutput.VoiceLevel`, `IsVoiceLevelAvailable` | Live reading on the character's `ConvaiAudioOutput`; works on WebGL; see [Use `ConvaiAudioOutput` for a character's voice level](#use-convaiaudiooutput-for-a-characters-voice-level) |
| Move the conversation between characters in one room | `ConvaiManager.TalkTo` / `TalkToAsync`, `ConvaiManager.ConversationTarget` | Automatic by default; see [Multi-character conversation](multi-character-conversation.md) |
| Choose which characters are in the room | `ConvaiManager.SetCharactersToConnect`, `UseAllCharactersForConnection`, `CharactersToConnect`, `InitialCharacter` | The one roster path. Every active character joins unless you narrow it; the selection is an exact set, so read it before changing it. A multi-character room applies a change live |
| Know whether the app may use the microphone, and ask for it | `ConvaiManager.TryGetPermissionService`, `GetMicrophoneAccess`, `RequestMicrophoneAccess` | One answer on every platform: `Unknown`, `NotRequested`, `Granted`, `Denied`, `NoMicrophone` or `Unavailable`. Reading it never prompts and never opens the microphone; read it at a UI's pace, not every frame |
| Know whether the player can talk right now | `ConvaiManager.ConversationAvailability`, `AddressedCharacter`, `Events.OnConversationAvailabilityChanged` | Gate chat fields and microphones on this, never on `IsConnected` |
| Author connect-time action affordances | `ConvaiActionConfigSource` | Explicit action verbs, objects, characters, and optional initial attention |
| Execute action batches from the Convai service locally | `ConvaiActionDispatcher` | Optional layer that resolves and runs the ordered action commands |
| Register spawned/discovered action targets after connect | `ConvaiActionTarget`, `ConvaiCharacter.Actions` | No-code component or imperative `RegisterObject`/`RegisterCharacter`/`SetTargetAvailable` |
| Report action outcomes back to the character | `ConvaiActionFeedbackRelay` | Spoken/silent success-and-failure feedback so the world state held by the character's large language model (LLM) stays correct |
| SDK metadata only | `ConvaiSDK` | Static package metadata |
| Room chat/history entries | `ConvaiManager.Transcripts.Subscribe` | Stable entry IDs, complete text, finalization, corrections, and replay; see [Transcripts](transcripts.md) |
| Group conversation | `ConvaiGroupConversation` | Immutable state and line snapshots, push-to-talk participation, and tracked control commands; see [Group conversation](group-conversation.md) |
| Live captions | `ConvaiManager.Transcripts.SubscribeCaptions` | Separate ephemeral caption projection; a character's reply one sentence at a time as it is spoken |
| Package-owned settings UI | `SettingsPanel`, `ConvaiSettingsPanelController`, `ConvaiRuntimeSettingsService` | Optional package UI layer; see [Source reference](source-reference.md) for scripts |
| Package-owned notifications | `IConvaiNotificationService`, `ConvaiNotificationService`, `UINotificationController` | Optional package notification surface |
| Advanced room/session overrides | `ConvaiRoomManager` | Advanced setup only |
| Player-specific auth-token resolution | `ConvaiAuthTokenProviderRegistry`, `IConvaiAuthTokenProvider` | Register before the first connection; see [Server authentication](server-authentication.md) |
| Caller-supplied auth token and end-user identity | `RoomSessionConnectOptions.SetAuthToken` with `ConvaiManager.ConnectAsync(options)` | One-shot token plus `end_user_id` and `end_user_metadata.name`; see [Server authentication](server-authentication.md) |
| Name and describe scene objects from Editor code | `ConvaiSceneTagger.TagAsync`, `Apply`, `DescribeViewAsync` | Editor only; the same pipeline as **Convai** > **Scene Auto Tagger**. See [Use it from code](scene-auto-tagger.md#use-it-from-code) |
| Scene objects characters know about | `ConvaiWorldObject` (**Add Component** > **Convai** > **World Object**), `ConvaiLogicalObjectGroup`, `ConvaiObjectMovementPoints` | Sent automatically with the connection and again whenever they change; use `SetTrackedPropertyValue` for live state. **Convai** > **Scene Auto Tagger** creates these in bulk; see [Scene Auto Tagger](scene-auto-tagger.md) |
| Dynamic context updates to the session | `ConvaiCharacter.DynamicContext`, `ConvaiDynamicContextRelay` | Optional; runtime state, events, attention object, and raw updates; see [Dynamic context](dynamic-context.md) |
| Narrative Design (sections / triggers) | `ConvaiNarrativeDesignManager`, `ConvaiNarrativeDesignTrigger` | Optional module; see [Narrative design](narrative-design.md) |
| Make the character look alive (gaze, emotion, body) | `ConvaiGazeController`, `ConvaiEmotionController`, `ConvaiBodyAnimationController`, `ConvaiBodyLanguageController` | Optional components, reached with `GetComponent<T>()`; see [Embodiment](embodiment.md) |
| Know whether the character is idle / listening / thinking / talking | `ConvaiConversationFlowController` | The state most other expressive features read |
| Hand one settings asset to every expressive feature at once | `ConvaiEmbodimentPreset`, `ConvaiEmbodimentPresetBinding`, `ConvaiEmbodimentPresetLibrary` | Optional; each feature also reads the profile on its own component |
| Check or correct what Convai worked out about a character's rig | **Convai** > **Embodiment Editor** window, `StandardRigBinding` | Bones, face meshes and detected blendshape convention with a stated confidence |

## Default mental model

- `ConvaiManager` is the runtime facade and code-facing scene entrypoint.
- `ConvaiManager.Audio` is the high-level room audio facade.
- `ConvaiManager.Events` is the canonical typed reactive event surface.
- `ConvaiManager.Transcripts` exposes canonical history entries and a separate live-caption projection.
- The event components (Character Events, Session Events, Transcript Events) are the Inspector-friendly no-code layer on top of those manager and character APIs.
- `ConvaiRoomManager` is the Inspector setup surface for conversation mode and room defaults.
- `ConvaiPlayer` represents the player.
- `ConvaiCharacter` components represent the characters and expose local convenience callbacks.
- `ConvaiActionConfigSource` is explicit connect-time action authoring for one character.
- `ConvaiActionDispatcher` is optional local execution for action batches from the service.
- Modules such as lip sync, Vision, and Narrative attach capabilities to the active runtime and room.

## Use `ConvaiManager` for runtime behavior

Examples:

- connect and disconnect the room
- reset an idle deadline, pause/resume presentation, reconnect, or select a background policy
- toggle microphone mute
- read the room transcript timeline
- access the active character or owned character set

## Use `ConvaiRoomManager` for scene setup

Examples:

- choose **Hands Free** or **Push To Talk**
- set the push-to-talk key for the scene
- adjust advanced room/session defaults when needed

## Use `ConvaiCharacter` for character-scoped behavior

Examples:

- start or stop a conversation
- send character triggers
- update dynamic context state, events, and attention object through `ConvaiCharacter.DynamicContext`
- toggle remote audio for one character
- consume character-specific transcript events

Use `ConvaiCharacter` local callbacks when the reaction belongs to one character. Do not use them as the canonical room-level event source for transcript history or session orchestration.

## Use `ConvaiAudioOutput` for a character's voice level

`ConvaiAudioOutput.VoiceLevel` is how loud one character's voice is playing, 0 to 1, for a voice-reactive visual
or a per-character meter. It is on the `ConvaiAudioOutput` beside the character's `ConvaiCharacter`. Read it each
frame instead of measuring the character's `AudioSource` yourself: on WebGL the voice plays in the browser and the
`AudioSource` reads silence.

```csharp
var voice = character.GetComponent<ConvaiAudioOutput>(); // null on a character without the component

// In Update:
lens.SetLevel(voice != null && voice.IsVoiceLevelAvailable ? voice.VoiceLevel : 0f);
```

It is 0 while the character is silent or its voice is muted, and while nothing can measure it (before the voice
track arrives, after the session ends, and on WebGL without Web Audio or until the page's audio is unlocked), so check
`IsVoiceLevelAvailable` before you treat 0 as silence. The value is linear and unsmoothed, and it is the level the
voice plays at: on native it falls with `Volume`, with `AudioListener.volume`, and with the listener's distance
when 3D audio is on. On WebGL it follows `Volume`, `IsMuted`, a character mute (`SetCharacterMuted`) and the barge-in duck,
but not the distance or `AudioListener.volume`, which the browser does not apply to the voice. The player's side of the same
reading is `ConvaiManager.Audio.MicrophoneLevel`.

### Character voice AudioSources

Keep the `AudioSource` assigned to `ConvaiAudioOutput` exclusively for remote character voice. On
native platforms it plays a constant carrier clip, and the SDK reads Unity's pan gains from it to give
the voice its 3D direction. Keep clips, one-shots and audio filters off the voice GameObject and use a
separate AudioSource for them: a filter such as a high-pass removes the carrier, and the voice then
keeps its last direction and, once the carrier has been missing for about 250 ms, logs one `Cannot read panning`
warning.

Centered and 2D voices play at about 0.707 on each stereo channel, because that is how Unity plays a centered mono
clip; 3D voices off to one side keep their level on the near side. Volume stops at 1, so to raise a voice route its
AudioSource to an `AudioMixerGroup` with gain. With a spatializer plugin selected and **Spatialize** on, the SDK
switches the source to **Spatialize Post Effects** while the voice streams and restores it afterward. Set
**Spatialize** before the voice starts streaming; a later change is not followed.

> **Note:** If you upgrade from 4.6, centered and 2D voices play about 3 dB quieter. To restore the old level, route
> the voice AudioSource to an `AudioMixerGroup` with +3 dB of gain.

Enable **Use 3D Audio** on each character for distance and direction cues; the group conversation scene in the Multi-Character Sample does so.

## Use `ConvaiManager.Audio` for room audio controls

Examples:

- toggle microphone mute
- start or stop microphone capture explicitly
- enable browser audio playback after a player gesture, such as a click, on WebGL
- mute or unmute one character without muting the whole room

A character's audio has three separate controls, one method each:

| Control | Call | What it does |
| --- | --- | --- |
| Playback mute | `ConvaiManager.Audio.SetCharacterMuted(characterId, muted)` | Silences local playback. The audio still arrives, so unmuting is instant |
| Subscription | `ConvaiCharacter.SetRemoteAudioEnabled(enabled)` or `ConvaiManager.Audio.SetRemoteAudioEnabled(characterId, enabled)` | Stops or starts receiving the character's audio track. Off suits a text-only character. `ConvaiCharacter.OnRemoteAudioEnabledChanged` and `ConvaiManager.Audio.OnRemoteAudioEnabledChanged` fire when the value changes, whichever call made it |
| Volume | `ConvaiAudioOutput.Volume`, `ConvaiAudioOutput.IsMuted` | Sets the level of one character's output and is kept across mutes |

## Use `ConvaiManager` for the live readings a conversation UI shows

Three readings exist for a UI you build yourself:

- `ConvaiManager.Audio.MicrophoneLevel` is the player's microphone level, 0 to 1, for a meter or a voice-reactive visual. Read it
  each frame. It is 0 while the microphone is muted, not capturing or not published, and for a source the SDK
  cannot measure, so check `IsMicrophoneLevelAvailable` before you treat 0 as silence.
- `ConvaiManager.ConnectionQuality` and `ConvaiManager.Events.OnConnectionQualityChanged` report how well the player's own link carries media, for a
  "weak connection" hint. The enum is ordered from worst to best after `Unknown` (`Lost`, `Poor`, `Good`,
  `Excellent`), so `quality <= Poor` reads "struggling or gone" once a quality is known. It is `Unknown` until the
  service has measured some traffic, which takes a few seconds after connecting, and again once the session ends.
- `ConvaiManager.IsAwaitingReply` and `ConvaiManager.Events.OnAwaitingReplyChanged` say that the player's turn has ended and the character has shown
  no sign of its reply yet, for a "thinking" indicator that follows the real wait.

```csharp
using Convai.Runtime.Networking.Connection;   // ConnectionQuality

private void OnEnable()
{
    manager.Events.OnConnectionQualityChanged += ShowConnectionQuality;
    manager.Events.OnAwaitingReplyChanged += ShowAwaitingReply;
    // The events report changes only, so start from what is true now.
    ShowConnectionQuality(manager.ConnectionQuality);
    ShowAwaitingReply(manager.IsAwaitingReply);
}

private void OnDisable()
{
    manager.Events.OnConnectionQualityChanged -= ShowConnectionQuality;
    manager.Events.OnAwaitingReplyChanged -= ShowAwaitingReply;
}

private void Update() => meter.value = manager.Audio.MicrophoneLevel;

private void ShowConnectionQuality(ConnectionQuality quality) =>
    weakConnectionHint.SetActive(quality != ConnectionQuality.Unknown && quality <= ConnectionQuality.Poor);

private void ShowAwaitingReply(bool waiting) => thinkingIndicator.SetActive(waiting);
```

Both events are raised on the main thread. Whether a sound is the player starting to talk is a different
question from the level; the event hub's `LocalPlayerActivityChanged` answers it (see [Noticing the player before the service does](conversation-flow.md#noticing-the-player-before-the-service-does)).

## Use `ConvaiActionConfigSource` for session action affordances

Use `ConvaiActionConfigSource` when the character should receive ordered action commands from the Convai service.

For the action-system concept and execution model, read [Actions](actions.md). For the full API surface and extension points, read [Extending actions](actions-extending.md). For a step-by-step implementation guide, read [Actions integration tutorial](actions-integration-tutorial.md).

The component is the authoritative list of actions, objects and characters sent when the room connects; scene metadata stays descriptive and creates no new affordances. Its Inspector validation and the connect-time checks report problems before the room connects, and invalid rows are left out.

To author actions from code, call `SetDefinitions`, `SetObjects`, `SetCharacters` and `SetInitialAttentionObject` on the component before connecting. They copy the list, treat null as empty, and take effect at the next connect, with the same availability filtering and validation as Inspector authoring.

## Use `ConvaiActionDispatcher` for optional local execution

Use `ConvaiActionDispatcher` when you want SDK-side target resolution and sequential execution of the action batches the service sends.

Recommended default path:

1. Add `ConvaiActionDispatcher` to the same GameObject as `ConvaiCharacter`.
2. Add `ConvaiActionConfigSource` with typed `ConvaiActionDefinition` entries, each binding an action name the service uses to an `IConvaiActionExecutor` component.
3. Subscribe to `OnStepCompleted` when you need result status, failure reason, and batch-abort diagnostics.

The dispatcher is optional. If your project wants to handle structured actions from the service manually, subscribe to `ConvaiCharacter.OnActionsReceived` and process the returned `{ name, target? }` commands directly. `ConvaiManager.Events.OnCharacterActionReceived` carries the same commands for every character, for room-wide observation such as logging.

The setup checks then warn that the character has no dispatcher; you can ignore that warning. See [Running the actions](actions.md#running-the-actions) for the comparison.

## Use `ConvaiManager.Transcripts` for transcript-driven features

Use `ConvaiManager.Transcripts` for room chat and history (`Subscribe`), one reaction per finished line (`SubscribeFinalized`)
and live subtitles (`SubscribeCaptions`). Use one subscription per UI concern, and never build transcript state from raw
transcript events. See [Transcripts](transcripts.md) for the renderer rules, components and service limits.

## Use `ConvaiManager` targeting for scenes with several characters

A room holds every active `ConvaiCharacter` in the loaded scenes, and the SDK keeps the conversation pointed at whoever
the player is addressing.

- `ConvaiManager.TalkTo` and `TalkToAsync` move the conversation; `ConversationTarget` is who is being addressed.
- `ConvaiManager.Events.OnConversationTargetChanged` reports the `Requested`, `Confirmed` and `Failed` phases.
- `ConvaiManager.SetCharactersToConnect` changes who is in the room, live in a connected multi-character room.

See [Multi-character conversation](multi-character-conversation.md). For characters talking among themselves, use
`ConvaiGroupConversation`; see [Group conversation](group-conversation.md).

## Use event components for no-code scene wiring

Designers wire reactions in the Inspector with the event components (**Add Component** > **Convai** > **Events**). See
[Wire events without code](working-with-events.md#wire-events-without-code). For idle warnings, explicit session controls
and background policy, see [Session lifecycle](session-lifecycle.md).

## Advanced runtime extension points

`ConvaiManager` is the only composition entrypoint. To supply your own end-user identity or metadata, call:

- `ConvaiManager.SetEndUserIdentityProvider(...)`
- `ConvaiManager.SetEndUserMetadataProvider(...)`

For local persistence, use the `Convai.Domain.Abstractions.IKeyValueStore` and
`Convai.Domain.Abstractions.ISessionPersistence` contracts. `PlayerPrefsKeyValueStore` stores
local values; `KeyValueStoreSessionPersistence` preserves character session IDs through that
store.

Use the same `end_user_id` for the same player across sessions. The Convai service treats that as the public identity layer, while long-term memory remains partitioned per character. After a connect, `ConvaiManager.CurrentEndUserId` is the ID the service confirmed and `ConvaiManager.CurrentLongTermMemoryStatus` says whether memory runs for the room. A character's memory settings are read and changed with `ConvaiPlatformClient.GetMemorySettingsAsync` and `UpdateMemorySettingsAsync`; see [Long-term memory](long-term-memory.md).

## Minimal examples

### Scene-level connect/disconnect

```csharp
using Convai.Runtime.Components;
using UnityEngine;

public sealed class ConnectionPanel : MonoBehaviour
{
    [SerializeField] private ConvaiManager manager;

    public async void Connect() => await manager.ConnectAsync();
    public async void Disconnect() => await manager.DisconnectAsync();
}
```

### Advanced connect-time override

Use `ConnectAsync(RoomSessionConnectOptions)` only when you need to override the manager's normal Inspector setup at runtime. The options apply to a new connection, so the room must be disconnected: turn off **Connect On Start**, or call `DisconnectAsync` first. While the room is connecting or connected, the call fails with `SessionInvalidState`.

```csharp
using Convai.Runtime.Components;
using Convai.Runtime.Room;
using UnityEngine;

public sealed class PushToTalkConnectExample : MonoBehaviour
{
    [SerializeField] private ConvaiManager manager;

    public async void ConnectPushToTalk()
    {
        try
        {
            RoomSessionConnectOptions options = new()
            {
                TurnTaking = TurnTakingOptions.CreatePushToTalkDefault()
            };

            await manager.ConnectAsync(options);
        }
        catch (System.Exception ex)
        {
            // The message carries the status, error code and service reason. Logging the whole
            // exception adds inner transport exceptions to a log that may be shared.
            Debug.LogError($"Failed to connect ({ex.GetType().Name}): {ex.Message}");
        }
    }
}
```

### Action config and live attention

Use `ConvaiCharacter.DynamicContext.SetCurrentAttentionObject(...)` after connect to update the service's reference grounding for later turns.

To change the allowed actions for a specific connection, set them on `ConvaiActionConfigSource` with `SetDefinitions`, `SetObjects` and `SetCharacters` before connecting.

For normal scene-authored actions, use `ConvaiActionConfigSource` plus `ConvaiActionDispatcher`. For setup and execution examples, read [Actions integration tutorial](actions-integration-tutorial.md).

### Per-character conversation control

```csharp
using Convai.Runtime.Components;
using UnityEngine;

public sealed class CharacterConversationUI : MonoBehaviour
{
    [SerializeField] private ConvaiManager manager;
    [SerializeField] private ConvaiCharacter character;

    public async void StartConversation() => await character.StartConversationAsync();
    public async void EndConversation() => await manager.DisconnectAsync();
}
```

### Audio controls

```csharp
using Convai.Runtime.Components;
using UnityEngine;

public sealed class AudioControls : MonoBehaviour
{
    [SerializeField] private ConvaiManager manager;
    [SerializeField] private ConvaiCharacter character;

    public void ToggleMicMute() => manager.Audio.ToggleMicMuted();

    public void ToggleCharacterAudio()
    {
        bool muted = manager.Audio.IsCharacterMuted(character.CharacterId);
        manager.Audio.SetCharacterMuted(character.CharacterId, !muted);
    }
}
```

### Event subscriptions

Use `ConvaiManager.Events` for typed reactive event handling. Subscribe in `OnEnable` and unsubscribe in `OnDisable` using named handlers.

```csharp
using Convai.Runtime.Components;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using UnityEngine;

public sealed class EventListenerExample : MonoBehaviour
{
    [SerializeField] private ConvaiManager manager;

    private void OnEnable()
    {
        manager.Events.OnCharacterTurnCompleted += HandleCharacterTurnCompleted;
        manager.Events.OnSessionError += HandleSessionError;
    }

    private void OnDisable()
    {
        manager.Events.OnCharacterTurnCompleted -= HandleCharacterTurnCompleted;
        manager.Events.OnSessionError -= HandleSessionError;
    }

    private void HandleCharacterTurnCompleted(CharacterTurnCompleted e) =>
        Debug.Log($"Character {e.CharacterId} finished its reply (cut short: {e.WasCutShort}).");

    private void HandleSessionError(SessionError e) =>
        Debug.LogError($"SDK Error ({e.ErrorCode}): {e.Message}");
}
```

### Designer-friendly event setup

For UnityEvent wiring in the Inspector instead of code, see [Wire events without code](working-with-events.md#wire-events-without-code).

## Avoid these mistakes

- Do not treat `ConvaiManager` and `ConvaiRoomManager` as two competing setup surfaces. Configure the scene on `ConvaiRoomManager`; use `ConvaiManager` for runtime APIs.
- Do not build push-to-talk setup around sample behaviors. Use `ConvaiRoomManager` scene setup, or override turn-taking with `ConnectAsync(RoomSessionConnectOptions)` when you need explicit runtime control.
- Do not build transcript state from raw transcript callbacks when `ConvaiManager.Transcripts` already exposes the room timeline.
- Do not rebuild chat history from raw `CharacterTranscriptReceived` events. `ConvaiManager.Transcripts` already builds each reply, as one entry, from the character's complete generated text.
- Do not treat `ConvaiCharacter` local callbacks as the canonical room-level transcript or session event surface.
- Do not steer a live conversation with `ConvaiManager.SetInitialCharacter`. That chooses where a room starts; `ConvaiManager.TalkTo` moves the conversation once it is running.