# Sample behaviors

This folder contains small, copy-and-paste scripts that show how to react to Convai events (speech, transcripts, “ready”), plus one minimal action-executor teaching example.

If you are integrating the SDK, start with [Setup](../../Documentation/setup.md).

## Who should read this

- Designers and producers who want to understand what can be driven by AI dialogue (animations, triggers, UI)
- Engineers who want to add “game rules” without forking the SDK, or who want to write their own action executor

If you want the broader event-system map first, read [Working with events](../../Documentation/working-with-events.md).

## Why behaviors exist

Convai scenes usually need small bits of glue code:

- “When the character starts speaking, play an animation”
- “When the character says a keyword, trigger a quest/shop UI”
- “When the Convai service says the character is ready, kick off a scripted moment”

Pick the surface that fits:

- `ConvaiCharacter` C# events (`OnCharacterReady`, `OnSpokenLine`, `OnSpeechStarted`, `OnSpeechStopped`, `OnTurnCompleted`) for per-character gameplay code
- `ConvaiCharacterEventRelay` for no-code UnityEvent wiring of the same events
- `ConvaiManager.Events` for typed room/session reactions
- `ConvaiManager.Transcripts.Subscribe` for transcript state/history
- `ConvaiManager.Transcripts.SubscribeCaptions` for live subtitles
- `ConvaiActionDispatcher` + `IConvaiActionExecutor` when gameplay should follow action batches from the Convai service instead of transcript heuristics

## Use character behaviors

1. Add a `MonoBehaviour` to the same GameObject as the Convai Character component.
2. In `OnEnable`, subscribe to the `ConvaiCharacter` events you need; unsubscribe in `OnDisable`.

## What is included

### Character behaviors

- `ConvaiApproachOnConversation`
  - When the character is ready to converse, walks up to the player and turns to face them, using `ConvaiNavMeshLocomotion` and `ConvaiBodyAnimationController`.

### Action executors in the SDK

Production-quality action executors ship in the SDK itself and need no sample import:

- Core, the verbs that need no module:
  `ConvaiUnityEventActionExecutor`, `ConvaiWaitActionExecutor`, `ConvaiSequenceActionExecutor`,
  `ConvaiSetActiveActionExecutor`, `ConvaiAnimatorStateActionExecutor`,
  `ConvaiPlaySoundActionExecutor`, `ConvaiCountTargetGroupActionExecutor`,
  `ConvaiMeasureDistanceActionExecutor`, plus the two bases every targeted verb builds on
  (`ConvaiTargetedActionExecutor`, `ConvaiCharacterActionExecutor`).
- Body Animation module: `ConvaiPlayGestureActionExecutor`,
  `ConvaiPointAtActionExecutor`, `ConvaiWalkToActionExecutor`,
  `ConvaiLeadPlayerActionExecutor`, `ConvaiTurnToFaceActionExecutor`,
  `ConvaiFollowPlayerActionExecutor`, `ConvaiReturnToStartActionExecutor`.
- Gaze module: `ConvaiLookAtActionExecutor`,
  `ConvaiWatchPlayerActionExecutor`, `ConvaiScanEnvironmentActionExecutor`.
- Emotion module: `ConvaiSetMoodActionExecutor`,
  `ConvaiReactActionExecutor`.
- Body Language module: `ConvaiHeadResponseActionExecutor`.

Pick any of these from the **Add Action** catalog in the Actions Editor (**Convai** > **Actions Editor**),
with no code and no sample import.

### Writing your own executor

This folder contains one worked example, heavily commented, that shows the authoring shape without
gameplay complexity in the way:

- `SampleOpenContainerActionExecutor`: a targeted executor built on `ConvaiTargetedActionExecutor`,
  the SDK's base class for actions that resolve a scene target before acting. It derives from
  `ConvaiActionExecutorBase`.

For the shared skeleton behind every shipped targeted executor (peer resolution, missing-target/
missing-peer handling, invocation parameter overrides), read `ConvaiTargetedActionExecutor` and
its subclasses listed above. Those are production-quality references.

Recommended setup for action-driven scenes:

1. Add `ConvaiActionConfigSource` to the same GameObject as `ConvaiCharacter`.
2. Add one or more `ConvaiActionDefinition` entries (or use the Actions Editor's **Add Action**
   catalog): set `ActionName` (the name of the action the character decides to perform), `TargetRequirement`, and bind the `Executor` field to the
   component that should run.
3. Fill **Known Objects** and **Known Characters**, and optionally **Looking At First**, the initial attention object.
4. Click **Validate** in the Inspector to catch missing executors, duplicate names,
   target-reference issues, and weak metadata.
5. Add `ConvaiActionDispatcher`. The dispatcher resolves action definitions and calls bound
   executors automatically.
6. While testing, open **Convai** > **Actions Editor** > **Live**, or set the `Actions` log category to
   Debug to see every step outcome the dispatcher logs, failure reasons included.

Carry verbs (pick up, place, give, drop) are not shipped executors. Write them against
`ConvaiTargetedActionExecutor` the way `SampleOpenContainerActionExecutor` in this folder does.

For the action concept, read [Actions](../../Documentation/actions.md). For the complete API reference, read [Extending actions](../../Documentation/actions-extending.md). For the step-by-step tutorial, read [Actions integration tutorial](../../Documentation/actions-integration-tutorial.md).

### Player-side runtime setup

Scene-level conversation setup is on `ConvaiRoomManager`.

- Set **How The Player Talks** to **Hands Free** for the default smart-turn path.
- Set **How The Player Talks** to **Push To Talk** to enable the built-in scene keybind flow.

The supported runtime implementation for push-to-talk is `ConvaiPushToTalkController`, which the manager provisions and drives automatically from the room-manager configuration.

If you are building a custom runtime flow, the lower-level control surfaces are:

- `ConvaiManager.SetConversationInputModeAsync` to switch between hands-free and push-to-talk
- `ConvaiPushToTalkController.Press()` and `Release()` (or `SetPressed(bool)`) to drive push-to-talk from your own input
- local mic mute controls via `ConvaiManager.Audio.ToggleMicMuted()`

To react to session or player speech state, subscribe to `ConvaiManager.Events` (`OnSessionStateChanged`, `OnPlayerSpeakingStateChanged`) or `ConvaiPushToTalkController.StateChanged`.

## Common pitfalls

- Behaviors must live on the same GameObject as `ConvaiCharacter`.
- Unsubscribe in `OnDisable` so a disabled or destroyed behavior stops reacting.
- Many rules should only run on final transcripts (interim results can change).

## See also

- [Setup](../../Documentation/setup.md): where to add components
- [Source reference](../../Documentation/source-reference.md): a map from each feature to its scripts
- [Working with events](../../Documentation/working-with-events.md): character events and `ConvaiCharacterEventRelay`
- [Actions](../../Documentation/actions.md): the production action executors
