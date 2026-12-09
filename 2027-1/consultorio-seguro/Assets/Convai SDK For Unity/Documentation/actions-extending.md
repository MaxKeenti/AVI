# Extending actions

This page shows how to write your own action behavior: the executor contract, the result values
and what each one means, a minimal example, and the public API you call from code. Read it when no
built-in behavior in [Actions catalog](actions-catalog.md) does what you need and
**Raise Unity Event** is not enough, because the action reads parameters, takes time, can be
canceled or must report why it could not run. Author and test the action itself as in
[Actions authoring](actions-authoring.md).

## Quick start

1. Create a script that derives from `ConvaiActionExecutorBase` and overrides `ExecuteAsync`, as in
   [Minimal example](#minimal-example).
2. Add `[ConvaiActionArchetype]` so the behavior appears in the Actions Editor's **Add Action**
   catalog with its action pre-filled.
3. Open **Convai** > **Actions Editor**, pick the character, click **Add Action** and choose your
   behavior. The editor adds the component to the character and binds it.
4. Add any targets the action needs, as in [Actions authoring](actions-authoring.md).
5. Enter Play Mode and click **Run Now** in **Try It**. The step's result and duration appear
   inline and in Live mode.

## Executor contract

An action behavior is a component that implements `IConvaiActionExecutor`:

```csharp
public interface IConvaiActionExecutor
{
    Task<ConvaiActionExecutionResult> ExecuteAsync(
        ConvaiActionInvocation invocation,
        CancellationToken cancellationToken);
}
```

Derive from `ConvaiActionExecutorBase` instead of implementing the interface on a plain
`MonoBehaviour`: it gives your component the Convai Inspector (sections, tooltips and the action
binding status) and the helpers below. `ConvaiTargetedActionExecutor` derives from it and adds
target and peer handling.

Rules:

- Read the target from `invocation.ResolvedTarget` and parameters by name; never parse
  `Command.Target` yourself.
- Keep the task running until the movement, animation or gameplay is done. The Action Runner
  starts the next step only when this one returns.
- Honor `cancellationToken`, so a replaced or timed-out action stops instead of finishing in the
  background. Throwing `OperationCanceledException` is correct: the Action Runner reports it as
  `TimedOut` or `Canceled`, depending on which limit tripped.
- Wait frame by frame with `ConvaiActionAsyncUtility.WaitSecondsAsync`, `WaitUntilAsync` or
  `ConvaiActionFrameClock.TickAsync`, never `Task.Delay`, so waits follow pausing and time scale.
- Return a result with a clear message; see [Result values](#result-values).
- Write one behavior per gameplay responsibility. Do not route several action names through one
  behavior with string matching; give each action its own exact name instead.
- Read `CharacterTransform`, not your own `transform`; see
  [Read the character's transform, not your own](#read-the-characters-transform-not-your-own).

## Result values

`ExecuteAsync` returns a `ConvaiActionExecutionResult` built with one of these factories:

| Factory | Status | What it means and what happens |
| --- | --- | --- |
| `Succeeded(message)` | `Succeeded` | The action did what was asked, or the requested state was already true. The message is diagnostic: it reaches the Console, the Actions Editor and your code, never the character. |
| `Answered(answer, message)` | `Succeeded` | The action found something out, and the answer reaches the character. Whether it is spoken depends on **When It Finishes**. |
| `Failed(message, reason)` | `Failed` | A real failure. Logged as a warning, reported by Action Feedback, and with `StopBatch` the rest of the batch is abandoned. Pass a `ConvaiActionFailureReason`; `Failed(message)` without one records `Custom`, or `None` with no message. |
| `Unhandled(message)` | `Unhandled` | The behavior declines because it cannot serve this invocation, for example no target or no required component. Logged at Debug, never narrated, and counts as not succeeded for the failure policy. |
| `TimedOut(message)` | `TimedOut` | The step ran out of time. The Action Runner returns it for you when a time limit trips. |
| `Canceled()` | `Canceled` | The step was interrupted, replaced or superseded. The Action Runner returns it for you on cancellation. |

Return `Succeeded("Already open.")` for a harmless no-op, such as dropping when nothing is held.
Missing behaviors, invalid targets, exceptions and timeouts stay real failures.

`ConvaiActionFailureReason` lets game code and Action Feedback react to why a step failed:

| Value | Meaning |
| --- | --- |
| `None` | No failure, or the reason was not classified. |
| `TargetMissing` | The action needed a resolved target and had none. |
| `TargetUnreachable` | A target resolved but could not be reached. |
| `PathBlocked` | The path to the target is blocked, for example no valid NavMesh path. |
| `PeerMissing` | A component the behavior needs on the character was not found. |
| `InvalidState` | The behavior or something it depends on could not serve the request. |
| `Timeout` | The step exceeded its time limit. |
| `Interrupted` | The step was canceled, replaced or superseded. |
| `Custom` | Any other failure, described only by the message. |
| `TargetNotActionable` | The target lacks the component this action needs on it. |
| `Busy` | The character is using the same part for something else and could take the request a moment later. |

## Minimal example

This behavior rings a bell the action points at, a number of times the character may choose:

```csharp
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Actions;
using UnityEngine;

[ConvaiActionArchetype("Ring Bell", ActionName = "Ring Bell",
    Description = "Ring the bell the player points out.",
    TargetRequirement = ConvaiActionTargetRequirement.Object,
    Parameters = new[] { "times,Number" })]
public sealed class RingBellActionExecutor : ConvaiActionExecutorBase
{
    [SerializeField, Tooltip("Seconds between rings.")] private float _interval = 0.5f;

    public override async Task<ConvaiActionExecutionResult> ExecuteAsync(
        ConvaiActionInvocation invocation, CancellationToken cancellationToken)
    {
        GameObject bell = invocation.ResolvedTarget?.GameObjectReference;
        if (bell == null || !bell.TryGetComponent(out AudioSource source))
            return ConvaiActionExecutionResult.Failed("No bell to ring.", ConvaiActionFailureReason.TargetNotActionable);

        int times = Mathf.Clamp(Mathf.RoundToInt(invocation.GetNumber("times", 1f)), 1, 5);
        for (int i = 0; i < times; i++)
        {
            source.Play();
            await ConvaiActionAsyncUtility.WaitSecondsAsync(_interval, cancellationToken);
        }

        return ConvaiActionExecutionResult.Succeeded($"Rang {bell.name} {times} times.");
    }
}
```

The `Parameters` entries use the grammar `"name,Type"`, `"name,Type,connector"` or
`"name,Choice,connector,a|b|c"`. [Actions integration tutorial](actions-integration-tutorial.md)
builds a larger behavior step by step, and `SampleOpenContainerActionExecutor` in
[Sample behaviors](../SamplesShared/Behaviors/README.md) is a commented, production-shaped one.

## Parameters and targets

An action's template is what the character reads. A `Put` action with an `item` parameter and a
`container` parameter whose connector is `on` renders as:

```text
Put {item: reference} on {container: reference} - Put an item onto a container.
```

Parameters render in order, a connector comes before its parameter, `Choice` parameters list
their values as `[a|b|c]`, and the description is added only when it is set. When the character
asks to put the red key on the wooden drawer, the invocation carries
`GetString("item") == "red key"` and `GetReference("container").Name == "wooden drawer"`.

- `GetString`, `GetNumber` and `GetBool` read a parameter with a fallback; `TryGetParameter`
  returns the full `ConvaiActionParameterValue`.
- `GetReference(name)` returns the `ConvaiResolvedActionTarget` a `Reference` parameter resolved to.
- Every declared parameter is present, so check `ConvaiActionParameterValue.Presence` before
  acting on an empty value. `Missing` means the character said nothing about it; `Provided` with
  empty text means it named the parameter and left it blank. `DeclaredButNotSent(invocation, name)`
  asks the same question. Decline or ask instead of letting a stored default stand in, or "stop
  following me" can become a character that sets off after the player.
- Move to or aim at `ResolvedTarget.InteractionPoint`, not the target's own transform. It falls
  back to the target's transform when none is set, and every built-in targeted behavior uses it.

```csharp
if (invocation.TryGetParameter("destination", out ConvaiActionParameterValue destination) &&
    destination.Presence == ConvaiActionParameterPresence.Missing)
{
    return ConvaiActionExecutionResult.Failed("No destination was given.");
}
```

`ConvaiActionParameterValue` and `ConvaiActionParameterPresence` are in `Convai.Domain.Types`.

## Answering a question

Some actions perform a visible act: walk, open, hand over. Others find something out: read a
gauge, count a group, measure a distance. For those, the result is what the player asked for, so
return it with `Answered`:

```csharp
// Wrong for a query action: the message reaches the Console, never the character.
return ConvaiActionExecutionResult.Succeeded($"{dial.name} reads {value} kW");

// Right: the sentence is the action's answer, and the character is told.
return ConvaiActionExecutionResult.Answered($"{dial.name} reads {value} kilowatts.");
```

Write the answer as one plain sentence in the third person about the world, not your code:
`"Two of the four crates are still sealed."`, not `"count=2"`. The character may read it aloud.
Returning an answer does not make the character speak; see
[The action ran, and the character said nothing](actions.md#the-action-ran-and-the-character-said-nothing).

## Read the character's transform, not your own

An action behavior can sit on the Convai Character or on a child object that holds its behaviors,
so a behavior must not assume its own GameObject is the character. Use `CharacterTransform` from
`ConvaiActionExecutorBase`:

```csharp
// Wrong: on a behaviors object nudged off the origin, this is not the character.
_home = transform.position;

// Right: the character, wherever this component lives.
_home = CharacterTransform.position;
```

`CharacterTransform` falls back to the component's own transform when there is no Convai Character
above it. Your own `transform` is fine for parenting and hierarchy walks.

For the player, call `ResolvePlayer()`. It finds the transform the player rig actually moves,
which in many first-person controllers is a capsule inside the rig, not the root carrying
`ConvaiPlayer`. Reading the root reports where the player spawned, and nothing logs an error. It is
`virtual`, so override it once for split screen, several rigs or a cutscene camera. Outside a
behavior, `ConvaiPlayerView.ResolveBody()` and `ResolveView(explicitAnchor)` give the same answers.

## Targeted behaviors

`ConvaiTargetedActionExecutor` is the base every built-in module behavior uses. Override
`ExecuteCoreAsync` instead of `ExecuteAsync`:

- With `RequiresTarget` true (the default) and no resolved target, it returns `Unhandled` without
  calling you. Override `MissingTargetResult(invocation)` to fail with `TargetMissing` instead, or
  set `RequiresTarget => false` for actions with no target.
- `TryResolvePeer(ref field, out peer)` finds a component on the character's parents, then
  children, and keeps an Inspector assignment when there is one. `UnhandledMissingPeer<T>()`
  declines with a message logged once per component.
- `GetOverride(invocation, name, defaultValue)` reads a parameter, falling back to your Inspector
  default.
- `ResolveTargetComponent<T>(invocation)` finds a component on the target, its children, then its
  parents. Decline when it returns null.

Group Inspector fields with `[ConvaiInspectorSection("Timing", 1)]` and give every serialized field
a `[Tooltip]`. Fields without a section land in **Settings**.

## Appear in the Add Action catalog

`[ConvaiActionArchetype(displayName, ...)]` pre-fills a complete action when someone picks your
behavior in **Add Action**. It sets `ActionName`, `Description`, `TargetRequirement`, `Parameters`
and `ParameterDescriptions` (one entry per parameter, saying when the character should supply it),
`TimeoutSeconds`, `FailurePolicyOverride`, `AnswerDelivery` and `Family` (the category
**Suggest Categories** proposes). It has no effect on how actions run, and needs no registration.

Two properties feed the Troubleshooter and check opposite sides:

- `RequiredPeerHint`: the component the behavior needs on the character, such as
  `typeof(ConvaiNavMeshLocomotion)`. It answers whether this character can perform the action.
- `RequiredTargetComponent`: the component the behavior needs on the target, such as
  `typeof(ConvaiActionTargetGroup)` for Count Target Group. It answers whether the target can be
  acted on.

## Executors that move the character

A behavior that walks the character gets travel gaze (eyes on the path, glances at the
destination, a settle on arrival) with no gaze code:

| Your behavior | What you get | What you write |
| --- | --- | --- |
| Declares a target and moves the character | Everything | Nothing |
| Declares no target (a follow, a patrol) | Eyes on the path, no glances | One `SetSubject` call |
| Moves the character without `ConvaiNavMeshLocomotion` | Same as above | Nothing, or `ReportTravel` for the arrival settle |

```csharp
ConvaiTravelIntent travel = character.GetComponent<ConvaiTravelIntent>();
travel.SetSubject(player);   // a person: more frequent, warmer glances
// ... later, when the follow stops:
travel.ClearSubject();
```

Do not hold a `GazeAt` on the destination during a walk: it overrides travel gaze and locks the
head on the destination. See [Walking gaze](gaze.md#walking-gaze).

## Performance reactions

With **Lifelike Reactions** on the Action Runner (`EnablePerformanceReactions`, default on), Gaze,
Body Language and Emotion react to every action, including yours. Each module does this on its
own when its controller is enabled, and does nothing when it is absent.

| Reaction point | When | Built-in reaction |
| --- | --- | --- |
| Batch started | Once per batch, after the speech wait, before the first step | Body Language gives a small acknowledgment nod. |
| Target acquired | Each step with a resolved target, using the center of the target's visible volume | Gaze treats it as where the character is going. Holding a glance on it for the step is off by default (**Looks At Action Targets** in the Gaze Profile's **Who It Looks At** section). |
| Step outcome | After each step, with whether it succeeded | Emotion nudges the mood toward a success or failure emotion, then lets it settle. |

## Use it from code

| Member | What it does |
| --- | --- |
| `ConvaiCharacter.OnActionsReceived` | The accepted batch of `ConvaiActionCommand` for this character. |
| `ConvaiManager.Events.OnCharacterActionReceived` | The same batch for every character in the room, for observing. |
| `ConvaiActionDispatcher.OnStepCompleted` | A `ConvaiActionStepReport` after every step: `Invocation`, `Result`, `BatchAborted`, `Message`, and `FailureMessage` and `FailureReason` for steps that did not succeed. |
| `ConvaiActionDispatcher.BatchEnded` | Fires once per batch with `Completed`, `Aborted` or `EndedWithoutReport` (stopped by cancellation or an error). |
| `ConvaiActionDispatcher.OnCancelledByUserSpeech` | The interrupted action's name when **Stop When Player Speaks** cancels a batch. |
| `ConvaiActionDispatcher.EnqueueActions(commands)` | Runs commands you build yourself through the Action Runner. Values you set on a command, such as parameters or the speech wait, are kept. |
| `ConvaiActionConfigSource.SetDefinitions`, `SetObjects`, `SetCharacters`, `SetInitialAttentionObject` | Replace the authored lists from code; see [Authoring actions from code](#authoring-actions-from-code). |
| `ConvaiCharacter.Actions` | Registers targets and turns actions on or off mid-session; see [Runtime registration API](actions-authoring.md#runtime-registration-api). |
| `ConvaiCharacter.ActionConfig`, `ActionDefinitions` | The actions and targets the service has confirmed for this session. |
| `ConvaiCharacter.DynamicContext.SetCurrentAttentionObject`, `ClearCurrentAttentionObject` | Changes what the character attends to; the name must be a known object. |
| `ConvaiActionDefinition.ToActionConfigString()` | The template text the character reads for one action. |
| `ConvaiActionConfigValidator.Validate(source)` | The Troubleshooter's findings as `ConvaiActionConfigDiagnostic` (`Code`, `Severity`, `ActionName`, `Message`). From Editor code, pass the scene's targets with `Validate(source, sceneTargets)`. Compare on `Code`. |

The Action Runner also exposes UnityEvents: `OnBatchStarted`, `OnStepStarted`, `OnStepSucceeded`,
`OnStepFailed`, `OnStepUnhandled`, `OnStepCompleted`, `OnBatchCompleted` and `OnBatchAborted`.

| Type | Fields |
| --- | --- |
| `ConvaiActionCommand` | `Name`, `Target`, `HasTarget`, `Parameters`, `WaitForBotSpeech`, `DelayAfterBotSpeechSeconds` |
| `ConvaiActionInvocation` | `Command`, `Definition`, `ResolvedTarget`, `Character`, `BatchIndex`, `StepIndex`, and the parameter accessors above |
| `ConvaiResolvedActionTarget` | `Kind`, `Name`, `ObjectBinding`, `CharacterBinding`, `GameObjectReference`, `InteractionPoint` |
| `ConvaiActionParameterValue` | `RawValue`, `StringValue`, `NumberValue`, `BoolValue`, `ResolvedReference`, `Type`, `IsConstraintMatch`, `Presence` |
| `ConvaiActionParameterReference` | `Name`, `Kind` (`None`, `Object` or `Character`); resolve it with `GetReference` |
| `ConvaiActionObjectDefinition`, `ConvaiActionCharacterDefinition` | `Name`, `Description` or `Bio`, `GameObjectReference`, `Aliases`, `InteractionPoint`, `Available`. Only the name and description or bio are sent. |
| `ConvaiActionConfig` | `Actions`, `Objects`, `Characters`, `CurrentAttentionObject` |
| `ConvaiActionConfigPatch` | The same four fields; null keeps a field, empty clears it |

### Authoring actions from code

`SetDefinitions`, `SetObjects` and `SetCharacters` on `ConvaiActionConfigSource` copy the list,
treat null as empty, and take effect at the next connect. `SetInitialAttentionObject` works the
same way. Mid-session changes go through `ConvaiCharacter.Actions`, or through
`ConvaiCharacter.DynamicContext.Apply` with a `ConvaiActionConfigPatch`, where for each list null
keeps it, an empty list clears it and a list replaces it. Clearing the actions makes the service
fall back to the names saved on the character; see
[Where actions are configured](actions.md#where-actions-are-configured).

Each `ConvaiActionDefinition` sets `ActionName`, `Description`, `Category`, `Enabled`,
`Parameters`, `TargetRequirement` (`None`, `Object`, `Character` or `Either`), `Executor`,
`TimeoutSeconds`, `FailurePolicyOverride`, `AnswerDelivery`, `WaitForBotSpeech` and
`DelayAfterBotSpeechSeconds`. Only the rendered template is sent. Parameter types are `Auto`,
`Reference`, `String`, `Number`, `Bool` and `Choice`.

### Step outcome logging

The Action Runner writes every step outcome to the `Actions` log category, in the Editor and in
player builds. Failed and timed-out steps log at Warning with the reason; succeeded, declined and
canceled steps log at Debug. Each line names the command, the matched action, the target and
whether the batch continues. Set the category to Debug to see every step, or watch
**Convai** > **Actions Editor** > **Live**.

## Common pitfalls

- The batch stops midway: a step did not succeed and the failure policy is `StopBatch`. Read
  `OnStepCompleted.FailureMessage`, fix that step, and use `ContinueBatch` only when later steps
  are safe after a failure.
- A harmless no-op stops the batch: it returned `Failed`. Return `Succeeded("Already ...")`, or
  `Answered("The door is already open.")` when the player should hear it.
- The behavior never appears in **Add Action**: it has no `[ConvaiActionArchetype]`, or its
  script does not compile. Add the attribute, or bind it with **Custom (Empty)**.
- The action reports success before the character arrives: the task returned before the work
  finished. Await the movement, so later steps do not run early.
- A timeout never fires while the game is paused: time limits count game time and stop at
  `Time.timeScale` 0. The speech wait counts real time.
- The character goes to the wrong place from a behaviors child object: the behavior read its own
  `transform`. Use `CharacterTransform`.
- The character found the answer and said nothing: it returned `Succeeded`. Return `Answered`.

## See also

- [Actions](actions.md): what actions are, and why one did not run.
- [Actions catalog](actions-catalog.md): every built-in action behavior and its parameters.
- [Actions authoring](actions-authoring.md): the Actions Editor, targets and the Troubleshooter.
- [Actions integration tutorial](actions-integration-tutorial.md): a custom action from start to finish.
- [Sample behaviors](../SamplesShared/Behaviors/README.md): sample action behaviors.
