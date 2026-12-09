# Conversation flow

Conversation Flow tracks where a character is in the conversation: idle, attending, listening, thinking, speaking, reacting, interrupted or settling. Gaze, Emotion, Body Animation and Body Language all read this state, so it decides when the character looks up, listens, gestures and winds down. Read it when you want to tune how long a character dwells in each beat of a turn, react to the player starting to talk, or play a reaction from game code.

## Quick start

1. Add **Convai Character** to your model's root.
2. Add **Add Component** > **Convai** > **Embodiment** > **Conversation Flow** to the same GameObject. Feature setup adds it for you: in Play Mode, Emotion adds it to a character that has none, and the Embodiment Editor's **Set Up This Character** shows it.
3. Leave the profile slot empty to run on the built-in timings, or assign a Conversation Flow Profile.
4. Enter Play Mode and talk to the character. The component's Inspector shows the current state in its **Live** rows.

## Components and menus

| Component | Type | Where | What it does |
| --- | --- | --- | --- |
| Conversation Flow | `ConvaiConversationFlowController` | **Add Component** > **Convai** > **Embodiment** > **Conversation Flow** | Runs the dialogue state for one character. |
| Conversation Flow Profile | `ConvaiConversationFlowProfile` | **Assets** > **Create** > **Convai** > **Embodiment** > **Conversation Flow Profile** | Timings for each beat of a turn, plus two on/off switches. Optional. |

## Settings

| Setting | What it decides |
| --- | --- |
| **Transition Duration** (default 0.25 s) | How long the crossfade between any two dialogue states takes. |
| **Thinking Min Hold** (default 0.25 s), **Thinking Max Hold** (default 2.5 s) | The window the character holds a Thinking beat after the player finishes a turn: at least the minimum, and no longer than the maximum before it gives up waiting and returns to attending. A minimum above the maximum is corrected when you leave the field. |
| **Attending Grace Period** (default 0.3 s) | How long it keeps listening after the player stops speaking without committing a turn. |
| **Settling Duration** (default 0.6 s) | The beat after the character stops speaking, before it relaxes. |
| **Idle Return Delay** (default 60 s) | How long a silence has to last before the conversation cools all the way back to idle. |
| **Interrupted Freeze Duration** (default 0.25 s) | How long it holds still after being cut off. |
| **Speaking Base Energy** (default 0.6) | The baseline intensity other features read while it talks. Body Language scales its gesticulation off this. |
| **Notice You Locally** (default on) | Whether the character may react the moment the player starts talking, instead of waiting for the Convai service to confirm it. |
| **Stop When The Voice Stops** (default on) | Whether the character stops performing when its voice stops, instead of waiting for the service to confirm the turn is over. |
| **Voice End Hold** (default 0.4 s) | How long the character keeps performing after its voice stops. |

## When the character stops performing

The character stops performing as soon as the SDK knows its reply is over, which is usually before the Convai service confirms it.

- With lip sync on the character, the reply ends the moment its last mouth shape has played and the voice has stopped, with no hold. A quiet stretch while animation is still ahead is a pause inside the reply, and the character keeps performing.
- Without lip sync, the SDK waits out **Voice End Hold** before judging the turn finished. A voice that returns inside that window cancels the ending. If a reply goes silent for longer than the hold, the character winds down and picks back up when the voice returns. Raise the setting if you see that happen; lower it to make endings land sooner.
- The mouth closes over the lip sync settle duration (default 0.35 s), and the body waits out the hold behind it.
- The service still ends the turn at once when the player interrupts or a reply is canceled, and `ConvaiCharacter.IsSpeaking` still reports the service's verdict.
- With **Stop When The Voice Stops** off, the character performs until the service says the turn is over.

The Inspector's **Live** rows show what ended a turn (**Heard By**, **Ended By**) and how far ahead of the service it was (**Service Late**).

In a room holding several characters, only the character the player is addressing (`ConvaiManager.AddressedCharacter`) takes the player's turn and moves through Listening, Thinking and Speaking. The others stay in Idle, where their own Gaze and Body Language decide how they behave as bystanders.

## Noticing the player before the service does

The SDK watches locally for the player starting to talk and publishes `LocalPlayerActivityChanged`, in both turn-taking modes:

- Hands-free: a level gate on the microphone raises it. The gate learns the room's own noise, and it stays shut while the character is audible unless echo cancellation is running.
- Push-to-talk: the press raises it directly, before the player has said anything.

The character moves to Attending on it and no further: it cannot reach Listening, commit a turn or send anything. Turn it off per character with **Notice You Locally**.

You can drive your own microphone meter or listening indicator from `LocalPlayerActivityChanged`. Never route a message on it. Use `ConvaiManager.ConversationAvailability` and the service's `PlayerSpeakingStateChanged` for that.

## Use it from code

| Member | What it does |
| --- | --- |
| `ConvaiConversationFlowController.Current` | The current `DialogueStateReading`: `Primary`, `BlendTo`, `BlendWeight`, `TimeInState`. |
| `ConvaiConversationFlowController.Changed` | Raised with the new reading when the state changes. |
| `ConvaiConversationFlowController.PulseReaction(float durationSeconds = 0.6f)` | Plays a Reacting beat for something outside the conversation, such as a door slamming. Calling it again while a beat runs restarts it. |
| `LocalPlayerActivityChanged` | Event with `IsActive`, `Source` (`Microphone` or `PushToTalk`), `Level` and `Timestamp`. Subscribe through `ConvaiManager.ActiveManager.Events.Raw`. |
| `ConvaiManager.AddressedCharacter` | The character the player is addressing. |

```csharp
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Modules.ConversationFlow.Components;
using Convai.Runtime.Components;
using UnityEngine;

public sealed class ListeningIndicator : MonoBehaviour
{
    [SerializeField] private GameObject indicator;
    [SerializeField] private ConvaiConversationFlowController flow;
    private SubscriptionToken _token;

    private void OnEnable() =>
        _token = ConvaiManager.ActiveManager.Events.Raw.Subscribe<LocalPlayerActivityChanged>(
            e => indicator.SetActive(e.IsActive));

    private void OnDisable() => ConvaiManager.ActiveManager?.Events.Raw.Unsubscribe(_token);

    // Call from your own game event, for example a door slamming.
    public void OnDoorSlammed() => flow.PulseReaction(0.6f);
}
```

## Common pitfalls

- The character keeps gesturing after it has finished talking: **Stop When The Voice Stops** is off, or the character has no lip sync and **Voice End Hold** is long. Turn the switch on, add lip sync, or lower the hold.
- The character winds down in the middle of a long pause: on voice alone, a silence longer than **Voice End Hold** reads as the end of the reply. Raise **Voice End Hold**, or add lip sync so pauses are told apart from endings.
- The character looks up at background noise: the local gate heard something it took for speech. Turn off **Notice You Locally** for that character. A false positive only ever moves it to Attending.
- Bystanders do not listen in a multi-character room: only the addressed character takes the player's turn. Their Gaze and Body Language settings decide how bystanders behave.
- `PulseReaction` does nothing: a character that is not in the conversation yet stays Idle and drops the beat.

## Working with an AI coding agent

| Tool | What it does |
| --- | --- |
| `Convai.DiagnoseEmbodiment` | Reports the character's features, including Conversation Flow, and in Play Mode its current state. |
| `Convai.ConfigureEmbodiment` | Adds the features you name, Conversation Flow among them. |

## See also

- [Embodiment](embodiment.md): how the embodiment features fit together.
- [Lip sync](lip-sync.md): the mouth animation that tells Conversation Flow where a reply ends.
- [Gaze](gaze.md): where the character looks in each state.
- [Working with events](working-with-events.md): subscribing to SDK events.
