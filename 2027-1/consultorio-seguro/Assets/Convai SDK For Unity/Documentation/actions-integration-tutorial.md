# Actions integration tutorial

This walkthrough builds one custom action from start to finish: a character that puts a named
item onto a named surface when the player asks. It covers the components to add, authoring the
action and its targets, writing the executor, testing it and extending it. Read
[Actions](actions.md) first for the concept, and look up API details in
[Extending actions](actions-extending.md).

## What you build

The SDK has no built-in place or pick-up behavior, so this action needs an executor of your own:

- Action: `Put`, with an `item` parameter and a `container` parameter introduced by `on`.
- Targets: a `red key` and a `wooden drawer` in the scene.
- Executor: `MyPutOnActionExecutor`, written in [Step 4: Write the executor](#step-4-write-the-executor).

## Step 1: Add components to the character

On the GameObject that holds `ConvaiCharacter`, add:

1. **Add Component** > **Convai** > **Convai Actions** (`ConvaiActionConfigSource`).
2. **Add Component** > **Convai** > **Convai Action Runner** (`ConvaiActionDispatcher`).
3. **Add Component** > **Convai** > **Actions** > **Action Feedback** (`ConvaiActionFeedbackRelay`).
   Without it the character assumes every action succeeded.

```text
Character
  ConvaiCharacter
  ConvaiActionConfigSource
  ConvaiActionDispatcher
  ConvaiActionFeedbackRelay
```

Skip the Action Runner only when your game runs actions itself from
`ConvaiCharacter.OnActionsReceived`; see [Running the actions](actions.md#running-the-actions).

## Step 2: Author the action

1. Select the character and open **Convai** > **Actions Editor**, or click
   **Open Actions Editor** on the Convai Actions Inspector.
2. Click **Add Action** and choose **Custom (Empty)**. For a built-in behavior you would pick it
   from the same list, and the editor would add and bind its component for you.
3. In **Command**, set the name to `Put` and the description to `Put an item onto a container.`
4. Open **Parameters & Timing** and add two parameters of type `Reference`: `item`, then
   `container` with the connector `on`.

The **Command** box previews the template the character reads:

```text
Put {item: reference} on {container: reference} - Put an item onto a container.
```

To give another character the same actions, copy and paste them in the Actions Editor, or export
them to JSON and import them on the other character.

## Step 3: Author targets

Open **Scene Knowledge** and add two Known Objects, each linked to its scene object:

```text
Name: red key
Description: Small red key on the table.
Scene Object: Red Key

Name: wooden drawer
Description: Open wooden drawer near the desk.
Scene Object: Wooden Drawer
```

Keep names stable, simple and unique across objects and characters, and do not change them
mid-session. For objects that spawn or appear after connect, add a Convai Action Target component
or call `character.Actions.RegisterObject(...)` instead; see
[Dynamic action targets](actions-authoring.md#dynamic-action-targets).

## Step 4: Write the executor

Derive from `ConvaiActionExecutorBase` and read each parameter by its authored name:

```csharp
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Actions;
using UnityEngine;

public sealed class MyPutOnActionExecutor : ConvaiActionExecutorBase
{
    [SerializeField] private Vector3 _placementOffset = new(0f, 0.5f, 0f);

    public override Task<ConvaiActionExecutionResult> ExecuteAsync(
        ConvaiActionInvocation invocation,
        CancellationToken cancellationToken)
    {
        GameObject item = invocation.GetReference("item")?.GameObjectReference;
        GameObject container = invocation.GetReference("container")?.GameObjectReference;

        if (item == null)
            return Task.FromResult(ConvaiActionExecutionResult.Failed("Item was not resolved."));

        if (container == null)
            return Task.FromResult(ConvaiActionExecutionResult.Failed("Container was not resolved."));

        item.transform.position = container.transform.position + _placementOffset;
        return Task.FromResult(ConvaiActionExecutionResult.Succeeded());
    }
}
```

It uses resolved references instead of parsing the command's target text, handles a missing
reference explicitly and returns a typed result. Add the component to the character, then select
it in the `Put` action's **Action Behavior** field.

For a fuller, commented example, read `SampleOpenContainerActionExecutor` in
[Sample behaviors](../SamplesShared/Behaviors/README.md). It derives from
`ConvaiTargetedActionExecutor`, acts on the resolved target and reads an optional `angle` parameter.

## Step 5: Validate the setup

Run **Convai** > **Troubleshooter**. It checks for the Convai Actions component and the Action
Runner, unbound actions, targets without a scene object, components a behavior needs on the
character, and configuration findings such as duplicate names and missing descriptions. Most
findings have a one-click **Fix**. Click **Recheck** after changes elsewhere, and fix errors before
Play Mode. The full list is in [Troubleshooter checks](actions-authoring.md#troubleshooter-checks).

## Step 6: Test it without talking

Enter Play Mode, select `Put` in the Actions Editor, fill in `item` and `container` in **Try It**,
and click **Run Now**. The run goes through the same Action Runner path a real command takes and
reports success or failure with a duration and, on failure, the reason. Confirm the key lands on
the drawer before you test by voice.

## Step 7: Ask for it in conversation

Connect as usual through the Convai Manager or Convai Room Manager and say "put the red key on the
wooden drawer". The character sends the action and both targets when it connects, the service
returns `Put` with the target text `red key on wooden drawer`, and the SDK fills the parameters
before your executor runs:

```text
Command.Name: Put
Command.Target: red key on wooden drawer
Command.Parameters["item"].StringValue: red key
Command.Parameters["item"].ResolvedReference.Name: red key
Command.Parameters["container"].StringValue: wooden drawer
Command.Parameters["container"].ResolvedReference.Name: wooden drawer
```

Open **Convai** > **Actions Editor** > **Live** to watch the step run. If nothing happens, follow
[When nothing happens](actions.md#when-nothing-happens).

## Step 8: Make it wait for the work

Actions often wait for navigation, animation, inverse kinematics (IK) or gameplay events. The
Action Runner runs steps in order and starts the next one only when the current executor returns,
so an executor that returns success before the character arrives lets a later pick-up run too
early. Keep the task running until the work is done:

```csharp
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Actions;
using UnityEngine;
using UnityEngine.AI;

public sealed class NavMeshMoveToExecutor : ConvaiActionExecutorBase
{
    [SerializeField] private NavMeshAgent _agent;
    [SerializeField] private float _arrivalDistance = 0.35f;

    public override async Task<ConvaiActionExecutionResult> ExecuteAsync(
        ConvaiActionInvocation invocation,
        CancellationToken cancellationToken)
    {
        if (_agent == null)
            return ConvaiActionExecutionResult.Failed("NavMeshAgent missing.", ConvaiActionFailureReason.PeerMissing);

        Transform target = invocation.ResolvedTarget?.InteractionPoint;
        if (target == null)
            return ConvaiActionExecutionResult.Failed("Target was not resolved.", ConvaiActionFailureReason.TargetMissing);

        _agent.SetDestination(target.position);
        await ConvaiActionAsyncUtility.WaitUntilAsync(
            () => !_agent.pathPending &&
                  _agent.remainingDistance <= Mathf.Max(_arrivalDistance, _agent.stoppingDistance),
            cancellationToken);

        return ConvaiActionExecutionResult.Succeeded();
    }
}
```

The wait advances one frame at a time and throws when the action is canceled or times out, which
the Action Runner reports as `Canceled` or `TimedOut`.

## Step 9: Share state between executors

Picking up and dropping are usually compound actions:

1. Pick up: validate the target, move near it if needed, play the pick-up animation, wait for an
   animation event or a delay, parent the object under the hand or socket, disable its physics
   while held, then return success.
2. Drop: validate the held object, choose a drop pose near the character, unparent the object,
   re-enable its collider and rigidbody, place it on the ground or in front of the character, then
   return success.

When `Pick Up` and `Drop` use different executors, keep the shared state in a small holder
component instead of static fields:

```csharp
using UnityEngine;

public sealed class CharacterHeldObjectState : MonoBehaviour
{
    public GameObject HeldObject { get; private set; }

    public bool HasObject => HeldObject != null;

    public void Hold(GameObject heldObject) => HeldObject = heldObject;

    public GameObject Release()
    {
        GameObject released = HeldObject;
        HeldObject = null;
        return released;
    }
}
```

A drop with nothing held is a harmless no-op: return `Succeeded("Nothing is held.")`, not
`Failed`, so the rest of the batch still runs.

The same split applies to an action that starts something lasting. The built-in Follow The Player
covers following; for your own version, author two actions, `Follow Me` with target requirement
`Character` and `Stop Following` with `None`, each bound to its own executor. Do not match on text
such as "contains follow"; the Action Runner already picks the executor for the exact action name.

## Step 10: Report outcomes and checklist

Action Feedback from Step 1 tells the character what happened, so it can say the drawer is out of
reach instead of assuming success. Set its modes in **Convai** > **Actions Editor** >
**Character Settings**; see [Character Settings mode](actions-authoring.md#character-settings-mode).
To author actions from code instead of the Inspector, see
[Authoring actions from code](actions-extending.md#authoring-actions-from-code).

For each new action:

1. Pick an exact action name.
2. Decide its target requirement.
3. Add or choose its executor.
4. Add the action in the Actions Editor and bind the executor.
5. Add the targets it needs.
6. Run the Troubleshooter.
7. Test it with **Run Now**, with **Live** open.
8. Ask for it in conversation.
9. Confirm the result in `OnStepCompleted` or the Live Timeline.

## See also

- [Actions](actions.md): what actions are, and why one did not run.
- [Extending actions](actions-extending.md): the executor contract and public API.
- [Actions authoring](actions-authoring.md): the Actions Editor, targets and the Troubleshooter.
- [Actions catalog](actions-catalog.md): every built-in action behavior.
- [API entrypoints](api-entrypoints.md): choosing SDK entrypoints.
- [Samples](../SamplesShared/README.md): sample package orientation.
- [Sample behaviors](../SamplesShared/Behaviors/README.md): sample action behaviors.
