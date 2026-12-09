# Actions catalog

Every built-in action behavior, grouped into packs below for reading. All of them ship in the
package, with no sample to import, and all carry `[ConvaiActionArchetype]`, so you add one by picking
it from the Actions Editor window's **Add Action** catalog. The most useful beginner actions
come first in a curated **Recommended** section. The remaining built-ins are alphabetical, and
sample and project/package actions stay in their own submenus, apart from the SDK list.
No code is required (see
[Actions authoring](actions-authoring.md)).

Column meanings:

- Target: whether this behavior can do anything without something to act on. Required means
  the verb is meaningless without one (you cannot walk to nowhere); optional means it works both
  ways; never means it ignores one entirely. This column differs from the action's
  `TargetRequirement`; see [Whether an action takes a target is something you author](#whether-an-action-takes-a-target-is-something-you-author).
- Needs: the component the behavior works through on the character. "nothing" means it needs
  only the base Actions components, and so works on any character in any project.

## Whether an action takes a target is something you author

`TargetRequirement` lives on the **action**, not on the behavior. It is what tells the Convai service
whether to name something when it asks the character to act, and you choose it when you author the
action. The same behavior can be authored both ways:

- "Play a chime": **Play Sound** with `TargetRequirement = None` and an Audio Source assigned on
  the behavior. The service never names anything; the sound plays.
- "Play a sound from the machine": the same **Play Sound** behavior with
  `TargetRequirement = Object`. Now the service names which machine, and the sound comes from there.

The same is true of gestures: "wave" needs no target, "wave at the customer" does.

Some verbs cannot be authored target-less: walking, pointing, looking and turning all need
somewhere to go. Author one of those with
`TargetRequirement = None` and it declines at runtime and tells you exactly that, because the
alternative is a character that silently does nothing.

The Target column below says which is which. When it says optional, the choice is yours; when
it says required, the action must be authored to carry one.

## What is not in this catalog, and why

A behavior ships built-in only when it needs nothing but Unity's own components or a Convai module,
and only when most projects would want it. "Open the door", "turn on the lamp", "hand over the key"
fail the first test: they need a component only your project can define, and a built-in version
would have to guess what opening means. Those are wired with **Raise Unity Event**, or with an
action behavior of your own. [Extending actions](actions-extending.md) walks through writing
one, and `SampleOpenContainerActionExecutor` in [Sample behaviors](../SamplesShared/Behaviors/README.md) is a worked example.

## Looking at the target of an action

A character that walks to a crate without ever looking at it reads as a machine. You do not set
that up per behavior: when a step starts with a resolved target, the Action Runner tells the
character's other systems what it is about to act on, and each reacts in its own way: gaze turns
toward it, Body Language may acknowledge, Emotion may color the moment. It is on by default
(**Lifelike Reactions** on `ConvaiActionDispatcher`) and applies to every targeted action,
including behaviors you write yourself.

Turn it off when you want to direct every glance by hand.

## Flow and Utility pack

The module-free pack: works on any character in any project. Its behaviors are in the `Convai.Runtime` assembly.

| Behavior | Class | Target | Needs | What it does, and how it can fail |
|---|---|---|---|---|
| **Raise Unity Event** | `ConvaiUnityEventActionExecutor` | never | nothing | Runs whatever you connect to its event, then succeeds. Never fails: an event with nothing wired still succeeds; the Actions Editor flags it at authoring time instead. |
| **Wait** | `ConvaiWaitActionExecutor` | never | nothing | Pauses. Both the authored duration and anything the character asks for are clamped by **Max (s)**, the longest allowed wait, so one bad number cannot stall the scene. |
| **Run In Order** | `ConvaiSequenceActionExecutor` | passed through | nothing | Runs several behaviors as one action, each receiving the same target and parameters. Stops at the first step that does not succeed and reports that step's position and its own failure reason. An entry that is empty, not an Action Behavior, or is this same behavior returns `Failed` with `InvalidState`. |
| **Show Or Hide Object** | `ConvaiSetActiveActionExecutor` | required | nothing | Turns the target on or off. Returns `Succeeded` (`Already showing.`) when the target is already in the requested state, and `Unhandled` with no target. |
| **Play Animator State** | `ConvaiAnimatorStateActionExecutor` | never | `Animator` | For characters that animate with their own Animator Controller instead of the Body Animation module. Sets a Trigger mapped from the action name, and can wait for the state to finish. An unmapped name returns `Unhandled`; on a character that does have Body Animation, the decline says so and names Play Gesture instead. |
| **Play Sound** | `ConvaiPlaySoundActionExecutor` | optional | nothing | Plays through an Audio Source on the target, or one you assign. Never uses the character's own speech Audio Source, because borrowing it would cut the character off mid-sentence, so with neither available it declines and says what to assign. With no clip it returns `Failed` with `InvalidState`. |

Run In Order is what turns single verbs into a performance: point at the door, Wait a beat, then
walk to it. Wait alone is rarely useful; inside a sequence it is the timing.

## Attention pack

These behaviors are in the `Convai.Modules.Gaze` assembly.

| Behavior | Class | Target | Needs | What it does, and how it can fail |
|---|---|---|---|---|
| **Look At Target** | `ConvaiLookAtActionExecutor` | required | `ConvaiGazeController` | Eyes lead, head follows, body turns when the target is somewhere the head cannot reach. The ready-made action needs only its target; look style and hold time stay in the behavior's Inspector. Succeeds as soon as the gaze arrives, not when the hold ends; otherwise everything the character does next would queue behind it. |
| **Watch The Player** | `ConvaiWatchPlayerActionExecutor` | never (the player is implied) | `ConvaiGazeController` | Holds eye contact until told to stop. Never changes the character's **Eye Contact Style** setting: a held request is scoped and undone by letting go. With no player in the scene it returns `Failed` with `TargetMissing`. |
| **Scan Environment** | `ConvaiScanEnvironmentActionExecutor` | never | `ConvaiGazeController` | Inspects distinct points across an authored arc, preferring gaze targets (`ConvaiGazeTarget`) and gaze-enabled World Objects within **Search Radius**, and falling back to evenly spaced world points. Raw scene colliders count only when **Include Colliders** is on. Held gaze is released on completion, cancellation, disable, or destruction. |

## Expression pack

These behaviors are in the `Convai.Modules.Emotion` and `Convai.Modules.BodyLanguage` assemblies.

| Behavior | Class | Target | Needs | What it does, and how it can fail |
|---|---|---|---|---|
| **Set Mood** | `ConvaiSetMoodActionExecutor` | never | `ConvaiEmotionController` | The lasting one: eases into a new mood and stays there. A mood the character does not have returns `Failed`, listing the ones it does, because the emotion system would otherwise treat it as neutral and do nothing while every log said success. |
| **React** | `ConvaiReactActionExecutor` | never | `ConvaiEmotionController` | The passing one: shows a beat on top of the current emotion, holds it, settles back. Emotions from the service keep arriving underneath, and a beat canceled mid-hold decays right away. |
| **Nod Or Shake Head** | `ConvaiHeadResponseActionExecutor` | never | `ConvaiBodyLanguageController` | Answers with the head: `yes` nods, `no` shakes, `maybe` tilts. Layered over whatever the body is already doing. Stays open until the gesture finishes, so a sequence can nod, then speak. |

Use React for a momentary reaction. Using Set Mood for one leaves the character stuck in that mood
for the rest of the conversation.

## Gesture pack

These behaviors are in the `Convai.Modules.BodyAnimation` assembly. They are content-driven: they play clips from the character's Animation Set, so a character without that
content cannot perform them, and each says so instead of failing quietly.

| Behavior | Class | Target | Needs | What it does, and how it can fail |
|---|---|---|---|---|
| **Play Gesture** | `ConvaiPlayGestureActionExecutor` | never | `ConvaiBodyAnimationController` | Plays the gesture named by its `gesture` parameter, blending over the current posture. The parameter is a free name because each character's Animation Set can differ. A custom one-action-per-gesture setup ("Wave", "Bow") may omit the parameter and use the action name instead. An unknown name returns `Unhandled`, with the set's real gesture names logged once at Detail tracing. |
| **Point At Target** | `ConvaiPointAtActionExecutor` | required | `ConvaiBodyAnimationController` | Points with whichever arm suits where the target is, at its interaction point when it declares one. With no pointing clips it returns `Unhandled`. **Hold (s)** is the pause at full extension, not the length of the gesture: the arm's rise and fall are the animation's own and take about 2.5 s each with the shipped clips. **Gesture Speed** shortens both; **Release** set to **Blend** drops the fall entirely, which is how you get a point of about 1 s. |

## Movement pack

These behaviors are in the `Convai.Modules.BodyAnimation` assembly.

| Behavior | Class | Target | Needs | What it does, and how it can fail |
|---|---|---|---|---|
| **Walk To Target** | `ConvaiWalkToActionExecutor` | required | `ConvaiNavMeshLocomotion` | Paths around obstacles and stops a step short rather than standing inside the object. With no path it returns `Failed` with `PathBlocked`, naming the destination. The cause is almost always an unbaked floor or a target off the mesh. |
| **Lead Player To Target** | `ConvaiLeadPlayerActionExecutor` | required | `ConvaiNavMeshLocomotion` | Walks ahead to a destination, stops when the player falls behind, and resumes when they catch up. A maximum wait prevents it from blocking the action queue forever. |
| **Turn To Face Target** | `ConvaiTurnToFaceActionExecutor` | required | `ConvaiBodyAnimationController` | Turns on the spot. Needs no NavMesh, so it works in scenes with no pathfinding at all. **Turn Style** chooses between stepping the feet around and rotating smoothly (see [Stepping turns versus smooth rotation](#stepping-turns-versus-smooth-rotation)). |
| **Follow The Player** | `ConvaiFollowPlayerActionExecutor` | never (the player is implied) | `ConvaiNavMeshLocomotion` | Keeps a comfortable distance, closing the gap when the player walks off and standing still when they stop. The one behavior whose effect outlives its action; see [Follow The Player and actions that do not end](#follow-the-player-and-actions-that-do-not-end). |
| **Return To Start** | `ConvaiReturnToStartActionExecutor` | never | `ConvaiNavMeshLocomotion` | Walks back to where the character started, optionally restoring its original facing with its own **Turn Style** (see [Stepping turns versus smooth rotation](#stepping-turns-versus-smooth-rotation)). It undoes everything above, so the scene can be played again. |

## Stepping turns versus smooth rotation

A character that turns by playing its turn animation reads as grounded and cinematic; one that
rotates directly reads as responsive, never fights a locomotion animation, and needs no clips at
all.

- The **Body Turn Style** setting on `ConvaiGazeController` covers every turn the gaze system asks for, which
  includes the body turn behind **Look At Target**. Character-level, so all attention behaviors agree.
- **Turn Style** on `ConvaiTurnToFaceActionExecutor` covers the action that is a turn, with its own
  duration.
- **Turn Style** (default **Smooth Rotation**) on `ConvaiReturnToStartActionExecutor` covers the turn back
  to the original facing after the walk home. A stepping turn that cannot be made, or lands
  short, is finished smoothly.

Both actions turn through `ConvaiBodyAnimationController.FaceTowardsAsync`, which holds the NavMesh
Agent still and suspends path-follow rotation for either style, so walking never fights the turn.

## Follow The Player and actions that do not end

Following has no natural end, so the action reports success as soon as the character is
following, and the following continues afterward. Later actions do not queue behind it.

Because the effect outlives the action, it is ended explicitly: send the action again with `stop`,
or disable the character. It never leaks, because the follow ends when the component does.

A following character can still be sent somewhere else. Outliving its action means following is
still re-aiming while later actions arrive, so it stands down for the duration of any move it did
not order (Walk To Target, Return To Start, or anything else driving the same
`ConvaiNavMeshLocomotion`) and falls back in beside the player when that move ends, whether it
arrived or was interrupted. The errand does not cancel the follow: "fetch that for me" interrupts
"come with me" without withdrawing it. Only `stop` ends it.

## Observation pack

These behaviors are in the `Convai.Runtime` assembly.

| Behavior | Class | Target | Needs | What it does, and how it can fail |
|---|---|---|---|---|
| **Count Target Group** | `ConvaiCountTargetGroupActionExecutor` | required | `ConvaiActionTargetGroup` on the target | Counts enabled members and returns a character-readable answer. An empty or incorrectly configured group declines instead of reporting a misleading zero. |
| **Measure Distance** | `ConvaiMeasureDistanceActionExecutor` | optional (the `target` parameter or the command's target) | nothing | Measures ground-plane distance to the `target` parameter or the command's target, or to the player when neither names anything, and returns a natural description with an optional meter value. A name that does not resolve fails instead of measuring the player. |

## Parameters that override Inspector defaults

These behaviors read an optional parameter that overrides one Inspector default for a single call.
Most actions need none of them: the ready-made actions keep technical tuning such as arrive
distance, hold time and scan duration in the Inspector, and expose only what the character must
choose to follow the player's intent. Add one of these parameters to an action's template only when
that choice belongs in conversation; leave it out to keep the Inspector default.

| Behavior | Inspector field | Override parameter | Type |
| --- | --- | --- | --- |
| `ConvaiPlayGestureActionExecutor` (Body Animation) | **Default Gesture** | `gesture` | choice |
| `ConvaiPlayGestureActionExecutor` (Body Animation) | **Hold (s)** | `duration` | number |
| `ConvaiPointAtActionExecutor` (Body Animation) | **Hold (s)** | `duration` | number |
| `ConvaiWalkToActionExecutor` (Body Animation) | **Arrive Distance** | `arriveDistance` | number |
| `ConvaiFollowPlayerActionExecutor` (Body Animation) | **Mode** | `mode` | choice (`follow`, `stop`) |
| `ConvaiLeadPlayerActionExecutor` (Body Animation) | **Arrive Distance** | `arriveDistance` | number |
| `ConvaiLookAtActionExecutor` (Gaze) | **Mode** | `mode` | choice (`glance`, `sustained`) |
| `ConvaiLookAtActionExecutor` (Gaze) | **Hold (s)** | `holdSeconds` | number |
| `ConvaiLookAtActionExecutor` (Gaze) | **Engagement** | `engagement` | number |
| `ConvaiScanEnvironmentActionExecutor` (Gaze) | **Duration (s)** | `duration` | number |
| `ConvaiWatchPlayerActionExecutor` (Gaze) | **Mode** | `mode` | choice (`watch`, `stop`) |
| `ConvaiWatchPlayerActionExecutor` (Gaze) | **Engagement** | `engagement` | number |
| `ConvaiHeadResponseActionExecutor` (Body Language) | **Response** | `response` | choice (`yes`, `no`, `maybe`) |
| `ConvaiHeadResponseActionExecutor` (Body Language) | **Intensity** | `intensity` | number |
| `ConvaiSetMoodActionExecutor` (Emotion) | **Default Mood** | `mood` | choice |
| `ConvaiSetMoodActionExecutor` (Emotion) | **Default Intensity** | `intensity` | number |
| `ConvaiSetMoodActionExecutor` (Emotion) | **Transition (s)** | `transition` | number |
| `ConvaiReactActionExecutor` (Emotion) | **Default Reaction** | `reaction` | choice |
| `ConvaiReactActionExecutor` (Emotion) | **Default Intensity** | `intensity` | number |
| `ConvaiReactActionExecutor` (Emotion) | **Hold (s)** | `holdSeconds` | number |
| `ConvaiSetActiveActionExecutor` | **Mode** | `mode` | choice (`show`, `hide`, `toggle`) |
| `ConvaiPlaySoundActionExecutor` | **Volume** | `volume` | number |
| `ConvaiWaitActionExecutor` | **Seconds** | `seconds` | number |

## See also

- [Actions](actions.md): what actions are, and a first action end to end.
- [Actions authoring](actions-authoring.md): the Actions Editor, targets and the Troubleshooter.
- [Extending actions](actions-extending.md): write your own action behavior.
