# Working with events

Use this guide when you need to react to Convai runtime activity and you want to choose the right surface quickly.

[Source reference](source-reference.md) maps the relay and API types to their source files.

## The short version

Each surface has one job:

- `ConvaiManager.Events`: typed facts about the whole room, such as session state, errors, speech, turns,
  emotions, actions and the conversation target. Subscribe once `ConvaiManager.IsInitialized` is true.
- `ConvaiManager.Transcripts`: chat history (`Subscribe`, `SubscribeFinalized`) and live subtitles
  (`SubscribeCaptions`).
- `ConvaiCharacter` events: the same facts filtered to one character, for code that lives on that character.
- `ConvaiSessionEventRelay`, `ConvaiTranscriptEventRelay` and `ConvaiCharacterEventRelay`: the same facts as
  UnityEvents, for designers who wire reactions in the Inspector.

`ConvaiManager.Events.Raw` is the advanced path for the few typed events the surfaces above do not carry: word-by-word
caption progress, other players' speech, and the Convai service's metrics and diagnostics. It is subscribe-only, because only the SDK
publishes.

## Update UI when a character speaks

In code, use `ConvaiManager.Transcripts.SubscribeCaptions` (see
[Show subtitles, chat history, or replayable transcript state](#show-subtitles-chat-history-or-replayable-transcript-state)). Without code, add
the Convai Transcript Display component with **Mode** set to **Captions** for one character's captions.

## React to connection or runtime errors

In code, subscribe to `ConvaiManager.Events.OnSessionStateChanged` and `ConvaiManager.Events.OnSessionError`.
Without code, add `ConvaiSessionEventRelay` and wire the same events in the Inspector.

```csharp
using Convai.Domain.DomainEvents.Session;
using Convai.Runtime.Components;
using UnityEngine;

public sealed class SessionStatusExample : MonoBehaviour
{
    [SerializeField] private ConvaiManager manager;

    private void OnEnable()
    {
        if (manager == null) return;

        manager.Events.OnSessionStateChanged += HandleSessionStateChanged;
        manager.Events.OnSessionError += HandleSessionError;
    }

    private void OnDisable()
    {
        if (manager == null) return;

        manager.Events.OnSessionStateChanged -= HandleSessionStateChanged;
        manager.Events.OnSessionError -= HandleSessionError;
    }

    private void HandleSessionStateChanged(SessionStateChanged e)
    {
        Debug.Log($"Session: {e.OldState} -> {e.NewState}");
    }

    private void HandleSessionError(SessionError e)
    {
        Debug.LogError($"Convai error ({e.ErrorCode}): {e.Message}");
    }
}
```

> **Note:** `ConvaiManager.Events` throws while the manager is still starting up. It becomes available at the
> end of the manager's own `Awake`, so `OnEnable` (as above) and `Start` are both safe, and another
> component's `Awake` is not: Unity gives no ordering between two `Awake` calls. Where you cannot
> control the order, guard on `ConvaiManager.IsInitialized`.

A component that finds the manager through `ConvaiManager.ActiveManager` instead of a reference reads it once
in `OnEnable`, then follows the static `ConvaiManager.ActiveManagerChanged` event. It is raised with the manager
at the end of the manager's `Start` and with `null` when the active manager is destroyed, so a component enabled
before the manager exists, or kept across a manager replacement, binds to the new one.

## Warn before an idle disconnect

Engineers can subscribe to `OnUserIdleWarningReceived` and `OnUserIdleTimeoutElapsed`. Designers can wire the corresponding **On User Idle Warning** and **On User Idle Timeout** UnityEvents on `ConvaiSessionEventRelay`.

The timeout event is a one-shot local deadline calculated from the service's warning countdown; it does not replace `OnSessionStateChanged` as transport truth. Call `ConvaiManager.ResetIdleTimer()` from a continue-session UI after the warning. See [Session lifecycle](session-lifecycle.md) for the complete contract.

## Show subtitles, chat history, or replayable transcript state

Use `ConvaiManager.Transcripts`: `Subscribe` for chat history, `SubscribeFinalized` for one reaction per finished line, and
`SubscribeCaptions` for live subtitles. Without code, add the Convai Transcript Display component with **Mode** set to
**Captions** for one character's captions. See [Transcripts](transcripts.md) for the renderer rules, components and limits.

## Show captions that follow the voice word by word

Subscribe to `CharacterTranscriptReceived` on the event hub (`ConvaiManager.Events.Raw`) and read `SpokenProgress` on
events whose `SourceKind` is `BotOutput`; voices without word timings send none, so keep `SubscribeCaptions` as the fallback.
See [Transcripts](transcripts.md).

## Find out how much of a reply the player heard

`ConvaiManager.Transcripts` builds each character reply from the text the character generated, which runs ahead of
the voice. `SpokenExtent` is `Unknown` and `SpokenText` is empty until the reply ends. At
that point it settles to one of:

- `Complete`: all of the reply was spoken, or it was cut short after its last word. A reply that the character's
  next reply replaced before anything else closed it counts as `Complete` too, as long as it had started speaking.
- `Partial`: the reply was cut short after its voice reported some of its words. `SpokenText` holds what the voice
  reported as spoken; the entry's `Text` keeps the whole reply.
- `None`: the reply was cut short before it started speaking, or, for a voice that reports word timings, before
  its first word update; or its spoken text was blank. The entry keeps its whole text. A text-only reply
  (character speech off) that is interrupted, or still open when the connection ends, also settles here: the SDK
  cannot tell that case apart from a voice reply that had not started speaking yet.
- `Unknown`: the reply's voice reports no word timings and the reply was cut short, so the SDK cannot tell how
  far it got. The entry keeps its whole text.
- `NotSpoken`: the reply completed, or was replaced by the character's next reply, without ever starting to
  speak, for example with character speech off (`ConvaiManager.SetTtsEnabled(false)`).

A reply is cut short when the player interrupts it, when the service aborts it (it could not deliver the reply's
audio), or when the connection ends while it is still open. The entry's `Outcome` (and
`TranscriptEntryRelayData.Outcome` on `ConvaiTranscriptEventRelay`) tells them apart: `Interrupted`, `Aborted` with
the service's `AbortReason` (aborted wins when both are reported), and `Incomplete` for a disconnect. `Completion`
is `LocalRecovery` when the SDK closed the reply itself rather than the service. Every one keeps the whole reply in
`Text`. Word updates do not republish an entry, so `SpokenText` and `SpokenExtent` settle only when the reply ends.

`ConvaiCharacter.OnSpokenLine` and `CharacterSpokenLine` carry the lines a character speaks, one per
sentence. `CharacterSpokenLine.TurnId` is the same ID as `OnCharacterTurnCompleted`'s `TurnId`, and
`CharacterSpokenLine.Timing` says whether the line followed the voice or was released from generated text, in which case
a reply cut short can have published a line the player never heard.

## Find out when a character's reply ends

Use `ConvaiManager.Events.OnCharacterTurnCompleted`. It is raised once per reply; a second completion for a reply
that already ended is dropped. A reply that calls tools stays one reply: the model's next round keeps the reply's
`TurnId`, and the event is raised after the last round, once no tool call is running. When a tool returns and the
model starts no next round within a second, the reply completes then.

- `TurnId` identifies the reply. The reply's `OnCharacterSpeechStateChanged` events carry the same `TurnId`, and so
  do its spoken lines (`CharacterSpokenLine.TurnId`). It never repeats, across reconnects included.
- `WasInterrupted` is true when the player cut the reply off. `WasCutShort` is also true when the service could not
  deliver the reply's audio, or when the connection ended while the reply was still open.
- `IsSynthesized` is true when the SDK closed the reply itself: before any completion from the service arrived for it, or a
  reply held for its next tool-call round. That covers these cases:
  - The player interrupted the reply before the service had sent anything.
  - The next reply replaced it. It completes with `WasInterrupted` false unless the player interrupted.
  - The reply was text only, with character speech off (`ConvaiManager.SetTtsEnabled(false)`).
  - The player or `ConvaiManager.InterruptBot` closed a held reply, even though its round's completion from the service did arrive.
  - The reply's completion was lost. The SDK closes it 10 s after the character stops speaking (any room) or 3 s after its
    group conversation line ended, and later text or speech restarts that wait.
  - In a group conversation, the reply was open when the player pressed push-to-talk. It closes as interrupted at its next pause.
  - The connection ended while the reply was still open. The SDK closes it with `AbortReason` `disconnected`.

  Push-to-talk ends its wait when the reply that answers the release closes, whoever closed it.
- When the SDK closes a reply that is still marked as speaking, it also raises `OnCharacterSpeechStateChanged`
  with speaking false, and ignores a later speech stop from the service for that reply.
- `ResponseId` is the service's response ID when the service sent one, otherwise the same value as `TurnId`.

`OnCharacterSpeechStateChanged` switches between speaking and silent at pauses between sentences. Use
`OnCharacterTurnCompleted` to know the character is done.

## Find out when the player has heard a reply to the end

`OnCharacterTurnCompleted` and `OnCharacterSpeechStateChanged` follow what the service sends, and audio still
buffered on the device can play for a moment after either. To wait until the player has heard the reply, for
example before you open the microphone or show the next prompt, use
`ConvaiManager.Events.OnCharacterTurnPlaybackCompleted`.

- It is raised once for each reply that played audio, when the reply is complete and its audio has stopped,
  whichever comes last. Its `TurnId` is the same `TurnId` as the reply's `OnCharacterTurnCompleted`.
- A reply that pauses and resumes, between sentences or around a tool call, raises it once, at its real end.
- A reply cut short by an interruption raises it when its remaining audio has stopped.
- A reply without audio does not raise it.

`ConvaiManager.Events.OnCharacterAudioPlaybackStateChanged` follows the audio itself: `IsPlaying` turns true on the
first audible sample and false after about 0.5 s without one, and `TurnId` names the reply that audio
belongs to. A stop there is a pause in the sound, not the end of the reply.

On WebGL the browser plays the character's audio and the SDK cannot tell one reply's audio from the next:
`OnCharacterTurnPlaybackCompleted` is not raised, and `OnCharacterAudioPlaybackStateChanged` marks only the
character's audio stream starting and stopping. There, use `OnCharacterTurnCompleted`.

## Find out when the player can talk

Subscribe to `ConvaiManager.Events.OnConversationAvailabilityChanged`.

A connected room does not mean the character being addressed can hear anything. The service has to
announce the character first, and a message sent before that reaches nobody. The event carries the
verdict, the one it replaced, and the character it is about:

```csharp
manager.Events.OnConversationAvailabilityChanged += e =>
{
    sendButton.interactable = e.CanAcceptPlayerInput;
    prompt.text = e.CanAcceptPlayerInput ? $"Message {e.CharacterName}" : $"{e.CharacterName} is getting ready…";
};
```

Gate input on this rather than on `ConvaiManager.Events.OnConnected`. `ConvaiManager.ConversationAvailability` answers the
same question at any moment for code that would rather ask than subscribe.

## Find out who the player is talking to in a room with several characters

Subscribe to `ConvaiManager.Events.OnConversationTargetChanged`.

The event reports `Requested` just before the SDK sends a target change, then `Confirmed` when the service agrees or
`Failed`. Show the player something on `Requested`; treat `Confirmed` as the fact. Automatic roster handovers, and a
target another player moved, can emit `Confirmed` alone.

`OnRoomRosterChanged` reports a character joining or leaving a connected room during play, and a
service-refused registered edit with the reason. Synchronous local validation failures throw before
an event exists. See [Multi-character conversation](multi-character-conversation.md).

## Drive gameplay from final transcript text

In code, use `ConvaiManager.Transcripts.SubscribeFinalized`. Without code, add `ConvaiTranscriptEventRelay` and wire
**Entry Finalized**, which fires once per entry; set **Speaker Filter** to react only to characters or only to the
player. The relay suits keyword-driven doors, timeline triggers, simple UI state and animation toggles.

## Find out what other players in the room said

In a room shared by several players, the Convai service sends every player's speech to every client. The local
player's speech reaches `ConvaiManager.Transcripts`; another player's arrives on the event hub
(`ConvaiManager.Events.Raw`) as `RemotePlayerTranscriptReceived` instead. It carries that player's transport
participant ID and the phase (`Interim`, `AsrFinal` or `ProcessedFinal`), plus the service's speaker ID and name on the
processed final. It never reaches the local player's transcript, push-to-talk, gaze or
`ConvaiManager.Transcripts`.

Its `Text` is what the other player said. Never log it. The runtime event trace does not record it.

## React to action commands

Each batch of action commands from the service is published once, and two events show it at different scopes:

- `ConvaiCharacter.OnActionsReceived` carries one character's commands. Use it to handle actions yourself.
- `ConvaiManager.Events.OnCharacterActionReceived` carries every character's commands, for room-wide observation
  such as logging or analytics.

To have the SDK run the commands, add `ConvaiActionDispatcher` to the character. It runs actions; it is not another event
to subscribe to: it resolves each command's target and runs the `IConvaiActionExecutor` bound to it through
`ConvaiActionDefinition` entries in `ConvaiActionConfigSource`.

For the action-system runtime model, read [Actions](actions.md). For the complete API, read [Extending actions](actions-extending.md). For setup steps and action behavior examples, read [Actions integration tutorial](actions-integration-tutorial.md).

Important rules:

- The Convai service returns ordered structured commands.
- A turn with no actions arrives as an empty batch.
- Action affordances and action behavior bindings come from `ConvaiActionConfigSource`; code can replace them before a connect with `SetDefinitions`, `SetObjects` and `SetCharacters`.
- `ConvaiActionConfigSource` has Inspector validation and connect-time diagnostics.
- `ConvaiActionDispatcher.OnStepCompleted` reports result status, failure reason, and whether the batch aborted.
- Scene metadata updates are descriptive only and do not authorize new targets.

Use `ConvaiCharacter.DynamicContext.SetCurrentAttentionObject(...)` or `ClearCurrentAttentionObject(...)` to keep the service's reference resolution aligned with what the player is pointing at.

## Check whether a dynamic context update arrived

Subscribe to `ConvaiManager.Events.OnServerCommandResultReceived` and keep results whose `CommandType` is
`context-update` or `character-context-update`. `DynamicContextUpdateResultReceived.Create(answer)` reads the service's
`Status`, the `UpdateId`, the revision, and token counts. In a room with several characters,
compare `CharacterId` with your character's before acting on it.

Tracked calls such as `SetState` and `AddEvent` are batched and may wait until the character is ready or is the
conversation target, so their result can arrive later. `DynamicContext.Apply` returns `false` at once when it sent
nothing. See [Dynamic context](dynamic-context.md) for the lifecycle and the multi-character rules.

## Find out when a character calls a tool

Subscribe to `ConvaiManager.Events.OnCharacterToolCallChanged`. Each `CharacterToolCallChanged` names the reply
(`TurnId`) and what happened to the call (`Stage`):

- `Started`: the model asked for a tool. The service sends no `ToolCallId` yet, and one event arrives per call.
- `InProgress`: the tool is running. `ToolCallId` identifies the call from here on.
- `Heartbeat`: a tool on a Model Context Protocol (MCP) server is still running; sent about every 5 s.
- `Stopped`: the tool returned, or it was canceled because the player interrupted (`Cancelled`).

The service reports `FunctionName`, `ArgumentsJson` and `ResultJson` only for tools configured on the character
(external functions and tools on MCP servers); its built-in tools report only `ToolCallId`. Arguments and results can contain
what the player said, so the SDK never logs them.

A reply keeps its `TurnId` across its tool calls and the model's next round, so `OnCharacterTurnCompleted` for that
`TurnId` means the whole reply, tool calls included, is done.

## Read the service's latency metrics or diagnostics

Both events below are on the event hub (`ConvaiManager.Events.Raw`). Apart from `server-log`, they stay silent unless
**Debug** is on in the `ConvaiRoomManager` Inspector when the room connects, because that is what asks the service to
send them.

- `RtviMetricsReceived` carries one RTVI protocol `metrics` message: `Ttfb` (time to first byte per processor), `Processing`
  (processing time per processor) or `Custom`, each in seconds, plus `CharacterId` and `ParticipantId`. With **Debug**
  on, the SDK also logs each one as an `RTVI metrics:` line.
- `ServerDiagnosticReceived` carries a diagnostic message from the service as sent, in `Payload`, with its `Type`:
  - `turn-trace` is the per-turn latency breakdown. **Debug** is all it needs, unless the deployment turns it off.
  - `server-log` is a warning or error line from the service. It is sent only when the deployment enables service logs, with or
    without **Debug**. It can quote anything the service logged, including player input; treat it as sensitive.
  - `usage-update` is the per-turn usage records. It needs **Debug** and a service setting that is off by default.

```csharp
ConvaiManager.ActiveManager.Events.Raw.Subscribe<ServerDiagnosticReceived>(diagnostic =>
{
    if (diagnostic.Type == "turn-trace")
        Debug.Log(diagnostic.Payload.ToString());
});
```

## Wire events without code

Use the relay components:

- `ConvaiSessionEventRelay`
  - connect, disconnect, reconnect, runtime error, usage-limit, idle, and background-policy reactions
- `ConvaiTranscriptEventRelay`
  - transcript-driven UI or gameplay reactions
- `ConvaiCharacterEventRelay`
  - speech start/stop, local transcript, turn completed, ready

Recommended starting pattern:

1. Add the relay component to the same GameObject as the relevant manager or character.
2. Assign the explicit `ConvaiManager` or `ConvaiCharacter` reference if you want deterministic scene wiring.
3. Use UnityEvents to trigger Animator parameters, UI panels, audio cues, or gameplay scripts.
4. Wire transcript reactions to **Entry Finalized** when they should happen once per completed line; **Entry Updated**
   fires on every streaming change.

## Open Unity and wire the relays in a sample scene without code

Use the Basic Sample for this walkthrough.

### Open a door from final transcript text

1. Find the Basic Sample. In an Asset Store install it is already at `Assets/Convai SDK For Unity/Samples/BasicSample/`; in a UPM install, import it from the package's **Samples** tab in Package Manager.
2. Open `Scenes/Basic Sample.unity` in the sample folder.
3. Create or choose a door GameObject in the scene.
4. Add `RelayDrivenDoorExample` to the door GameObject.
5. Assign the door transform on that component.
6. Set the keyword you want to react to.
7. Create an empty GameObject near the scene-level runtime objects.
8. Add `ConvaiTranscriptEventRelay`.
9. Assign the scene `ConvaiManager`, or leave auto-resolve enabled if there is only one active manager.
10. Set **Speaker Filter** to **Character**.
11. If this should only react to one character, set **Character ID Filter** to that character's exact Character ID (the match is case-sensitive).
12. In **Entry Finalized**, add the door GameObject and choose `RelayDrivenDoorExample.HandleFinalizedEntry`.
13. Enter Play Mode, connect, and speak the keyword or prompt the character to say it.

Expected result:

- the relay fires once for the completed line
- the door rotates to the configured open state
- no code changes are required

### Animate a character while it speaks

1. Select the character GameObject that already has `ConvaiCharacter`.
2. Add `ConvaiCharacterEventRelay`.
3. Add `RelayDrivenSpeechAnimator`.
4. Assign the target `Animator`.
5. Set the bool parameter name used by the Animator Controller, for example `IsSpeaking`.
6. In **On Speech Started**, add the same GameObject and choose `RelayDrivenSpeechAnimator.HandleSpeechStarted`.
7. In **On Speech Stopped**, add the same GameObject and choose `RelayDrivenSpeechAnimator.HandleSpeechStopped`.
8. Enter Play Mode and start a conversation.

Expected result:

- the Animator bool turns on when the character starts speaking
- the Animator bool turns off when speech stops

### Show connection or runtime status in UI

1. Create a UI GameObject or status controller object.
2. Add `ConvaiSessionEventRelay`.
3. Assign the scene `ConvaiManager`, or use auto-resolve in a simple scene.
4. Wire **On Connected**, **On Disconnected**, **On Reconnecting**, or **On Session Error** to your UI methods.
5. Enter Play Mode and connect/disconnect to confirm the transitions.

Expected result:

- lifecycle transitions are visible without subscription code
- session-error reactions can be authored in the Inspector

## Use the typed API

Use `ConvaiManager.Events` for room-wide facts, `ConvaiManager.Transcripts` for transcript text, and
`ConvaiCharacter` events for code scoped to one character.

For a typed event that `ConvaiManager.Events` does not mirror, subscribe on `ConvaiManager.Events.Raw`. `Raw` is
subscribe-only: only the SDK publishes, and you keep each `SubscriptionToken` to pass to `Unsubscribe`.

## See also

- [Transcripts](transcripts.md): chat history, captions and the transcript components.
- [Dynamic context](dynamic-context.md): tracked context calls, their lifecycle and the multi-character rules.
- [Multi-character conversation](multi-character-conversation.md): conversation targets and room roster changes.
- [Group conversation](group-conversation.md): group conversation and conversation lines.
- [Source reference](source-reference.md): where each event and relay type lives in the source.
- [API entrypoints](api-entrypoints.md): the recommended API for each task.
- [Setup](setup.md): installing the SDK and building a first scene.
- [Project settings](project-settings.md): the SDK's page in Project Settings.
- [Troubleshooting](troubleshooting.md): diagnosing connection, audio and event problems.
