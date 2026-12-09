# Multi-character conversation

A Convai room can hold more than one character. The player addresses one of them at a time, the SDK
works out which, and the right voice comes out of the right mouth.

## Quick start

1. Set up one character the way you normally would: a `ConvaiCharacter` with a Character ID, a
   `ConvaiAudioOutput` and an `AudioSource`. Press **Play** and check it talks.
2. Drop a second working character into the same scene.
3. Press **Play**.

No other setup is needed. There is no multi-character mode, component or field for this. A room
holds every active character in the loaded scenes, and the player addresses whichever one
they are looking at.

Two things happen automatically:

The player talks to whoever they are looking at. When no **Initial Character** is assigned,
the room starts on the eligible character nearest the center of the camera view. If none qualifies,
it uses the first character in scene order. An explicit Initial Character takes precedence. Once
the room is ready, the targeting rule rechecks the choice 15 times a second. **Initial Character**
chooses where the conversation starts; use **Manual** to control later changes yourself.

Audio and lip sync route themselves. Each character speaks through its own `AudioSource`, so
spatial audio, lip sync and animation all follow the character that is talking. You do not need to
wire anything.

> **Note:** A character needs a Character ID from the same Convai account and environment as your API key.
> A character without one stops the room from connecting and says so.

Each character needs an ID of its own. Duplicating a working character is the quickest way to get
a second one, but the copy keeps the original's Character ID. That cannot work: the SDK routes
ownership, participants and audio by that ID, so the two collide instead of each being answered
separately. The Character Inspector says so as soon as the copy exists, and the room refuses to
connect. Paste the second character's own ID from the Convai dashboard.

Give each character its own `AudioSource` for its voice only; see [Character voice AudioSources](api-entrypoints.md#character-voice-audiosources).

A roster uses live characters only. A character pinned to a released version is refused before the room connects, so pinned versions need a single-character room; see [Character versioning](character-versioning.md).

Multi-character rooms are an account feature. If yours does not have it, the room stops connecting
the moment a second character joins the scene, even for the character that worked before it, and
the Console names the reason. Ask Convai to enable it, or keep the room to one character with
**Convai Manager** > **Characters Joining The Room** until they do.

## One character speaks at a time

Moving the conversation ends the previous character's reply. The service enforces this rule, and
the SDK has no setting for it. A character part-way through a reply stops when the player addresses
somebody else.

If a line must always be heard in full, such as a briefing or a scripted beat, either set targeting to
**Manual** and move the conversation yourself, or check `ConvaiCharacter.IsSpeaking` and hold off.

## Characters that talk among themselves

This page covers the player talking to one character at a time. For two to four
characters who hold a conversation with each other while the player overhears and joins in with
push-to-talk, add the opt-in Group Conversation component. See
[Group conversation](group-conversation.md).

## Everybody looks at whoever is talking

When only the character being addressed reacts, the room looks like people ignoring each other.
**Follows The Conversation** (default **Anyone**) on each character's Gaze component turns the listeners
toward whoever currently holds the floor (the player on the player's turn, another character on
theirs). The character being spoken to stays on its own conversational gaze. Listeners react a beat apart rather than in lockstep, watch less intently than the addressee,
and occasionally check the person being spoken to.

Every character that runs gaze can be attended. A **Looks At Other Characters** component with **Publish Self**
off keeps a character from being looked at. Set the mode to **Off** on any character that should
ignore the room. For the full behavior and tuning, see [Following the conversation](gaze.md#following-the-conversation).

## Choosing who the player is talking to

The rule lives on **Convai Manager** > **Who The Player Talks To**. The section appears once a scene has
more than one character to choose between.

### Chosen By

| Mode | What it does | Suits |
|---|---|---|
| **Look At** (default) | The character nearest the center of view | First person, virtual reality (VR), anything where the camera is the player's gaze |
| **Proximity** | The nearest character, wherever the player is looking | Top-down, isometric, third person with a free camera |
| **Manual** | You call `TalkTo`; the SDK chooses a ready replacement only if the target leaves or fails | Dialogue menus, quest steps, cutscenes |

**Look At** measures the angle from the camera to the character's head, so it needs no colliders, no
layer masks and no input wiring. A mouse, a gamepad, a touch screen and a head-mounted display all
drive it the same way, because it reads the camera rather than the input.

### The numbers

Two of them decide who is *eligible*, meaning the shape of the space a character has to be in before the player
counts as addressing them:

- **Range**: how far away a character can be, in meters. The default is deliberately generous,
  because Range guards against addressing somebody in the next room and does not pick between
  characters.
- **Look Angle**: how far from the center of view, in degrees. It is measured from the center
  outward, so the value is half the width of the cone: `35` gives a 70° cone.

Three decide how willingly an eligible character takes the conversation over. They stop the target
flickering, so adjust them when it does:

- **Switch Margin**: how much better a different character must look before the conversation moves.
  Raise it when two characters standing close together trade the conversation on small camera
  movements. Look At only.
- **Proximity Margin**: how much closer a challenger must be in Proximity mode. The default `0.15`
  keeps the current target until another character is more than 15% closer. Valid range: `0` to `0.9`;
  `0` makes the nearest character win.
- **Switch Delay**: how long that character must stay the best choice. This stops a sweep of the view
  from addressing everyone it passes.

**Player Camera** overrides which camera counts as the player's view. Leave it empty to use the main
camera.

### Two rules that are not settings

The player's own sentence pins the target. The conversation cannot move part-way through what
the player is saying. A glance made during the sentence is remembered: the time the
player spends looking at somebody counts toward **Switch Delay** even while they are still talking,
so a look held right through a sentence moves the conversation the moment it ends instead of asking
for the same look twice. A glance they abandoned before the full stop does not, because the next
evaluation sees the character they are actually looking at.

The target never clears itself. When nobody qualifies, the last character addressed keeps the
conversation.

## From code

```csharp
ConvaiManager manager = ConvaiManager.ActiveManager;

// Works in any mode. Completion means the authoritative route confirmed it.
InteractionTargetResult result = await manager.TalkToAsync(someCharacter);

// The same move without waiting, for example from a Button's On Click.
manager.TalkTo(someCharacter);

// Intentionally leave nobody addressed. Player input stays closed until a target is chosen.
await manager.ClearConversationTargetAsync();

// Who is being addressed right now, and why the last decision went that way.
ConvaiCharacter target = manager.ConversationTarget;
ConversationTargetSwitchVerdict why = manager.ConversationTargetingStatus;

// Tune at runtime.
manager.ConversationTargeting.MaxAngle = 20f;
```

`TalkToAsync` and `ClearConversationTargetAsync` return `IConvaiOperation<InteractionTargetResult>`.
Await them to observe success, refusal or a superseded request. They cannot be canceled; `Cancel()`
does nothing. `TalkTo` does the same as `TalkToAsync` without returning anything, so UnityEvents can
call it; a failure is logged and published as the `Failed` phase. A request made while the player is
speaking waits until speech ends; a newer request replaces that held request. A request that fails or
is refused leaves the previous explicit choice in place, including an earlier clear. In automatic
modes, an explicit choice is held until the solver's proposed character changes, so an unchanged view
does not immediately undo it; `ConversationTargetingStatus` reports this as `HeldForScriptedTarget`.
In Manual mode it remains until the game changes it, except that a removed or failed target recovers
to a ready member. Disabling a target does not trigger Manual recovery, and an intentional clear
stays cleared.

Targeting goes through `ConvaiManager` only. A seat with no local `ConvaiCharacter`, or an
`IConvaiCharacterAgent` that is not a `ConvaiCharacter`, cannot be targeted from code.

Target moves, availability and roster changes are reported on the room's typed event surface:

```csharp
manager.Events.OnConversationTargetChanged      += e => { /* e.Phase: Requested, Confirmed, Failed */ };
manager.Events.OnConversationAvailabilityChanged += e => { /* e.CanAcceptPlayerInput, e.CharacterName */ };
manager.Events.OnRoomRosterChanged              += e => { /* e.Change: Joined, Left, Refused */ };
```

Each event carries the character's `CharacterId` and `CharacterName`, not the component. Find the
`ConvaiCharacter` in `manager.Characters` by `CharacterId` when you need it.

> **Warning:** `ConvaiManager.Events` throws while the manager is still starting up. Subscribe in `OnEnable` or `Start`, or guard on
> `ConvaiManager.IsInitialized`; see [React to connection or runtime errors](working-with-events.md#react-to-connection-or-runtime-errors).

The `Requested` phase fires after the SDK closes player input and immediately before it attempts the send;
the send can still fail. `Confirmed` fires when an authoritative service response reconciles the
route, and another player moving the target raises it with no `Requested` before it. Anything the
service does because of the move, including ending the previous character's turn, arrives between
the two, so use `Requested` to show the player something immediately. Every manager target request
receives a terminal `Confirmed` or `Failed` phase. Roster/lifecycle transitions that reconcile together
may be coalesced to the final authoritative target rather than replaying intermediate routes the
room has already left.

### Your own rule

When none of the three modes match your game, for example when the target is the character a UI list
has selected, the one a quest is about or the one standing in a trigger volume, implement
`IConversationTargetProvider`:

```csharp
public sealed class QuestTargetProvider : MonoBehaviour, IConversationTargetProvider
{
    public ConvaiCharacter ResolveTarget(
        IReadOnlyList<ConvaiCharacter> candidates, ConvaiCharacter current) =>
        QuestState.CurrentSpeaker ?? current;

    private void Start() =>
        ConvaiManager.ActiveManager.SetConversationTargetProvider(this);
}
```

Return `null` to leave the conversation where it is. The usual safeguards still apply on top of what
you return: the target never moves mid-sentence, never commits on the first frame and never leaves
nobody listening.

## Choosing which characters join

By default every active character in the loaded scenes joins the room. To send only some of
them, use **Convai Manager** > **Characters Joining The Room**, or from code:

```csharp
manager.SetCharactersToConnect(new[] { sofia, james });
manager.UseAllCharactersForConnection();   // back to the default
```

The selection is the one way to say who is in the room. In a connected multi-character room a
change applies live, as described in [Changing the roster while playing](#changing-the-roster-while-playing). A single-character room takes it on its next connection.

## Changing the roster while playing

In a multi-character room, a character that appears in the scene while the room is connected
joins it without a reconnect, and one that disappears leaves the same way. You do not need to call
anything: instantiate a character prefab, or enable a character GameObject, during play and it is in
the conversation. The Console confirms each edit:

```text
'Sofia' joined the room without reconnecting.
```

Disabling a character does not take it out of the room. It keeps its seat and stops being
addressable: targeting skips it, it cannot be spoken to, and enabling it again makes it addressable
immediately with no round trip and nothing to wait for.

A character leaves the room when it is destroyed, dropped from ownership, or taken out of
**Characters Joining The Room**, not when it is hidden. To empty a seat deliberately, leave the
character out of `ConvaiManager.SetCharactersToConnect`.

A room that connected with one character cannot grow. It is opened for that character alone and
carries no roster, so a later character has nothing to join. That character waits for the next
connection instead, and the Console says so:

```text
'James' cannot join this conversation: the room was opened for a single character, so it has no
roster to join. It will be included the next time the room connects.
```

If characters need to come and go during play, have more than one character active in the scene
before the room connects. That opens a multi-character room, and everything above applies from then on. A
character that is present but disabled does not count. The room is opened for the active ones, so a
scene whose second character starts disabled still opens a single-character room. Either enable it
before connecting, or turn off **Connect On Start** on the Convai Room Manager and connect once everyone
is active.

You do not have to reach Play Mode to find this out. When a scene has more than one character
selected for the room and only one of them is active, the Convai Manager Inspector says the room
cannot grow and offers to enable the others; `Convai.ValidateSetup` reports the same
thing as a warning.

Either way, the character itself is set up (discovered, injected and ready) the moment it appears,
so nothing else needs doing once the room does take it.

A changed player or a changed **Initial Character** is not applied live, because these decide how
the room was created. Those changes queue a reconnect. When a character quietly does not join, enable Debug logging: the SDK
prints the reason it declined (`Live roster change not applied (<reason>); the reconnect path
decides instead.`).

To change the roster from code, change the selection and listen for the result. Joining the room
and becoming ready to hear are separate steps:

```csharp
manager.Events.OnRoomRosterChanged += e => { /* e.Change: Joined, Left, Refused */ };
manager.SetCharactersToConnect(new[] { sofia, james, newCharacter });

await newCharacter.WaitForCharacterReadyAsync();
await manager.TalkToAsync(newCharacter);
```

When the character being addressed leaves, the SDK hands the conversation to a member that stays.
Removing a background member keeps the microphone and a held press open; only removing the current
target gates input for the handover. The SDK never empties the room: a change that would leave no
character is not applied.

Every roster edit emits `OnRoomRosterChanged` with joined, left or refused and a reason. An add or
removal the service refuses as `stale_roster_epoch` is not reported as refused: the SDK reconciles
the live roster once more for that character in the same session instead. A second stale refusal for
the same character is reported like any other.

A target or roster change whose answer from the service is lost settles from the room's later events where they prove the outcome.

If no answer, route or lifecycle event proves the outcome by the deadline, the SDK retires the room
and disconnects it. It does not reconnect by itself: the pending operation faults with a
`TimeoutException` saying the room was retired and disconnected, and the session moves to
`Disconnected`. Call `ConnectAsync` again to continue.

A room holds at most 50 characters, on either path into it. The Convai plan for your API key may
allow fewer, and the service enforces that limit. The SDK checks the 50-character limit on the
client, where the roster is built.

## Knowing when the player can talk

A connected room does not mean the character being addressed can hear anything. It has to be
announced by the service first, and a message sent before that reaches nobody. `ConvaiManager`
reports whether the player can talk:

```csharp
ConvaiManager manager = ConvaiManager.ActiveManager;

manager.AddressedCharacter;              // who the player is talking to, in either kind of room
manager.ConversationAvailability;        // NoCharacter, Offline, Connecting, Preparing, Ready, Answering, Unavailable
manager.ConversationAvailability.CanAcceptPlayerInput();   // Ready or Answering

manager.Events.OnConversationAvailabilityChanged += e => { /* update your UI */ };
```

In `Preparing`, the room is connected and everything else looks healthy, but this character has not
joined the conversation yet. The state is brief, but a message sent during it is lost, including a
greeting typed the instant a character appears.

The shipped chat UI already binds to this: it disables the field, and the prompt names the state
(`Sofia is getting ready…`). If you built your own input, gate it on the same answer:

```csharp
sendButton.interactable = manager.ConversationAvailability.CanAcceptPlayerInput();
```

`ConvaiPlayer.TrySendTextMessage` returns the refusal in words you can show the player:

```csharp
if (!player.TrySendTextMessage(text, out string reason))
    ShowToast(reason);   // "'Sofia' has not finished joining the conversation…"
```

Either way nothing is lost silently: `SendTextMessage` refuses too, and says why in the Console.

Voice is gated on the same answer: push-to-talk refuses while the character cannot hear, and
hands-free waits for the room to confirm its first character before opening the microphone.

### One rule for the field itself

Whatever a chat field says, it must describe the character the message reaches, which is
`AddressedCharacter`, never whoever the player happens to be looking at.

Anything else the player should know about, such as a character joining or one that has left,
belongs somewhere other than the send field. See [Reacting to a character that is joining](#reacting-to-a-character-that-is-joining).

### Reacting to a character that is joining

The SDK reports a character joining a live room and leaves the presentation to you; a nameplate over the character usually suits it better than the chat field.

```csharp
manager.Events.OnRoomRosterChanged += e => { /* e.Change, e.CharacterName */ };

// And per character, at any moment:
someCharacter.ConversationAvailability;   // Preparing while the service is still announcing it
```

The window is short, a second or two, but during it a player looking at a character that is visibly
there gets no answer from the game.

## Initial Dynamic Info with several characters

In an ordinary multi-character room only the active character's **Initial Dynamic Info** is sent, and in a group conversation each member's goes to that member alone; see [Multi-character rooms and group conversations](dynamic-context.md#multi-character-rooms-and-group-conversations).

## When something looks wrong

Run the `Convai.DiagnoseConversation` Convai tool, or check these in order:

| Symptom | Look at |
|---|---|
| The player types and nothing answers | Check `ConvaiManager.ConversationAvailability`. `Preparing` means the character has not joined yet; the message was refused, and the Console says so |
| Only one character ever answers | Check that the other one is `Ready`. A character still starting is not eligible yet |
| Looking at a character does not switch | Its distance or angle may be outside **Range** or **Look Angle** |
| The conversation flickers between two | Raise **Switch Margin** (Look At) or **Proximity Margin** (Proximity), then **Switch Delay** |
| Nothing switches at all | **Chosen By** may be **Manual** |
| The room does not connect | Every character needs a Character ID from the same account as your API key |
| The room refuses with `both use Character ID` | Two characters were given the same ID, usually by duplicating one. Give the copy its own |
| A character enabled during play never joins | The room was opened for a single character and carries no roster. Have both active before it connects |
| It connected with one character and stopped with two | The account has no multi-character access, or the roster is past its plan limit. The Console line says which |

The Convai Manager Inspector shows these states while the game runs. Select it in Play Mode and
the **Live** section names who is being addressed, whether the player can talk to them, whether the room
carries a roster at all, the verdict behind the last targeting decision, and one row per character in
the room with its status and, for a failed one, its failure code.

`ConvaiManager.ConversationTargetingStatus` names the reason the last decision went the way it did,
which separates holding correctly from being stuck. From the outside the two look identical.

## See also

- [Setup](setup.md): project settings and the components a scene needs.
- [API entrypoints](api-entrypoints.md): the SDK's public surface and character voice AudioSources.
- [Gaze](gaze.md): making characters look at the player and at each other.
- [Group conversation](group-conversation.md): characters that talk among themselves while the player joins in.
- [Dynamic context](dynamic-context.md): sending context to each character at run time.
