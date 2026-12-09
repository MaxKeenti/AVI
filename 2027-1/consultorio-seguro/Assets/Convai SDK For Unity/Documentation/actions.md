# Actions

Actions let a Convai character do things in your scene when the conversation calls for it: look
at something, shift its mood, play a gesture, walk somewhere, or run any gameplay code you write.
You author each action in Unity, the Convai service decides when the character uses one, and a
component on the character performs it. Read this page to get a first action working and to find
out why an action did not run.

## Quick start

This path gets one action working end to end: a character that looks at a chair when asked. It
assumes the character can already hold a conversation; if it cannot, finish [Setup](setup.md)
first. Every step happens in Unity. If the character's actions are switched off in the Convai
playground, the service ignores them; see [Where actions are configured](#where-actions-are-configured).

1. Confirm the API key in **Edit** > **Project Settings** > **Convai SDK** and **Character ID** on
   the character's Convai Character component.
2. Add the action components to the GameObject that holds `ConvaiCharacter`:
   - **Add Component** > **Convai** > **Convai Actions** (`ConvaiActionConfigSource`), which holds
     the character's actions.
   - **Add Component** > **Convai** > **Convai Action Runner** (`ConvaiActionDispatcher`), which
     runs them.
   - `ConvaiGazeController` from the Gaze module, which the Look At Target behavior needs. Without
     the Gaze module, use **Set Mood** (needs the Emotion module's `ConvaiEmotionController`) or
     **Wait** (needs no module) instead.
3. Select the chair, add **Add Component** > **Convai** > **Actions** > **Convai Action Target**,
   leave **Kind** as **Object**, and set **Name** to `chair`. The character matches what the
   player says against this name.
4. Open **Convai** > **Actions Editor**, pick the character in the toolbar, click **Add Action**
   and choose **Look At Target**. This creates a `Look At` action, adds
   `ConvaiLookAtActionExecutor` to the character if it is missing, and binds the two.
5. Open the action's **Try It** box. In Edit Mode it is a **Preview**: type `chair` and confirm it
   resolves to your target. In Play Mode it becomes **Test Run**: pick `chair` from **Target** and
   click **Run Now**. The character turns toward the chair without calling the service.
6. Enter Play Mode, start a conversation and say "look at the chair". The service returns the
   `Look At` action with the target `chair`, Unity resolves the target, and the Action Runner runs
   the behavior.
7. If nothing happens, open **Convai** > **Troubleshooter** and pick the character (it is
   selected for you when it is the only one). Most findings carry a one-click **Fix**, and
   **Fix All** applies every mechanical fix at once. Click **Recheck** after a change; the window
   does not poll.

## Components and menus

| Name | Public type | Where to find it | What it does |
| --- | --- | --- | --- |
| Convai Actions | `ConvaiActionConfigSource` | **Add Component** > **Convai** > **Convai Actions** | Holds the character's actions, Known Objects, Known Characters and initial attention. |
| Convai Action Runner | `ConvaiActionDispatcher` | **Add Component** > **Convai** > **Convai Action Runner** | Resolves each command's target and runs the bound action behavior, one step at a time. |
| Action Feedback | `ConvaiActionFeedbackRelay` | **Add Component** > **Convai** > **Actions** > **Action Feedback** | Tells the character what happened after a batch runs. Without it the character assumes every action succeeded. |
| Convai Action Target | `ConvaiActionTarget` | **Add Component** > **Convai** > **Actions** > **Convai Action Target** | Makes a GameObject something a character can act on while the component is enabled. |
| Convai Action Target Group | `ConvaiActionTargetGroup` | **Add Component** > **Convai** > **Actions** > **Convai Action Target Group** | Lets a character address several targets as one, such as "the paintings". |
| Action behaviors | For example `ConvaiLookAtActionExecutor` | **Add Component** > **Convai** > **Actions** > ..., or the Actions Editor's **Add Action** | Perform one action each. [Actions catalog](actions-catalog.md) lists the built-in ones. |
| Actions Editor | None | **Convai** > **Actions Editor** | Authors actions, Scene Knowledge and Action Runner settings, and shows runs live in Play Mode. |
| Troubleshooter | None | **Convai** > **Troubleshooter** | Checks a character's action setup and offers one-click fixes. |

## Runtime flow

1. The Convai Actions component holds the actions and targets, authored in the Actions Editor or
   set from code, and the character sends them when it connects.
2. During the conversation the service returns a batch of commands. Each names one action and,
   optionally, a target.
3. The SDK matches each command against the character's own actions and scene targets, drops any
   it cannot run (each drop is explained in the `Actions` log category), and publishes the
   accepted batch through `ConvaiCharacter.OnActionsReceived` and
   `ConvaiManager.Events.OnCharacterActionReceived`.
4. If the character has an Action Runner, it runs each step in order and reports every outcome
   through `ConvaiActionDispatcher.OnStepCompleted`.

## Action behavior packs

The built-in action behaviors come in six packs, all in the Actions Editor's **Add Action**
catalog: Flow and Utility and Observation (no module needed), Attention (Gaze), Expression
(Emotion and Body Language), and Gesture and Movement (Body Animation). Gesture and Movement play
clips from the character's Animation Set, and Walk To Target needs a NavMesh, so a character needs
that content before they do anything. [Actions catalog](actions-catalog.md) lists every behavior,
what it needs and how it fails. For gameplay no built-in behavior covers, see
[Extending actions](actions-extending.md).

## Where actions are configured

Author a character's actions, objects and characters in its Convai Actions component
(`ConvaiActionConfigSource`). Unity sends them when the character connects, and the Convai service
uses that list in place of any action names saved on the character in Convai. Targets you add or
change during a conversation reach the service too; see
[Mid-session sync with the Convai service](actions-authoring.md#mid-session-sync-with-the-convai-service).

A character that sends no actions falls back to the action names saved on it in Convai, if it has
any. That happens when the character has no Convai Actions component, when none of its actions has a
bound behavior, when every action has **Offer This Action** turned off, or when a runtime patch clears
its action list. Saved names come without objects, characters or attention targets. Unity still runs
a command only when it matches one of the character's own actions with a bound behavior, so a saved
name with no matching action in Unity is dropped and explained in the `Actions` log category.

In the Convai playground, the **Agentic Actions** tab has a switch that turns actions on for the
character. If it is saved as off, the service ignores the actions Unity sends. Any actions contract
text saved on that tab is added to the character's prompt while actions are on.

## Running the actions

Deciding to act and acting are separate. Step 3 of [Runtime flow](#runtime-flow) happens whether
or not anything is listening, unless the batch's reply was already cut short (interrupted or
aborted); then the batch is dropped instead of published. Step 4 is your choice, and there are two
supported ways to run actions:

| Path | How | Use it when |
| --- | --- | --- |
| `ConvaiActionDispatcher` | Add the Action Runner to the character. It resolves targets, runs the bound behaviors in order, applies timeouts, cancellation and failure policies, and reports every outcome. | Almost always. The Actions Editor's Live mode and Test Run need it. |
| `ConvaiCharacter.OnActionsReceived` | Subscribe from your own script. You receive the accepted `IReadOnlyList<ConvaiActionCommand>` for that one character and do the work yourself. | Your game already owns scheduling, authority or behavior-tree routing, or you layer extra logic over the Action Runner. |

Both see the same batch, so an Action Runner and your own subscription can both run.
`ConvaiManager.Events.OnCharacterActionReceived` shows that batch for every character in the room
as `CharacterActionReceived` (character ID, commands and the reply's `TurnId`). Use it to observe
actions, for logging or analytics, and run them through one of the two paths above.
`CharacterActionReceived.TurnId` matches the reply's `CharacterTurnCompleted`, so code that queues
actions itself can cancel a reply's batch when that reply ends cut short (`WasCutShort`).

### When there is no Action Runner

The setup checks warn when a character with actions has no Convai Action Runner. It is the most
common silent failure: actions authored, offered, chosen by the service, and then dropped because
nothing ran them. If you run the commands from `ConvaiCharacter.OnActionsReceived` instead, ignore
the warning.

If a batch arrives and nothing is subscribed to `OnActionsReceived` or the room-wide
`OnCharacterActionReceived`, the character logs one warning naming the remedies:
`Received N action command(s) but nothing is set up to run them`. That is the definitive check,
since a subscription only exists at run time. To fix it:

- Open **Convai** > **Actions Editor** > **Character Settings**. If the Action Runner is missing,
  the page offers **Add Action Runner**.
- Run **Convai** > **Troubleshooter** and pick the character. It checks for a missing Convai
  Actions component or Action Runner and for an action with no bound behavior, each with a
  one-click fix where one is safe.
- Confirm the action is offered: **Offer This Action** is on, and code has not turned it off with
  `SetActionAvailable`.

## When nothing happens

A character that talks normally and then does not act is hard to diagnose, because the command is
discarded before it reaches an action behavior: there is no behavior to fail, no step to show and
nothing to catch in a breakpoint. Every place that can discard a command explains why. Look in
this order.

### Check the Console

The Console shows one line per distinct fault under the `Actions` log category, naming the action,
what it asked for, why that failed and what to do. The three you meet most often:

| What you see | What it means |
| --- | --- |
| `asked for 'X', which matches nothing this character offers` | A naming mismatch. Add `X` as an alias on the intended Convai Action Target, or rename the target. |
| `this character has no action by that name` / `has no Action Behavior bound to it` | The character was told about an action Unity cannot run. Bind a behavior, or stop offering it. |
| `it needs something to act on and the Convai Character named nothing` | The action requires a target and none was sent. Fix the action's description, not the target list; the description is what the character reads when deciding. |

A fourth line matters as much: `The Convai Character replied without choosing an action.` Nothing
was dropped. The character never chose an action, so nothing in Unity is at fault and the
description is where to look.

To change how much the category logs, open **Edit** > **Project Settings** > **Convai SDK** >
**Diagnostics** and add an override for `Actions` under **Category Overrides**. Nothing is
formatted while it is turned off.

### Check Live mode in the Actions Editor

The Actions Editor's Live mode lists the same explanations under **Commands That Never Ran**, in
order, during Play Mode. Opening the window is enough; it collects them regardless of Console
verbosity.

A dropped target reads as one of three faults, because they have three opposite fixes: a name that
matches nothing (add an alias), a name that matches the wrong sort of thing (the character has
something by that name, but it is an object and the action needs a person), and a name that
matches an entry with nothing built behind it (link a GameObject, or tick **Text Only** if that is
deliberate).

### Turn on dropped command feedback

Turn on **Dropped Command Feedback** on Action Feedback if you want the character itself to
acknowledge a dropped command. It is off by default, and worth leaving off in a shipped build: a
character that announces every dropped command makes players hear apologies for a fault only you
can fix. Turn it on when silence is the worse failure; **Silent Context** lets the character learn
the thing did not happen without anybody hearing about it.

## The action ran, and the character said nothing

The character says "let me check", the action runs, the Console shows what it found, and nothing
is said out loud. This is the shipped default working as intended: a character that announces
"done" after every step is worse than one that acts quietly. It is wrong only for an action whose
result is the thing the player asked for. Two things must be true for the character to answer:

1. The action behavior returns an answer. `Succeeded("the valve reads 40")` reaches the Console
   and nowhere else. Return `ConvaiActionExecutionResult.Answered("The valve reads 40 percent.")`
   instead; see [Answering a question](actions-extending.md#answering-a-question).
2. The action is set to say it. In the Actions Editor, under the action's description, set
   **When It Finishes**:

| Setting | What the character does |
| --- | --- |
| **Use Character Setting** (default) | Whatever its Action Feedback is set to, usually quiet |
| **Remember Only** | Keeps what it found without saying it out loud |
| **Mention If Relevant** | Decides for itself whether to bring it up |
| **Tell The Player** | Says what the action found |

Set the actions that answer questions to **Tell The Player** and leave the rest alone. The line
under the dropdown says what happens, resolved against that character's own setting. An answer set
to **Remember Only** is kept, so the character can bring it up later. Timing never loses an answer
either: if the character is mid-sentence when the action finishes, the answer waits and is spoken
afterward, and the spoken-feedback cooldown never applies to it.

## Current limits

- Each command from the service names one action and at most one target, as text. Unity turns the
  target text into typed parameters locally, so an action with several parameters still receives
  them through that one target.
- Targets registered at run time reach the service mid-session, but each of the action, object and
  character lists must fit in 12 KiB on its own. See
  [Mid-session sync with the Convai service](actions-authoring.md#mid-session-sync-with-the-convai-service).

## See also

- [Actions authoring](actions-authoring.md): the Actions Editor, Scene Knowledge, targets and the Troubleshooter.
- [Actions catalog](actions-catalog.md): every built-in action behavior.
- [Extending actions](actions-extending.md): write your own action behavior.
- [Actions integration tutorial](actions-integration-tutorial.md): a custom action from start to finish.
- [API entrypoints](api-entrypoints.md): choosing SDK entrypoints.
- [Working with events](working-with-events.md): event surfaces.
