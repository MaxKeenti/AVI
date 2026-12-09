# Group conversation

In a group conversation, two to four characters talk among themselves. The Convai service chooses who speaks next, and one player can overhear them, walk up and join with push-to-talk.

This preview mode is opt-in and must be enabled for the account or service environment. Contact Convai for access. Without an enabled `ConvaiGroupConversation` component, a room follows the ordinary multi-character behavior described in [Multi-character conversation](multi-character-conversation.md).

## Quick start

Use a Unity 6 project with the Universal Render Pipeline (URP). The sample's cameras, lights and volumes
require URP. Choose **Window** > **TextMeshPro** > **Import TMP Essential Resources** to install its UI font and
material. Follow the steps under "Before entering Play Mode" in the sample's `README.md`, including credential
configuration; the simulator itself makes no connection.

In an Asset Store install the **Multi-Character Sample** is already at `Assets/Convai SDK For Unity/Samples/MultiCharacterSample/`; in a UPM install, import it from the package's **Samples** tab in Package Manager. Open `Scenes/GroupConversationSample.unity` beside `Scenes/MultiCharacterSample.unity`. Configure the sample characters with distinct Character IDs from your account. Keep **Use 3D Audio** enabled on each character.

The group scene contains the group component, three workshop characters, topics, aliases and a debug
overlay. Its anchor defaults to the characters' starting center. The simulator is enabled and the Convai Room
Manager's **Connect On Start** is off. Use WASD and the mouse to move and look, hold T to participate,
and press F9 to toggle the overlay. **Connect On Start** is the only automatic connection: with it off,
nothing connects on its own, including characters enabled later during play; explicit
`ConvaiManager.ConnectAsync` and `StartConversationAsync` calls still work. To use the service, disable the simulator and enable **Connect On
Start**. The simulator plays no voices and does not validate microphone, service or device behavior.

The sample's Convai Actions components are empty. Before testing against the service, give each member at least one
action; see [Where actions are configured](actions.md#where-actions-are-configured).

## Setup

1. Start with a working room containing two to four characters. Each needs a distinct Character ID, an `AudioSource` and a `ConvaiAudioOutput`.
2. Set **Convai Room Manager** > **Conversation** > **How The Player Talks** to **Push To Talk**. Each release is committed under its press's ID, which associates speech with its press, on every platform including WebGL.
3. On the Convai Manager, choose **Add Component** > **Convai** > **Group Conversation**. Use one enabled component per scene; if several are enabled, the latest one drives the room and logs a warning.
4. Write the **Scene Brief**, add topics and optionally assign aliases and an anchor.
5. Give each character a collider around head height. Group gaze casts from the player's camera through its center of view, using **Spatial Query Layers**. The overlay's gaze field should identify the character being looked at. The ordinary multi-character targeting solver does not require colliders; group gaze sampling does.
6. Connect. The group mode and authored setup are fixed for that connection. Configuration changes apply at the next connect. Disabling the component stops its spatial updates and forwarded events; it does not turn the connected room into an ordinary room.

The preview supports one player, one group and two to four characters, on Windows desktop. Hands-free input, WebGL release, realtime or speech-to-speech models, roster changes during a conversation and recovery across a service restart are outside this version's supported flow.

### Configuration

| Field | Behavior and limits |
|---|---|
| **Player Display Name** | The SDK default is empty, which uses the service default `the visitor`. At most 64 characters. |
| **Scene Brief** | Required shared situation, at most 4000 characters. |
| **Topics** | At most 20. Each needs text of at most 500 characters and a unique ID of at most 64 characters. An empty ID becomes `t1`, `t2` and so on. The optional Starter must be in the room. |
| **Members** | Optional per-character aliases. At most five aliases of 32 characters each. Each character must be in the room and listed once. |
| **Anchor** | The group's location. Empty uses the center of the characters when the session starts. |
| **Spatial Query Layers** | Layers used for visibility and gaze queries. |
| **Drive Gaze** | Whether character heads follow the conversation. On by default and changeable during play. |
| **Spatial and Timing Overrides** | Send a value only when its Override box is checked. |

| Override | Displayed default | Meaning |
|---|---:|---|
| **Hearing Range M** | 10 | Player distance, in meters, within which the conversation runs. |
| **Pause Hysteresis M** | 2 | Additional distance before walking away stops it. |
| **Address Radius M** | 5 | Distance within which a character counts as part of "everyone". |
| **Group Radius M** | 4 | Distance from the anchor for group membership. |
| **Gaze Dwell Threshold** | 0.6 | Fraction of a press spent looking at a character to address them. |
| **Lull Seconds** | 30 | Quiet time before advancing the topic. |
| **Player Reply Wait Seconds** | 8 | How long the characters hold the floor for the player after a character speaks to the player. |
| **Reply To Question Window Seconds** | 8 | How long after a character asks the player a question a press that starts in this window still answers that character, when the player has not looked at any character for the gaze dwell threshold. |
| **Empty Transcript Timeout Seconds** | 4 | The SDK enables this override by default in place of the service's shorter default. |
| **Greeting Reentry Seconds** | 60 | Absence before another greeting is allowed. |
| **Line Timeout Seconds** | 20 | Service deadline for a line's first audio, counted from the invitation to speak. Once the audio plays, the line runs while it keeps playing, up to 60 s. |

Distances must be greater than zero and at most 1000 m, except Pause Hysteresis, which may be zero. Timing overrides must be greater than zero and at most 3600 s. Gaze Dwell Threshold must be greater than zero and at most 1. NaN and infinity are rejected.

The component's Inspector and the Convai tools report invalid fields before connection. Connect also checks the roster, topics, aliases, display name and overrides. Invalid local setup fails with `ConnectionBadRequest`; the message begins `Group conversation refused.` and names the field. Group rooms create their own room and cannot join an existing one.

Group connections use audio only. Vision On is downgraded with a warning; vision is not sent.

### Service availability and refusals

`group_conversation_disabled` means the account or service environment has not enabled this mode. Contact Convai or disable the group component to connect as an ordinary multi-character room. Do not change credentials or server endpoints merely to bypass this refusal.

| Service code | Meaning |
|---|---|
| `group_conversation_disabled` | Group conversation is not enabled for the account or service environment. |
| `group_conversation_invalid` | A field failed validation. |
| `group_conversation_roster_size` | The roster does not contain two to four characters. |
| `group_conversation_conflicts_group_chat` | The request also enabled group chat. |
| `unsupported_llm_for_group_conversation` | A member needs a text model with separate text-to-speech. |
| `unsupported_action_protocol_topology` | The requested action protocol does not support this roster topology. |

Use `Convai.ConfigureGroupConversation` for reversible authoring with preview and Undo. `Convai.ValidateSetup` reports the same setup warnings as the component's Inspector. At run time, read the component's `State`, `Status`, `MissedEventCount` and `LateEventCount`, or the debug overlay. Neither a successful authoring tool nor the simulator proves that a service connection or device audio works.

## Runtime behavior

### Starting and moving around

The SDK waits for all members to become ready, or 15 s, before signaling the service that the group can start. `IsStarted` and `Started` mean this start signal was sent, not that a character has begun speaking. A failed send is retried.

Spatial measurements run at 10 Hz, and every frame while a press is held. Updates are sent at most five times per second when distance changes by at least 0.25 m or view/gaze changes, with a keepalive at least every 2 s. They describe player and group distance, visibility and gaze.

The service starts when the player is within hearing range and at least two characters are within the group radius. Walking past Hearing Range plus Pause Hysteresis stops the conversation after the current line. The state becomes `Idle` with `Status.PlayerInRange == false`. `Paused` is an explicit pause and holds until resumed.

Automatic targeting holds the current target while that character can hear, reported as `HeldForGroupConversation`. It consults the camera or custom provider again only when the target becomes unavailable. `manager.TalkTo(character)`, or `await manager.TalkToAsync(character)` to wait for the result, moves it explicitly. In group mode this target selects whose speech recognition receives the microphone; the service chooses who answers.

### Push-to-talk

A press fades character audio within 100 ms, clears queued audio and stops lip sync. Running actions continue. Old speech, actions and emotions from the interrupted line are suppressed.

On release, the SDK sends the held duration and gaze dwell. The service decides who was addressed from names, aliases, group words and gaze, then reports `PlayerUtteranceResolved`.

The next press can start after the release is committed; it does not wait for a character's reply. A matching player utterance also settles the release when the commit acknowledgment was lost. A group commit timeout reopens input with a warning; a transport send failure or ended session remains an error. See [Turn-taking](turn-taking.md).

A press can be refused because the previous capture is still finishing, the character is not the conversation target, the target is changing, or the group is still starting. Read `ConvaiPushToTalkController.BlockedReason` for the reason.

A new press never unmutes the previous press's reply while the new press is held. After release, unresolved press muting is lifted within about 4 s so lost events cannot keep the characters silent indefinitely. Audio dropped while muted is not replayed.

Voice barge-in is disabled, and no interrupt is ever sent in a group room: `ConvaiManager.InterruptBot` completes at once as `Refused` (reason `unsupported_in_group_conversation`) and logs a warning once. Push-to-talk is the only way to interrupt. Until the group session starts, presses are refused too, so nothing can interrupt in that window.

### Actions and context

The SDK temporarily disables **Stop When Player Speaks** only on dispatchers where it was enabled, and restores those settings on disconnect. It leaves dispatchers that already had the setting off unchanged.

Each member sends its own Convai Actions configuration; a member that sends none falls back to the action names saved on its own character in Convai, and the **Agentic Actions** switch in the Convai playground applies to each member separately; see [Where actions are configured](actions.md#where-actions-are-configured). Give each character that hands work to another character its own action source and target configuration.

Action Feedback reports activities still running after 300 ms, then always reports their finish, including when feedback is Off. The finish carries `succeeded`, `partial`, `cancelled` or `failed`, plus a delivery policy. **Remember Only** is silent; **Mention If Relevant** permits a later reply; **Tell The Player** requests a report at a free moment. When no action supplied an answer, its success/failure feedback setting chooses the delivery.

Each member's Initial Dynamic Info goes to that member alone after it joins and must fit the 15,360-byte data limit, and dynamic context, attention and runtime action updates stay silent in group mode; see [Multi-character rooms and group conversations](dynamic-context.md#multi-character-rooms-and-group-conversations).

Use a scene event when characters may react:

```csharp
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Room;

var result = await group.SendSceneEventAsync(
    "An alarm starts near line 2.", SceneEventReaction.Volunteer);
if (result.Status != ServerCommandStatus.Succeeded)
    UnityEngine.Debug.LogWarning($"Scene event: {result.Status}");
```

Use `SceneEventReaction.None` for a silent fact. Optional character arguments restrict the audience.

Typed player text, narrative triggers, vision triggers, text-to-speech (TTS) and speech-to-text (STT) toggles, `ForceUserStoppedSpeaking`, `ForceUserStoppedSpeakingAsync` and respond-mode updates are refused in group rooms; `ForceUserStoppedSpeakingAsync` fails with `InvalidOperationException`. `ConvaiPlayer.TrySendTextMessage` returns false with a reason directing the player to push-to-talk. When the connect request spawns the room's members, each one receives the scene's world objects with it. After connect, template keys and scene metadata updates reach only the conversation target; non-target members retain them for a later target change and log a warning.

### Gaze and transcripts

With **Drive Gaze** enabled, each member's own conversation gaze follows the group, timed by what the player hears rather than by room events. A member counts as speaking from its first audible sample to its playback stop, the same signal that starts lip sync. A line the service has started, a floor in a state update, or an invitation the member declines turns nobody's head. Listeners react one at a time with the reaction delays of their gaze profile, and keep watching the last speaker through pauses and short gaps. They turn when somebody else is heard.

The line a member is heard saying supplies its addressee. The service usually names it only once the line has ended, if at all, so until it does the line's own words stand in when they say who they are for: a name set off by punctuation ("Ryan, what do you think?", "What about you, Ryan?") addresses that member or the player, and "everyone" or a plural "you" ("What do you all think?") addresses the whole group. A name merely mentioned ("Ryan told me") addresses nobody. Names are each member's Character Name, its first word when no other member shares it, the group's aliases (`SetAliases`), and the Player Display Name when one is set; they must match what the characters say, letter case included, and the rules are written for English. Otherwise the line it replies to stands in. A speaker holds the member or player its line is addressed to, with occasional eye-led glances at the rest of the group (none when the profile's audience checks are off). It shares a line addressed to everyone, or to nobody in particular, with looks of varied length. When its measured voice level follows the voice (it falls silent between lines), the looks tend to change in its pauses between phrases. The player is part of that audience only when the line is addressed to everyone. A speaker finishes on whoever the line was for. When the line is over and the voice has stopped, the floor is free for the next speaker at once, and the group looks to the addressee while it waits for the reply. A line addressed to the player therefore turns the group to the player; other lines do not. After the player speaks, the group expects the first member in the service's answer queue (`LastPlayerUtterance.Queue`) to answer, not the input target, until a newer press opens.

`PlayerTurn`, `WaitingForPlayer` and `Lull` change no looks by themselves. The player's own voice draws the group's attention the same way a member's does. `Idle` and `Paused` release every look, and after a resume only new audio turns heads. A member who leaves the group radius, a press that mutes a speaker, a disconnect and turning **Drive Gaze** off each release the looks they make stale; turning it on while a member is speaking follows that member at once. A character's **Follows The Conversation** setting shapes it as a listener only: as the speaker, it looks where its own line goes, unless its Looks At Other Characters component turns off **Look At Others**. Group looks follow the same rules as any other character-to-character look: a member whose Looks At Other Characters component has **Publish Self** off is not looked at, and any scripted look (`GazeAt`, `GlanceAt`, a travel check-in or a curiosity glance) wins over a group look. Looks at other members are aimed between their eyes when the rig maps eye bones, otherwise at the head bone; this applies to all character-to-character gaze, not only groups. In a WebGL player, where the browser plays the voice, a member counts as heard while its measured voice level is above silence, judged against the output's Volume. While the output is muted (a character mute included) or at volume 0, or the browser cannot measure the voice yet, a member counts as heard while `ConvaiCharacter.IsSpeaking` is true, which follows the service's speaking events and is less exact at the edges. On native platforms the output's Volume and Mute do not change who counts as heard. The voice level is measured as the player hears it, though, so while a speaker's voice is silenced (muted, at volume 0, or on native platforms with `AudioListener.volume` at 0 or `AudioListener.pause` set) it has no pauses to time its looks by, and they change at their usual pace instead.

Use `ConvaiManager.Transcripts` for text and captions. `TranscriptEntry.Correlation.ConversationLineId` associates character replies with group lines when speaker and event order establish the match. A late start does not retag an already-open unrelated reply. Player entries and ordinary-room entries have no group line ID. See [Working with events](working-with-events.md).

## Events and commands

`ConvaiGroupConversation` is the public entrypoint in `Convai.Runtime.GroupConversation`. The room owns its internal session and transport types; applications do not construct or dispose them.

| Member | Purpose |
|---|---|
| `Active` | Enabled component, or null. |
| `IsStarted`, `Started` | The start signal has been sent for the attached session. |
| `Stopped` | Raised once when the attached session ends, is replaced, or the component stops following it. `State`, `Status` and `IsStarted` are already reset; treat every `LineStarted` without a `LineEnded` as over. |
| `State`, `Status` | Current enum and immutable `GroupConversationStatus` snapshot. Status is null before a state arrives. |
| `LastPlayerUtterance` | Latest immutable `GroupConversationPlayerUtterance`, or null. |
| `LastSnapshot` | Latest spatial measurement, which may not have been sent yet. |
| `GroupRadius`, `HearingRange` | The distances in meters the session connected with, or the next connect's. |
| `MissedEventCount`, `LateEventCount` | Room events of the current session that never arrived, or arrived after a newer one; 0 without a session. |
| `StateChanged` | Receives a `GroupConversationStatus`. |
| `LineStarted`, `LineAddresseeResolved`, `LineEnded` | Receive immutable `GroupConversationLine` snapshots. Match snapshots by `LineId`. A `LineEnded` snapshot is final. |
| `PlayerUtteranceResolved` | Receives the transcript and typed addressing decision. |
| `CommandFailed` | Receives `GroupConversationCommandFailure` for untracked protocol refusals. Use a tracked command's result for its outcome. |
| `PauseAsync`, `ResumeAsync` | Pause after the current line or resume. |
| `NextTopicAsync`, `SetTopicAsync(id, text, starter)` | Advance the topic or set one, optionally choosing its starter. Past the last authored topic, `NextTopicAsync` opens a free topic. |
| `SendSceneEventAsync(text, reaction, audience)` | Send a scene fact. |
| `TryGetCharacter(membershipId, out character)` | Resolve a membership to its scene character. |
| `SetAliases(character, aliases)`, `GetAliases(character)` | Replace or read a character's aliases for the next connect. Null or an empty list removes the character's entry. |

Commands return `IConvaiOperation<ServerCommandResult>`. Await and inspect `Status` and `Reason`; completion alone is not acceptance. The first success settles a command. A service refusal returns `Failed` with the service's code, after a short grace for another member's acceptance. A command the service refuses or never answers also logs one warning with its type and code, whether or not anything awaits it. Cancellation stops the local wait and cannot retract a message already sent.

| Status | Reason | Meaning | Send again? |
|---|---|---|---|
| `Unanswered` | `command_timeout` | Sent, with no answer within 15 s. | It may have been applied; check the conversation's `Status` before repeating it. |
| `Unanswered` | `session_closed` | Sent, and the session closed before an answer. | After reconnecting, if it still matters. |
| `NotConnected` | `no_session` | No group conversation is running. | After the conversation starts. |
| `NotConnected` | `session_closed` | The session closed before the command was sent. | After reconnecting. |
| `NotConnected` | `send_failed` | The transport failed to send it. | Yes, once the room is connected. |
| `Refused` | `conversation_not_started` | A topic change or scene event sent before the start signal, or a held pause or resume when the start signal never went out. | Yes, after `Started`. |
| `Refused` | `superseded` | A newer pause or resume, held before the start signal, replaced it. | No; the newer one is sent. |
| `Refused` | `payload_too_large` | Over LiveKit's 15,360-byte data limit, or it could not be serialized. | No; shorten it. |

The service code `conversation_not_running` means a command arrived before the start signal. The SDK prevents that for public commands: before the start signal, the latest pause or resume is held and sent after it, and topic changes and scene events are refused. An unknown starter or audience character, or an invalid reaction enum, faults the operation with an argument exception. Service validation failures are returned in the command result.

State, line reason, line status, addressee and player-addressing fields use enums. Unknown service values map to `Unknown`. `HasEnded` distinguishes an unfinished line from a recovered end whose status is `Unknown`.

```csharp
using Convai.Runtime.Components;
using Convai.Runtime.GroupConversation;
using UnityEngine;

public sealed class GroupConversationListener : MonoBehaviour
{
    [SerializeField] private ConvaiGroupConversation _group;

    private void OnEnable() => _group.LineStarted += OnLineStarted;
    private void OnDisable() => _group.LineStarted -= OnLineStarted;

    private void OnLineStarted(GroupConversationLine line)
    {
        // The flags describe the line when the event was raised. A cut-off line can become audible later,
        // for example after a refused press, and no event is raised when it does.
        if (line.IsCutOff || line.IsSuperseded || line.HasEnded) return;
        if (_group.TryGetCharacter(line.SpeakerMembershipId, out ConvaiCharacter speaker))
            Debug.Log($"{speaker.CharacterName} has the floor ({line.Reason}).");
    }
}
```

Use the flags on the snapshot for each event; do not retain mutable session state or rebuild generation rules. `Text`, `Transcript` and command failure messages may contain conversation or scene text and should not be logged by diagnostics.

### Configure from code

Configure before connecting:

```csharp
group.SceneBrief = "Three technicians are preparing the next inspection.";
group.PlayerDisplayName = "the supervisor";
group.Anchor = groupAnchor;
group.Topics = new[]
{
    new GroupConversationTopicSettings { Id = "inspection", Text = "Discuss the next inspection.", Starter = elena }
};
group.SetAliases(elena, new[] { "lead", "boss" });   // null or an empty list removes Elena's entry
group.DriveGaze = true;
group.HearingRangeOverride = 12f;   // meters; null restores the service default
group.EmptyTranscriptTimeoutSecondsOverride = 4f;
```

`SceneBrief`, `PlayerDisplayName`, `Topics`, `Anchor`, `SpatialQueryLayers` and aliases apply at the next connection. Changing them during a session logs a warning. Use topic commands for live topic changes.

## When room events are lost

The SDK recovers the visible conversation from later room events, and `MissedEventCount` and `LateEventCount` on `ConvaiGroupConversation`, also shown on the debug overlay, count room events that never arrived or arrived late (not lost voice packets); read `ConvaiManager.Transcripts` for what was said.

## Preview service behavior and limits

The current preview service has limits that the simulator does not reproduce:

- The first audio can take 20 to 30 s. A member whose readiness report is lost may remain silent.
- When the authored topics run out, the service has one character bring up something new after the lull: a free topic. `Status.Topic.Id` is then `free-1`, `free-2` and so on, `Status.Topic.Text` is null, and the opening line's reason is `Topic`. If a free topic dies quickly, the next lull doubles, up to about 5 minutes, until a press, scene event or `SetTopicAsync`. Topic IDs starting with `free-` are reserved, and connect refuses them.
- Walking out of range drops queued replies; a pause keeps them. Volunteer scene events and tell reports while inactive may not produce a later spoken reply.
- The addressee of a plain reply may arrive only at the line's end.
- The service accepts a hold of up to 600 s.
- Reconnect after a service restart. The SDK does not resume the old group session.

## Simulator and diagnostics

`ConvaiGroupConversationSimulator` runs in the Editor or a development build while no live room is connected; in a release build it does nothing. While it runs, its conversation is the room's group conversation. Keep a Convai Manager in the rehearsal scene: without one there is no room, so characters, object state, lip sync and the overlay do not see the simulated conversation. It uses the same public events, gaze and overlay, with a simpler local speaker-selection model. It plays no voice or lip sync. Hold the configured push-to-talk key to participate; the press goes to the Convai Manager's addressed character, else the first member. Use it for rehearsal only; its behavior does not reproduce the service.

`ConvaiGroupConversationDebugOverlay` runs in the Editor and development builds by default. Its toggle key, F9 by default, shows or hides it; player builds start with it hidden, even when the scene saved it as visible. It shows state, floor, topics, busy members, handoff latency, spatial measurements, gaze, muting, press dwell and loss counts. Transcript display is off by default. Its **Allow In Release Builds** setting is required to use it outside development builds.

### Handoff latency

Each group session writes one Info line, category SDK, starting `[Convai Group Conversation] Handoff:`, whenever the floor passes from one character's line to the next one heard, with the silence the player heard in `silence_ms` and line IDs, never what was said.

## See also

- [Multi-character conversation](multi-character-conversation.md): rooms where the player talks to one character at a time
- [Turn-taking](turn-taking.md): push-to-talk input, release results and recovery
- [Actions](actions.md): configuring the actions each member can run
- [Dynamic context](dynamic-context.md): sending context to characters at run time
- [Gaze](gaze.md): gaze profiles, reaction delays and Looks At Other Characters settings
- [Working with events](working-with-events.md): transcripts and other conversation events
