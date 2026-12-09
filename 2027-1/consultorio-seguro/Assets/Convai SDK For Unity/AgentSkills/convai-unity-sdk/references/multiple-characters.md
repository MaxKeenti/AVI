# More than one character in a scene

A Convai room holds every active Convai Character in the loaded scenes, and the SDK works out which
one the player is addressing. There is no multi-character mode to switch on, no component to add and
no field to fill.

**Adding a second working character to a working scene is the whole setup.** Before configuring
anything, check whether the request actually needs a change. Most do not.

Every character needs a Character ID from the same Convai account as the project's credentials, and
that account needs multi-character access. Without it the room refuses to connect the moment a second
character joins, including the character that worked before.

## Adding a character

Put its prefab in the scene with `prefab_instantiate`, which accepts only `.prefab` assets (a raw
model file has to be placed in the Editor), then run `Convai.ConfigureCharacter` on it with its own
Character ID and `addAudioOutput`. `Convai.SetupConversationScene` builds a whole first conversation
and is not the tool for a scene that already has one.

Each character needs a Character ID of its own. Duplicating a working character copies its ID, and two
characters sharing one are refused at connect because ownership, participants and audio are all routed
by it. `Convai.ValidateSetup` and `Convai.DiagnoseConversation` both name the pair.

Have every character that should join active before the room connects. A character that is present but
disabled does not count, and `Convai.ValidateSetup` warns before Play Mode when a scene is about to open
a single-character room by accident.

## Diagnose first

`Convai.DiagnoseConversation` answers every question this page is about:

- `configuration.conversationTargeting` — the rule, eligibility and switch margins, plus `isShippedDefault`.
- `runtime.addressedCharacter` — who the player is talking to, in either shape of room.
- `runtime.conversationAvailability` / `runtime.playerCanTalk` — whether a message sent right now
  would reach anybody.
- `runtime.multiCharacter.roster` — each membership's status and failure code.
- `runtime.multiCharacter.targetingVerdict` — the reason behind the last decision.

The verdict is the one to read carefully. A conversation that is holding correctly and one that is
stuck look identical from outside; `HeldForDelay`, `HeldForPlayerSpeech`, `HeldForAnotherPlayer`,
`HeldForScriptedTarget` (game code moved or cleared the target with `TalkTo` or `ClearConversationTargetAsync`),
`HeldForGroupConversation` and `AlreadyActive` are working, and only the absence of any movement over many seconds with a better candidate in view
is a fault.

## Symptom to cause

| Symptom | Read | Usual cause |
|---|---|---|
| Only one character ever answers | `roster[].status` | The other is `Starting`, not `Ready`. A character that has not joined yet is not eligible |
| The player types and nothing answers | `conversationAvailability` | `Preparing` — connected, but this character has not been announced. The message was refused and the Console says so |
| Looking at a character does not switch | `conversationTargeting.within` / `lookAngle` | The character is outside the eligibility shape |
| The conversation flickers between two | `switchMargin` (LookAt) or `proximityMargin` (Proximity), then `switchDelaySeconds` | Two characters close together. Raise the margin first |
| Nothing switches at all | `conversationTargeting.mode` | `Manual`. The game owns the choice |
| A character spawned during play never joins | Console | A room opened with one character carries no roster and cannot grow. It joins on the next connection |
| The room stopped connecting when a second character arrived | `lastSessionErrorCode` | `connection.connect_multi_character_not_allowed` — the account lacks multi-character access. Nothing in the scene is wrong |

## Configuring

`Convai.ConfigureConversationTargeting` changes the rule and the room selection. Every field is optional
and omitting one leaves it as the project authored it. The default Look At rule reads the camera rather
than the input, so mouse, gamepad, touch and head-mounted displays all work unchanged.

- Flicker: raise `switchMargin` in LookAt or `proximityMargin` in Proximity first, `switchDelaySeconds` second. Do **not** reach for
  `maxDistance` or `maxAngle` — those decide who is eligible, not who is preferred, and shrinking
  them makes the conversation stick to whoever was closest last.
- Scripted or menu-driven conversations: `targetingMode: "Manual"`, then move it from game code with
  `ConvaiManager.TalkTo(character)` (also callable from a UnityEvent), or `await
  ConvaiManager.TalkToAsync(character)` to get the result; `await ConvaiManager.ClearConversationTargetAsync()`
  leaves nobody addressed. Neither operation can be cancelled. Explicit choices hold until the automatic proposal
  changes; Manual mode recovers only if the target leaves or fails. Only a scene `ConvaiCharacter` can be targeted
  from code.
- A rule the three modes cannot express — the character a quest is about, the one in a trigger
  volume — is `IConversationTargetProvider`, not a tuning value. Write the component; the SDK keeps
  applying the rules that stop it feeling wrong on top of whatever it returns.
- `includedCharacterInstanceIds` is the **exact** set. A character left out is excluded, and setting
  it at all switches the manager to an explicit selection, after which characters added to the scene
  later stay out until they are included too. Read the current set from the diagnosis first, or send
  `includeAllCharacters: true` to go back to the shipped default.

## Two things that are not settings

**One character speaks at a time.** Moving the conversation ends the previous character's answer.
That is the service's rule, not something the SDK can be configured out of. A line that must be
heard in full needs `Manual` targeting or a `ConvaiCharacter.IsSpeaking` check.

**The target never clears itself.** When nobody qualifies, the last character addressed keeps the
conversation, because a cleared target means the player speaks and nothing answers.

## Reacting from game code

A message sent before the addressed character has been announced reaches nobody. Gate any custom input
on `ConvaiManager.ConversationAvailability`.

`ConvaiManager.Events` carries the three that matter: `OnConversationTargetChanged` (Requested,
Confirmed and Failed — the first two a round trip apart), `OnConversationAvailabilityChanged`, and
`OnRoomRosterChanged`. `Convai.TraceRuntimeEvents` records all three, which is how to see what
happened in Play Mode rather than what the scene is configured to do.

## Changing a live room from MCP

Preview `Convai.SetConversationTarget`, then call it with `dryRun: false` in Play Mode to move the
conversation and wait for the service's authoritative target response. If the player is mid-utterance,
the tool instead reports a replaceable local queue with `executed: false`; use
`Convai.WaitForMultiCharacterState` after speech ends to observe the canonical target. Preview
`Convai.UpdateCharacterRoster`, then apply it to add or remove one local character instance and wait
for the roster acknowledgement. Both tools use exact instance IDs from `Convai.InspectScene`, never
change Play Mode, and return route/roster epochs so the result can be reconciled with
`Convai.DiagnoseConversation`.

After adding a character, call `Convai.WaitForCharacterReady` before targeting it. The roster
acknowledgement can arrive while the new member is still `Starting`; the readiness wait ends only
when that exact current-room membership is usable or has failed, and timing out does not cancel its
startup. Use `Convai.WaitForMultiCharacterState` when the desired outcome spans target, roster size,
route/roster epoch, all-member readiness, or conversation availability.

For scene authoring, `Convai.SetupMultiCharacterRoster` previews and applies the exact next-room set
plus an optional initial character in one call, after checking that at least two characters have
non-empty, unique Character IDs. `Convai.SimulateConversationTargeting` is the read-only way to tune
LookAt or Proximity: it explains every candidate's geometry, effective score, eligibility, and the
geometric proposal without entering Play Mode or contacting the backend. It also reports the live
proposal when an ineligible current target forces recovery to the first eligible character in the
authoritative room-membership order. The
live switch-delay, player-speech, and pending-command gates still decide whether that proposal can
switch now. Camera-less scenes use the same owned-player fallback as the live runtime. A wait ends
with `ROOM_SESSION_CHANGED` when its room disconnects or is replaced, rather than reporting a stale
timeout or startup failure.

These are live-room operations, not scene authoring. They do not reconnect a single-character room,
save a scene, change the next connection's selection, or bypass the account's multi-character gate.

Full reference: `Documentation/multi-character-conversation.md`.

## Group conversation

A separate, opt-in mode (v0.1): 2 to 4 characters talk among themselves, the Convai service decides who
speaks next, and the player overhears and joins with push-to-talk. Everything above still applies to
an ordinary multi-character room; this mode starts only when an enabled `ConvaiGroupConversation`
(**Convai/Group Conversation**) is in the scene when the room connects.

Use it only when the request is for characters talking with each other. "Several characters, the
player talks to one at a time" is the ordinary room and needs no component.

**Setting it up.** Preview `Convai.ConfigureGroupConversation`, then apply it with `dryRun: false`.
It reuses the scene's component, else adds one to the only Convai Manager (or to the GameObject
`targetInstanceId` names), and sets the scene brief, topics, member aliases, anchor, overrides and
head-turns. The scene also needs:

- 2 to 4 characters joining the room, each with its own Character ID;
- Push To Talk input on the room (`Convai.ConfigureRoom` `inputMode: PushToTalk`), on any platform including WebGL.
  The connect refuses Hands Free;
- a scene brief. The connect refuses an empty one.

The tool lists a missing brief under `requiredInputs`, and warns about the character count, the
input mode, a disabled component and a second enabled one; it also checks topic starters, aliases, player-name length and finite override ranges. Character ID
validation belongs to `Convai.ValidateSetup` and the connection; this tool does not replace those checks.
v0.1 targets Windows desktop; live device and backend qualification remain separate.

**What the player sees.** A press silences every character at once; a character speaks again only
when the service gives it a new line. Looking around records gaze for the service but keeps the microphone on its current target while
that member can hear (`HeldForGroupConversation`). `TalkTo` explicitly moves it. Running actions keep going through a press. Dynamic context sent to a character in this mode
is silent; to make characters react to something, game code calls
`ConvaiGroupConversation.SendSceneEventAsync`.

**Diagnosing.** A refused connect logs "Group conversation refused." with the field at fault, or the
service's code in `lastSessionErrorCode` (`group_conversation_disabled`, `group_conversation_invalid`,
`group_conversation_roster_size`, `unsupported_llm_for_group_conversation`, and others). A press can be refused because the group is starting, no target can hear,
or the target is changing. Read `ConvaiPushToTalkController.BlockedReason` for the refusal. For rehearsal without the service, add `ConvaiGroupConversationSimulator`
(a stand-in server that runs in Play Mode, in the Editor or a development build, while the room is
not connected) and `ConvaiGroupConversationDebugOverlay` (toggled with F9) to the scene.

Require account/server group access; do not assume access from a scene's setup. The service can take
20 to 30 seconds to produce its first audio, does not wrap topics and drops queued answers on pause
or walk-out. `GroupConversationSample.unity` provides a separate authored starting point. Group gaze
needs head-height colliders included in Spatial Query Layers; confirm the overlay reports a gaze hit.
Keep each character's voice AudioSource exclusive and enable 3D audio.

The component is the public API. Its events return immutable typed snapshots. Await control and
scene-event operations and inspect `ServerCommandResult.Status` and `Reason`; sent does not mean accepted.
Before client-ready, the latest pause/resume is held and topic/scene commands are refused
(`conversation_not_started`). With no session a command returns `NotConnected` (`no_session`); a transport
failure returns `NotConnected` (`send_failed`), which can be sent again; an oversize message returns `Refused`
(`payload_too_large`). `Stopped` marks the end of a session, and `MissedEventCount`/`LateEventCount` count lost
and late room events. Empty action sources fall back to dashboard actions, so give each member at least one
dashboard action before testing live. The simulator supplies canned text and no voice or lip sync.

Full reference: `Documentation/group-conversation.md`.
