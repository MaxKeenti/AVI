# Dynamic context

Use dynamic context to send runtime world state to the active character session. Read it when gameplay state should reach a character during a session.

Dynamic context is session state first. The SDK sends one `context-update` message after a short batch window, and the Convai service decides whether the update should also make the character reply, based on the selected respond mode.

For the vision input lane, where the service samples frames from your published video track, see [Dynamic vision context](dynamic-vision-context.md). To publish that track from a Unity camera or a webcam, see [Vision](vision.md).

## Choose an entrypoint

| Use case | Entrypoint |
| --- | --- |
| Code-driven gameplay systems | `ConvaiCharacter.DynamicContext` |
| Inspector and UnityEvent bindings | `ConvaiDynamicContextRelay` |
| One-off text, modes, or action patches outside the tracked state | `ConvaiCharacter.DynamicContext.Apply` |
| Service acknowledgement and token feedback | `ConvaiManager.Events.OnServerCommandResultReceived` with `DynamicContextUpdateResultReceived.Create` |
| Trying the calls in a running scene | **Context** drawer of `SamplesShared/Prefabs/UI/Debug/Sample Debug Hub.prefab` |

## Send state from code

Use state for values where the latest value should win.

```csharp
using Convai.Runtime;
using Convai.Runtime.Components;
using UnityEngine;

public sealed class PlayerHealthContext : MonoBehaviour
{
    [SerializeField] private ConvaiCharacter character;

    public void SetHealth(int health)
    {
        character.DynamicContext.SetState(
            "Player health",
            health.ToString(),
            ConvaiRespondMode.Silent);
    }
}
```

The SDK waits `ConvaiCharacter.DynamicContextBatchDelaySeconds` (0.5 s) after the latest change, and at most
3 s after the first change of a batch, then sends one update. Runtime action-target changes (`character.Actions`)
and scene metadata share this window, and every flush starts a new one. Call `Flush()` when the character should
receive the update immediately.

```csharp
character.DynamicContext.SetState("Player location", "market square");
character.DynamicContext.Flush();
```

Set several values in one batch, remove one, or read back what the character holds locally:

```csharp
character.DynamicContext.SetStates(new Dictionary<string, string>
{
    ["Player location"] = "market square",
    ["Time of day"] = "dusk"
});

character.DynamicContext.RemoveState("Time of day");

if (character.DynamicContext.TryGetStateValue("Player location", out string location))
    Debug.Log($"Tracked location: {location}");
```

Each state is sent as a `name is value` line, for example `Player health is 80`. When the batch asks for `Auto` or
`MustRespond`, it also says what changed, for example `Player health changed from 100 to 80`. Setting a state to its
current value sends nothing. `RemoveState` is always silent.

`TryGetStateValue` reads the local tracked value only. It does not ask the service and does not see raw `Apply`
updates. An empty name, a `null` value, or empty event text is rejected with a warning and nothing is staged.

## Send events from code

Use events for moments that should remain in the session context.

```csharp
character.DynamicContext.AddEvent(
    "The player picked up the brass key.",
    ConvaiRespondMode.Auto);
```

Events with the same text are deduplicated inside one batch. Events stay in the tracked context until `Reset()`, and
every batch sends the whole tracked context, so a long event history uses more of the context budget. Watch
`RemainingTokens` in the update result, and reset when the history no longer matters.

One pending batch holds at most 64 new events. Beyond that the oldest waiting event is dropped, with one warning. This
mostly happens while a character waits to become the conversation target.

## Set the attention object

Use the attention object when the character should ground action references to a specific authored object.

```csharp
character.DynamicContext.SetCurrentAttentionObject(
    "lever",
    ConvaiRespondMode.Silent);
```

Use `ClearCurrentAttentionObject()` when the object is no longer relevant.

`SetCurrentAttentionObject` accepts either an authored object name or a
`ConvaiActionObjectDefinition`. Names match case-insensitively and are sent with the exact authored casing.
The name is checked against the character's action config when you call it: an unknown name, or any other object
type, is rejected with a warning and nothing is staged.

## Send a raw update

`Apply` sends one typed update as it is, outside the tracked state. Use it for text you manage yourself, for an
explicit `Append`, `Replace` or `Reset`, or for an action patch.

```csharp
using Convai.Runtime;
using Convai.Runtime.DynamicContext;

bool sent = character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(
    "The storm has reached the harbor.",
    ConvaiContextUpdateMode.Append,
    ConvaiRespondMode.Silent,
    updateId: "storm-arrived"));

if (!sent)
    Debug.LogWarning("Not sent: the character is not ready, or it is not the conversation target.");
```

`Apply` sends at once or not at all. It returns `false` when the update is invalid, the character is not in
conversation or is disabled, the room is not connected or refuses it, or in a multi-character room another character
is the conversation target. A raw update is not batched, not kept for later, and not sent again after a reconnect;
apply it again when the character can receive it.

`Append` adds the text, `Replace` replaces the session's runtime context text, and `Reset` clears it.
`removeStatic: true` on a `Reset` also removes the connect-time **Initial Dynamic Info**. An update needs text, an
attention object, an action patch, or `Reset` mode. Unlike `SetState`, `ConvaiDynamicContextUpdate` defaults to
`ConvaiRespondMode.Auto`, so pass `Silent` for state that should not start a reply.

Use either tracked calls or raw text for one character's runtime text, not both. Every tracked batch sends the whole
tracked context with `Replace`, so text you appended with `Apply` is gone after the next tracked change. A raw
`Replace` or `Reset` removes the tracked text in the service until the next tracked change sends it again.

Pass an `updateId` when you want to match the acknowledgement. The SDK creates one for every tracked batch and for
raw updates that carry attention or an action patch, but not for plain raw text.

## Update actions during a session

Use `ConvaiActionConfigPatch` with the advanced `Apply` entrypoint to replace action affordances without reconnecting:

```csharp
using System.Collections.Generic;
using Convai.Runtime;
using Convai.Runtime.DynamicContext;
using Convai.Shared.Actions;

character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(
    text: null,
    reaction: ConvaiRespondMode.Silent,
    currentAttentionObject: "Lever",
    actionConfig: new ConvaiActionConfigPatch
    {
        Objects = new List<ConvaiActionObjectDefinition>
        {
            new()
            {
                Name = "Lever",
                Description = "Metal wall lever.",
                GameObjectReference = leverGameObject
            }
        }
    }));
```

The same send rules as any raw update apply: `Apply` returns `false` when the patch did not go out, and nothing is
kept for later.

Patch fields use exact omitted-versus-empty semantics:

- `null` list: preserve the confirmed list
- empty list: clear the confirmed list
- non-empty list: replace the confirmed list
- `CurrentAttentionObject == null`: preserve attention
- empty attention string: clear attention
- top-level `currentAttentionObject` overrides nested patch attention

An empty `Actions` list clears request-level actions. Character fallback actions may still be returned by the
service and remain executable only when Unity has a matching local definition.

Patched action names must match locally executable `ConvaiActionDefinition` entries. Blank actions,
blank targets, duplicate target names, unsupported attention payloads, or unknown local actions reject the
entire mixed update before it is sent. Replacing objects automatically clears stale attention.
Assign `GameObjectReference` for new targets. Same-named replacements inherit their existing local binding.

Sending a patch does not change `ConvaiCharacter.ActionConfig`. The SDK generates an `update_id` when
needed and waits for the service's acknowledgement of that update. Acknowledgements commit in send order.
Errors, malformed metadata, count/attention mismatches, disconnects, and an update the service never acknowledges discard
the pending local mutation without retry. `ActionConfig` therefore always returns the latest service-confirmed snapshot.

Discrete providers can use the confirmed config on the next turn. Realtime acknowledgements may report
`ActionGenerationStrategyStatus == "requires_reconnect"`; the SDK surfaces that status and does not reconnect automatically.

## Choose a respond mode

`ConvaiRespondMode` (namespace `Convai.Runtime`) is the single respond-mode vocabulary across
dynamic context, Narrative Design triggers, scene metadata and [Dynamic vision context](dynamic-vision-context.md):

| Mode | Service `run_llm` value | Behavior |
| --- | --- | --- |
| `Silent` | `false` | Apply state only. Do not trigger a reply. |
| `Auto` | `auto` | Apply state. The service may have the character reply when policy allows. |
| `MustRespond` | `true` | Apply state and request a reply. |

When multiple changes are batched, the strongest mode wins: `MustRespond`, then `Auto`, then `Silent`.

Defaults: `SetState`, `SetStates` and the attention calls are `Silent`, `AddEvent` is `Auto`, and `RemoveState` and
`Reset` are always `Silent`. In a group conversation every update is silent; see [Multi-character rooms and group conversations](#multi-character-rooms-and-group-conversations).

### Respond mode per input lane

The service applies the respond mode differently for each input lane. `ConvaiRespondModeSettings` (also in
`Convai.Runtime`) holds the connect-time default per lane, and the room sends it on every connect, with **Vision** on
or off. Text and voice from the player always get a reply and are not configurable. On the Convai Room Manager the
rows are under **Vision** > **When The Character Speaks Up**, which the Inspector shows while **Vision** is **On**.

| Lane | Inspector row | Default | Meaning of values |
| --- | --- | --- | --- |
| Vision | **Vision Triggers** | `Silent` | Applies to a `TriggerVisionAsync` request that sets no `RespondMode`. `Silent` attaches the frames without speaking; `Auto` lets the model decide (only when idle); `MustRespond` requests a reply, subject to service availability and downgrades |
| Context Update | **Context Updates** | `Auto` | Controls reply intent for text context; Auto scheduling may defer or coalesce under service policy |
| Trigger | **Narrative Triggers** | `MustRespond` | Controls Narrative Design trigger messages (`NarrativeDesign.InvokeTrigger`, `ConvaiNarrativeDesignTrigger`), independently of vision triggers |
| Scene Metadata | **Scene Metadata** | `Silent` | Controls whether replacing scene descriptions also requests a reply |

Dynamic text context has its own reply scheduling and may report a deferred reply intent; do not infer its behavior
from the Vision lane. The Vision lane is described in [Respond modes](dynamic-vision-context.md#respond-modes).

Change one lane's mode for the rest of the session, without reconnecting:

```csharp
// Let the model decide whether a dynamic-context text update gets a reply.
ServerCommandResult result =
    await manager.UpdateRespondModeAsync(ConvaiRespondModeLane.ContextUpdate, ConvaiRespondMode.Auto);
```

The operation completes with the service's acknowledgement. Read it with
`RespondModeUpdateResultReceived.Create(null, null, result.Extras)`: on success `Modality` and
`Mode` hold the applied lane and mode, and `RespondModes` maps every lane to its mode. The Convai service does not echo
an update ID for this command, so the SDK matches the acknowledgement by its lane; an error acknowledgement without a
lane completes the oldest waiting update. The SDK sends the update once more when no acknowledgement arrives, since
setting a mode twice is harmless. A group conversation refuses it with `Refused`.

## Lifecycle

Tracked calls are `SetState`, `SetStates`, `AddEvent`, `RemoveState`, `SetCurrentAttentionObject`,
`ClearCurrentAttentionObject` and `Reset`. They move through these stages:

1. Accepted: the call updates the character's local tracked context at once, whether or not the room is connected.
   Invalid input is rejected with a warning.
2. Queued: the change joins the character's one pending batch. The batch timer runs only while the character is in
   conversation (`ConvaiCharacter.IsInConversation`: the room is connected and the character is ready) and the
   character is active and enabled. Before the character is in conversation, changes wait and `Flush()` does nothing.
   A disabled or deactivated character never sends: changes keep merging into the batch, `Flush()` does nothing, and
   the batch, including one already waiting on its timer at disable, is sent once on a fresh timer after the
   character is enabled again while in conversation.
3. Sent: the batch goes out when the timer ends, when you call `Flush()`, when the character becomes ready, when the
   room connects after the character was already ready, and, in a multi-character room, when this character becomes
   the conversation target. A staged reset is sent first, then the batch. Text changes go as one `Replace` carrying
   the whole tracked context; an attention-only batch carries no text.
4. Held or dropped: while the room is not connected, or another character is the conversation target, the batch
   stays pending and later changes merge into it. A batch the connected room refuses, because it is over LiveKit's
   15 KiB (15,360-byte) data limit or cannot be serialized, is dropped with a warning. Since every batch carries all tracked
   states and events, an oversized context keeps being refused until you remove states or call `Reset()`.
5. Acknowledged: the service acknowledges each update, and `OnServerCommandResultReceived` reports every
   acknowledgement. Only runtime action changes wait for their own update's acknowledgement; state, events and text do not. Disabling the character discards runtime action
   changes still waiting for their acknowledgement.
6. Cleared: only `Reset()` clears the tracked context. Destroying the character discards it.

A disconnect or session error keeps the tracked context, discards runtime action changes still waiting for an
acknowledgement, and marks the tracked context to be sent again. When the character is ready again, in the same
session or a new one, the SDK sends it as one `Replace`. That update is silent unless changes made while disconnected
asked for a reaction. A reset staged while disconnected is sent instead of the old context. Raw `Apply` updates are
never sent again. A disabled character keeps its room seat and follows it: if the session ends while it is disabled,
the same cleanup runs, and if it becomes ready in a new session meanwhile, it handles that when it is enabled again,
so the `Replace` goes out then.

**Initial Dynamic Info** on `ConvaiCharacter` is separate. Outside a group conversation it travels in the connection
request, so the service has it from the start of each session. In an ordinary multi-character room only the active
character's **Initial Dynamic Info** is sent, and every character receives it. The SDK logs a warning naming each character whose **Initial Dynamic Info** is left out. See [Multi-character conversation](multi-character-conversation.md).

## Multi-character rooms and group conversations

Each `ConvaiCharacter` owns its own dynamic context, and an update reaches only that character.

In an ordinary multi-character room, a character receives updates only while it is the conversation target
(`ConvaiManager.ConversationTarget`). For any other character, tracked changes wait in its pending batch, up to 64
new events, and are sent as soon as it becomes the target. `Apply` for a character that is not the target returns
`false` with a warning.

In a group conversation (see [Group conversation](group-conversation.md)), context reaches any member, target or not, as a
`character-context-update`:

- It is always silent. The SDK removes `run_llm` and warns once per character when you asked for `Auto` or
  `MustRespond`. To make characters react, send a scene event with `ConvaiGroupConversation.SendSceneEventAsync`.
- Until the room's group session exists, tracked changes wait and `Apply` returns `false`. When the session is
  created, each member's waiting changes are sent.
- Each member's **Initial Dynamic Info** is sent to that member after it joins. With **Initial Dynamic Info** turned on, its text is put back
  in front of every later replacement and reset, until a reset with `removeStatic: true`. It must fit the 15,360-byte data
  limit with its envelope; a larger one is refused once with a warning and not retried.
- Acknowledgements arrive on the same `OnServerCommandResultReceived` event, with `CommandType`
  `character-context-update`. Their `UpdateId` is the message's envelope
  ID, not the update's own ID, and `CharacterId` is the member the acknowledgement names. They may lack the action-config
  counts; the SDK then applies a runtime action change without checking them, with one warning.

When a room has more than one character, filter update results by `CharacterId`, as shown in [Read update results](#read-update-results).

## Use the Dynamic Context Updater in the Inspector

1. On the GameObject with `ConvaiCharacter`, choose **Add Component** > **Convai** > **Dynamic Context** > **Dynamic Context Updater**. On any other GameObject, assign a character reference as well.
2. Choose the default **Reaction Mode**.
3. Enable **Flush Immediately** only for events that must be sent now.
4. Bind UnityEvents to `AddEvent`, `SetCurrentAttentionObject`, `ClearCurrentAttentionObject`, `ResetContext`, or `Flush`.
   `SetState` takes a name and a value, so the Inspector offers it only for a `UnityEvent<string, string>`; call it
   from a script otherwise.

**On Queued** fires after the Dynamic Context Updater passes a call to the character. **On Skipped** fires when it has no character to
call. Use it for collision triggers, interactables, animation events, and UI buttons.

## Read update results

Subscribe to `ConvaiManager.Events.OnServerCommandResultReceived` and build a `DynamicContextUpdateResultReceived` from
each context acknowledgement to inspect its status and token feedback.

```csharp
manager.Events.OnServerCommandResultReceived += answer =>
{
    if (answer.CommandType is not ("context-update" or "character-context-update")) return;
    if (answer.CharacterId != character.CharacterId) return;

    DynamicContextUpdateResultReceived result = DynamicContextUpdateResultReceived.Create(answer);

    Debug.Log($"Dynamic context {result.Status} ({result.UpdateId}): revision {result.ContextRevision}, " +
              $"{result.RemainingTokens} tokens left");
};
```

The result can include revision, token counts, remaining budget, requested and actual `run_llm`, downgrade reason,
interruption status, and exact `PromptRebuildStatus`. Action updates also expose `ActionConfigUpdated`,
`ActionConfigCreated`, final action/object/character counts, final attention and clear status, plus action-generation
strategy changed/status fields. `HasCurrentAttentionObject` says whether the acknowledgement reported the attention object at
all, and `MembershipId` names the group conversation membership a `character-context-update` acknowledgement is for. `UpdateId` is the ID the
SDK generated or the `updateId` you passed.

## Reset context

Use `Reset()` to clear runtime dynamic context for the active session.

```csharp
character.DynamicContext.Reset();
```

The reset clears the local tracked context at once and is sent with the next batch; call `Flush()` to send it now.
Use `Reset(removeStatic: true)` only when the service should also clear static context for the session.

## Try it in the sample

Drag `SamplesShared/Prefabs/UI/Debug/Sample Debug Hub.prefab` into a scene, enter Play Mode, and open **Context**. The
drawer calls the APIs on this page:

| Section | Calls |
| --- | --- |
| **State** | `SetState`, `RemoveState`, `TryGetStateValue` |
| **Event** | `AddEvent` |
| **Attention Object** | `SetCurrentAttentionObject`, `ClearCurrentAttentionObject` |
| **Advanced Update** | `Apply`, with mode, update ID, `remove_static`, and an optional attention object; reports whether it was sent |
| **Session Controls** | `Flush`, `Reset`, `Reset(removeStatic: true)` |

The **Reaction** button sets the respond mode for every call that takes one. The **Delivery** status line shows where
the next change goes: held until the character is ready, held until it is the conversation target, sent to it, or
sent silently to a group member. The bottom of the drawer shows the outcome of the last button or the last
acknowledgement, with the character that answered. The drawer is the `DynamicContextDebugPanel` component.

## See also

- [Dynamic vision context](dynamic-vision-context.md): the vision input lane and vision triggers
- [Vision](vision.md): publishing a camera or webcam feed to the character
- [Narrative design](narrative-design.md): story events and triggers, and when to use them instead of context
- [Multi-character conversation](multi-character-conversation.md): conversation targets in a room with several characters
- [Group conversation](group-conversation.md): characters that talk among themselves
- [Working with events](working-with-events.md): subscribing to acknowledgements and other runtime events
