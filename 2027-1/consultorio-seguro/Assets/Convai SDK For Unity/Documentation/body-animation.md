# Body animation

The Convai Body Animation system animates a character's body (idle, talk, locomotion, actions,
gestures, and pointing) with a fully code-driven, layered PlayableGraph. There is no Animator
Controller asset: content is authored in a `ConvaiBodyAnimationSet` ScriptableObject and behavior
is tuned in a `ConvaiBodyAnimationConfig`. Read it when you add body animation to a character, author
its content, or drive gestures and walking from code.

> **Note:** The SDK ships `ConvaiBodyAnimationSet_Female`, its clips and `ConvaiBodyAnimationProfile_Female`,
> so a new character moves without you sourcing clips. Setup gives the character a new profile that
> references that set. Without content the character stands still, and the Inspector, the Console and
> `Convai.DiagnoseBodyAnimation` name what is missing. You can also build a set from your own clips (see
> [Create Animation Set](#create-animation-set)).

## Quick start

1. Select your character and add **Add Component** > **Convai** > **Embodiment** > **Body Animation**.
2. Read **Setup Check** in the component Inspector. With a working rig and no content the chip reads
   **Not Set Up**; a blocker makes it **Action Needed**.

   | Row | What it checks |
   |---|---|
   | **Humanoid Rig** | An `Animator` with a valid Humanoid Avatar under this character. |
   | **Convai Character** | Whether a `ConvaiCharacter` (or at least an `EmbodimentContext`) sits above this component in the hierarchy. |
   | **Animation Content** | Whether an Animation Set or Profile is already assigned. |
   | **Movement** | Whether `ConvaiNavMeshLocomotion` is present. Always optional: a character with no movement component idles, talks, gestures and points in place. |

3. Select **Set Up This Character** (one undo step). It assigns the shipped set in a new profile and,
   with **Include Movement (Walking, Turns, Stops)** ticked (the default), adds `ConvaiNavMeshLocomotion`.
   A scene with no baked NavMesh is reported but is not a failure.
4. Enter Play Mode. The character idles, plays talk gestures while `DialogueState` is `Speaking`, and
   can be pointed and walked from script (see [Scripting](#scripting)).

The Inspector then shows **Ready**. **Open Body Animation Editor** (also **Convai** > **Body Animation
Editor**) opens the editor window on this character; its Setup mode shows the same checklist, with a
**Fix** button wherever the fix is mechanical.

## Making it feel right

A character runs on built-in defaults until you press **Give This Character Its Own Settings** in the
**Personality** section, which creates a Body Animation Config on those defaults.

- **How Expressive** (0 to 2, default 1): how large and frequent talking gestures are.
- **How Calm** (0 to 2, default 1): how long the character holds a pose and how gently it settles.
- **Keeps Busy When Alone** (off by default), with **How Often**: small activities after a quiet spell.
  It plays `Ambient`-tagged actions, so it is grayed out until the set has one (see
  [Adding your own action or gesture](#adding-your-own-action-or-gesture)).

Above them, the four shared [Character types](embodiment.md#character-types) write these values in one click:

| Character Type | How expressive | How calm | How often (s) | Character |
|---|---|---|---|---|
| **Composed** | 0.7 | 1.4 | 30 | Receptionist, clerk, guide. Settles slowly, gestures sparingly. |
| **Warm** (default) | 1.0 | 1.0 | 20 | The SDK default: conversational and expressive without being busy. |
| **Energetic** | 1.5 | 0.6 | 12 | Tour guide, host, streamer. Fast, broad, restless. |
| **Reserved** | 0.4 | 1.6 | 45 | Guard, officiant. Nearly still. |

Clicking a character type asks for confirmation (it overwrites **How Expressive**, **How Calm** and
**How Often**) and applies all three fields as one undo step. Change one afterward and the row shows
**Custom**. A shipped config is copied into your project on the first change, and a shared one offers
**Make Unique For This Character**, which gives this character a new profile of its own. See
[Who owns your character's settings](embodiment.md#who-owns-your-characters-settings).

## Authoring content

The **Body Animation Editor** window holds pools, the 26 locomotion slots, pointing directions and the
action list. Its left pane lists every Body Animation character in the open scenes.

| Mode | What it is for |
|---|---|
| **Setup** | The same **Setup Check** checklist and findings as the Inspector. |
| **Content** | Pools (Idle, Talk, Listen, Think) as cards with clip pickers and a **Preview** button that samples a clip onto the character in Edit Mode and restores it when preview stops; locomotion as a coverage grid; the action list with the cue tag as a column; pointing as a compass. |
| **Feel** | The Character Type cards and sliders, plus the full config of about 100 fields in 11 sections (see [Config sections](#config-sections)). |
| **Live** | Layer weight bars, foot-slide meter, dialogue and locomotion state and the transition log in Play Mode. Shows **Not Running** outside Play Mode. |

### Create Animation Set

The Content mode's **Create Animation Set…** button builds a set from a folder of conventionally
named clips:

1. Point it at an existing set (to fill gaps) or leave it empty for a new one, and pick a folder and name.
2. **Scan Folder** for clips (or **Add Selected Clips** from the Project window).
3. **Match N Clip(s) By Name**: clips named with the Convai convention (`Walk`, `Jog`, `WalkStart_90L`,
   `Point_CF`, and so on) are proposed against a slot, each with a confidence badge. Unrecognized clips
   are listed and excluded; assign a category to include one. Nothing is written until you build.
4. **Build Animation Set** writes the proposals, generates the Upper Body Mask, measures each locomotion
   clip (which stops feet sliding) and reports what was written. **Measure Clips** re-measures a set later.

## Scripting

```csharp
var controller = GetComponent<ConvaiBodyAnimationController>();

BodyAnimationActionHandle dance = controller.PlayAction("dance",
    new ActionPlayOptions { HoldSeconds = 6f });
bool completed = await dance.Completion;   // false when interrupted

BodyAnimationPointingHandle point = controller.PointAt(target.transform, holdSeconds: 3f);
await point.Completion;

ConvaiMoveResult walk = await GetComponent<ConvaiNavMeshLocomotion>()
    .MoveToAsync(worldPosition, cancellationToken);   // Arrived, Interrupted or NoPath

PlayActionAtHandle sit = controller.PlayActionAt(benchAnchor, "sit");  // walk there, align, play
```

- `MoveToAsync` completes when the walk ends. Canceling the token stops the character and throws
  `OperationCanceledException`. `MoveTo` starts a walk without waiting.
- An action handle's `Stop()` fades out on the entry's or config's fade; `StopImmediate(0.15f)` cuts
  with an explicit fade. `PlayActionAtHandle.Cancel()` is idempotent and stops whichever phase is current.
- Name matching ignores case and separators: `"pick_up"` triggers an entry named `"Pick Up"`.

### Two ways to end a walk

| Method | Use it when | What the character does |
|---|---|---|
| `Stop()` | The walk is interrupted: a new order arrives, the component is disabled, or something else takes over. | Halts where it stands, this frame. Path cleared and velocity zeroed together. |
| `StopGracefully()` | The character decided to stop: waiting for someone to catch up, closing on a follow distance, or changing its mind. | Keeps walking to a braking point a stride ahead on its current path, decelerates, and lands a planted stop. |

Ending a decided stop with `Stop()` makes the character glide about 0.8 m from a jog with its legs
still. `StopGracefully()` reports `IsStoppingGracefully` while it runs out, completes a pending
`MoveToAsync` with `Interrupted`, and returns `false` (cancelling the move) only when there is no path.

### Calling before the graph is ready

`PlayAction`, `PointAt` and `PlayActionAt` never return `null`. On failure they return an
already-completed, failed handle: check `handle.Failed` and `handle.FailureReason`. A call made before
the runtime is built is kept in one deferred slot (a newer call replaces it) and replayed on the first
tick after the graph builds; an unclaimed slot expires after 2 seconds with one Console message. For
anything that must not rely on that, wait for `RuntimeReady`:

```csharp
void Start()
{
    var controller = GetComponent<ConvaiBodyAnimationController>();
    if (controller.IsRuntimeBuilt)
        controller.PlayAction("wave");
    else
        controller.RuntimeReady += () => controller.PlayAction("wave");
}
```

### Swapping animation sets under load

`SetAnimationSet` waits for a safe idle boundary. If something holds it open, it asks the blocking
owners to yield after 5 seconds and hands off regardless after 10 seconds, always through a crossfade.
`controller.IsAnimationSetSwapPending` reports whether a swap is waiting.

## Components

| Component | Purpose |
|---|---|
| `ConvaiBodyAnimationController` | The animation system. Builds the PlayableGraph on a Humanoid `Animator`, runs the layer stack, exposes `PlayAction` / `PointAt` / `PlayActionAt` / `FaceTowards` / `FaceTowardsAsync` / `StateChanged` / `CaptureSnapshot`. |
| `ConvaiNavMeshLocomotion` | Walks the character on a NavMesh. Wraps the `NavMeshAgent` (`MoveTo`, `MoveToAsync`, `Stop`, `StopGracefully`, `Warp`, walk/jog/auto speed modes) and owns character rotation so turns can be animation-driven. |
| `ConvaiPlayGestureActionExecutor` | Performs a "play this gesture" action from the Convai service. Resolves the `gesture` parameter first, then the behavior default, then the invocation's own command name, through the same animation-set aliases as `PlayAction`. |
| `ConvaiPointAtActionExecutor` | Performs a "point at X" action from the service. |
| `ConvaiWalkToActionExecutor` | Performs a "walk to X" action from the service. |
| `ConvaiLeadPlayerActionExecutor` | Performs a "lead the player to X" action from the service. |
| `ConvaiFollowPlayerActionExecutor` | Performs a "follow the player" or stop-following action from the service. |
| `ConvaiTurnToFaceActionExecutor` | Performs a "turn to face X" action from the service. |
| `ConvaiReturnToStartActionExecutor` | Performs a "go back to where you started" action from the service. |

## Manual asset setup

For a custom content pipeline you can do by hand what [Quick start](#quick-start) does:

1. Create or duplicate a `ConvaiBodyAnimationSet` and `ConvaiBodyAnimationConfig`.
2. Assign looping idle and talk clips, in-place locomotion clips and an Upper Body Mask.
3. Press **Measure Clips** on the Set and review the measured speed, distance, yaw, handoff and foot-plant data.
4. Add `ConvaiBodyAnimationController` (and `ConvaiNavMeshLocomotion` for movement) to a Humanoid
   character and assign a `ConvaiBodyAnimationProfile` that carries the set and config (preset module
   ID `convai.body-animation`).
5. Resolve blocking findings in **Setup Check**.

The profile's Set and Config take precedence over the controller's own fields. `SetAnimationSet`
never writes back into scene or prefab data.

Start, turn and speed-change one-shots hand off at each clip's measured **Recommended Handoff
Normalized Time** (default 0.9). Missing optional content degrades to simpler blends or the base idle,
and the Setup checklist reports it.

## Locomotion

Movement comes from `ConvaiNavMeshLocomotion`, the only supported locomotion component, found on the
character's parents or children. Without it the character still animates in place.

## Gesture cue tags

Each `ActionEntry` in an **Action Clips & Gestures** list carries an optional **Cue** tag
(`GestureCueKind`: `None`, `Affirmative`, `Negative`, `Greeting`, `Uncertain`, `Emphatic`, `Beat`,
`PalmToPlayer`, `HandToChest`, `IndicateObject`, `Enumerate`).
The tag lets another feature, such as Body Language, ask for "an affirmative gesture" instead of a clip
name. `None` (the default) means the clip plays only by name or alias.

The default Female set tags `wave` and `bye` as `Greeting`, `yes` as `Affirmative`, `no` as `Negative`,
and `think` as `Uncertain`. No shipped clip is tagged `Emphatic`, `Beat`, `PalmToPlayer`, `HandToChest`,
`IndicateObject` or `Enumerate`.

**Gesture At What It Says** (on by default) gestures at what the character says even without tagged
clips, through Convai Body Language's procedural gestures; a tagged clip replaces that. **Accent Speech
Rhythm** (off by default) plays only `Beat` or `Emphatic` clips, and the setup checklist tells you to
turn it on once you tag one. A cue-tagged **Hold Until Stopped** entry (like `think`) stops after a few
seconds when it plays from a cue.

## Adding your own action or gesture

1. Open the **Body Animation Editor**'s Content mode (or a `ConvaiBodyAnimationSet` asset directly)
   and use its **Action Clips & Gestures** list.
2. Add an entry and fill in the fields below.
3. Save the asset. No rebuild step is required; the controller reads the set at runtime.

| Field | Guidance |
|---|---|
| **Action Name** | Primary name used by `PlayAction` and actions from the Convai service. Matching is case-insensitive; spaces, dashes, and underscores are treated as equivalent. |
| **Aliases** | Extra names that resolve to the same entry (for example, `"hello"` for `"wave"`). |
| **Clip** | Required main clip. Loops per **Loop Mode** when an intro/outro is present or looping is requested. |
| **Intro Clip** | Optional lead-in played once before the main clip. |
| **Outro Clip** | Optional wind-down played once after the main clip finishes or is stopped. |
| **Mask Mode** | **Full Body** (whole skeleton, suspends locomotion input while it plays), **Upper Body** (set's upper-body mask, stacks over idle/talk/movement), or **Custom Mask** (supply your own `AvatarMask` in **Custom Mask**). |
| **Loop Mode** | **Play Once**, **Loop Count** (repeats **Loop Count** times), or **Hold Until Stopped** (loops until `StopAction`/handle stop, or a timeout). |
| **Loop Count** | Repetitions when **Loop Mode** is **Loop Count**. |
| **Speed** | Playback speed multiplier. |
| **Suspends Locomotion** | On by default for full-body actions; the NavMeshAgent stops while the action plays. Disable to let it play over a moving character (rarely desirable for full-body clips). |
| **Interruptible** | Whether a newly requested action may interrupt this one mid-playback. |
| **Fade In Seconds Override** and **Fade Out Seconds Override** | Per-entry fade overrides; `-1` (default) uses the config's **Action Fade In (s)** and **Action Fade Out (s)**. |
| **Cue** | Optional `GestureCueKind` this entry answers when another module asks for a gesture by cue (for example, `Affirmative` for "yes"). `None` (default) means the entry is reachable only by explicit name/alias through `PlayAction` or an action from the Convai service. |
| **Anchor Options** | Optional default approach/alignment data for `PlayActionAt` (see [Anchored actions](#anchored-actions)). An explicit options argument on the call overrides these authored defaults. |
| **Allow Conversation Overlays** | Off by default. For a full-body Hold Until Stopped action, keeps the talk/pointing/beat/referential overlays alive instead of ducking to zero so a seated character stays conversationally alive. |
| **Ambient** | Off by default. Tags this entry as ambient idle content the character may perform on its own after a quiet spell. It is only an authoring tag; behavior requires **Keeps Busy When Alone**. |

## Anchored actions

`ConvaiBodyAnimationController.PlayActionAt(Transform anchor, string actionNameOrAlias, ...)` walks
the character to an anchor, root-aligns precisely to its pose, then plays the named action. This is the
"sit on the bench" / pick-up / use-prop flow. The handle exposes `Phase` (`PlayActionAtPhase`:
`Approaching`, then `Aligning`, then `PlayingAction`, then `Completed` or `Canceled`). `ActionAnchorOptions` tunes
approach and alignment. Author it per entry through the **Anchor Options** field above, or pass it
explicitly as an overload argument, which wins over the entry's authored defaults:

| Field | Purpose |
|---|---|
| **Approach Offset** | Local-space offset from the anchor where the character stands before the action plays. Default 0.5 m in front (+Z). |
| **Facing Mode** | `ActionFacingMode`: `AnchorForward` (face the anchor's own forward, default), `FaceAnchor` (turn to face the anchor's position), or `None` (keep whatever facing it arrived with). |
| **Max Alignment Distance** | Alignment is skipped (plays unaligned) beyond this distance from the approach point. Default 0.4 m. |
| **Max Alignment Yaw Degrees** | Alignment is skipped beyond this yaw error. Default 45°. |
| **Alignment Duration Seconds** | Seconds the root position/yaw lerp into precise alignment takes. Default 0.3 s. |

Alignment ignores the anchor's height, so place anchors at the stand point, not at seat or prop height.
`PlayActionAt` is a controller API, not a shipped action behavior: call it from game code or your own
action behavior.

## NavMesh locomotion setup and parameters

Prerequisites: a baked NavMesh, with the character's `NavMeshAgent` on it (one is added if missing).
The component must sit on a Convai character; anywhere else it reports the missing character and
disables itself.

`ConvaiNavMeshLocomotion` parameters:

| Field | Purpose |
|---|---|
| **Speed Mode** | `Walk` (always walk), `Jog` (always jog, but legs shorter than **Never Jog Under (m)** still walk), or `Auto` (jog past **Jog Beyond (m)**, walk nearer). |
| **Jog Beyond (m)** | Auto profile threshold (m): farther destinations jog, nearer ones walk. Default 6. |
| **Never Jog Under (m)** | Minimum leg length (m) that is ever jogged, on any profile, because jogging needs room to accelerate, cruise, and plant a stop. Default 4.5. |
| **Acceleration** | Agent acceleration (m/s²). Default 4. Unity's own default of 8 reads as a lurch. |
| **Rotation Speed** | Turn rate while following a path (turn-in-place itself is animation-driven, not this value). Default 360. |

Walk and jog speeds are not on this component. `ConvaiBodyAnimationController` sets them from the
clips' measured speeds, falling back to the config's **Walk Speed** / **Jog Speed** for unanalyzed
clips. Without a controller the component uses 1.2 / 2.6 m/s; call `ConfigureSpeeds(walk, jog)` to
change them from script.

The body animation config also carries the locomotion sync fields that shape how animation tracks
the agent:

| Field | Purpose |
|---|---|
| **Slowest Playback Adjustment** / **Fastest Playback Adjustment** | Clamp range for playback-rate warping (agent speed ÷ authored clip speed). Defaults 0.85 / 1.2. |
| **Turn In Place Above** | Yaw error (degrees) that triggers turn-in-place instead of moving off. Default 60°. |
| **Use A 180° Turn Above** | Yaw error (degrees) above which the 180° turn/start variants are used. Default 135°. |
| **Min Distance For Full Stop** | Distance (m) a leg must cover at cruise speed before a planted-stop clip may play; shorter repositions settle with agent braking and a plain idle blend. Default 1.2. |
| **Slow-Arrival Threshold** | Fraction of walk speed below which the low-speed stop clip is chosen. Default 0.6. |
| **Enable Turn In Place** / **Enable Directional Starts** / **Enable Planted Stops** / **Planted Stops While Walking** / **Walk↔Jog Transition Clips** / **Match Playback To Speed** / **Keep Feet On The Ground** | Feature toggles; each degrades to simpler blending when off or unfed with clip metadata. **Planted Stops While Walking** is off by default: plants read right at jog momentum but look theatrical on a two-step walk. |

## Config sections

The full `ConvaiBodyAnimationConfig` surface (about 100 fields) is grouped into 11 named, plain-worded
sections. The config asset's own Inspector and the Body Animation Editor window's Feel mode use the
same sections, so the two can never drift apart:

| Section | Contains |
|---|---|
| **Personality** | **How Expressive**, **How Calm** + the Character Type cards. Expanded by default. |
| **Talking** | Talk fades, release hold and speed (**Talk Release Delay (s)**, **Talk Fade Out (s)**, **Talk Release Lead (s)**, default 0.6 s, needs lip sync), speech-energy scaling (**Scale Gestures With Volume**, **Gesture Strength When Quiet**), **Maximum Gesture Strength**, variant switching, **Talk Outro Max (s)** (default 0.7 s). |
| **Talking While Walking** | **While Walking** (`Auto` default, `SoftenedOverride`, `Suppress`), **Walking Gesture Strength** (default 0.7), **Walking Fallback Strength** (default 0.45), **Standing ↔ Walking Blend** (default 0.35 s). |
| **Listening & Thinking** | **Listen Fade In (s)** (default 0.8 s), **Thinking Enter Delay (s)** (default 0.4 s). |
| **Reacting** | **Pause When Interrupted** (default 0.25 s), **Interrupted Settle Speed** (default 0.6), **Accent Speech Rhythm** (default off), **Min Gap Between Accents** (default 1.2 s), **Accent Strength** (default 1), **Gesture At What It Says** (default on), **Min Gap Between Gestures** (default 6 s), **Min Gap Before A Repeat** (default 10 s), **Strength Of These Gestures** (default 1). |
| **Presence** | **Scale Gestures With Distance** (default on) and its near and far distances and scales, **Keeps Busy When Alone** (default off), **Quiet Time Before Starting** (default 12 s), **How Often** (default 20 s), **Skip When Player Within** (default 4 m), **Enable Social Spacing** (default off), **Comfort Radius** (default 0.7 m), **Enable Point Glance** (default on), **Point Glance (s)** (default 0.9 s), pointing fade, re-aim and weight. |
| **Walking & Running** | Speeds, damping, turn thresholds, rate warp, gait feature toggles, **Enable Emotional Gait** (default off) and **Emotion Gait Range** (default 0.15). |
| **Transitions & Idle** | Crossfade timings, idle variant interval, action fade/chain timing, blend curve. |
| **Co-Speech Gestures** | Five timings for the gestures the character means: a cue classified from the final transcript, or handed over by the referential-gesture director because no authored clip carries it. They are published for peer performers such as Convai Body Language. Energy-driven accents (beats, nods, posture pulses) belong to Body Language. |
| **Integration** | **Share Physical Effort** (default on), **Effort Build-Up Time** (default 8 s), **Effort Recovery Time** (default 6 s). |
| **Diagnostics** | Trace verbosity, diagnostic dump interval. |

Every serialized config field belongs to exactly one of these sections, so every setting is
reachable from both views.

## Tuning guide: symptom to knob

| Symptom | Knobs |
|---|---|
| Gestures too strong/weak while talking | **Maximum Gesture Strength**, **Scale Gestures With Volume** / **Gesture Strength When Quiet** (speech-energy scaling). |
| Character freezes gesturing when walking | **While Walking** (try `Auto`, author Additive Clips) and **Walking Gesture Strength** / **Walking Fallback Strength**. |
| Talk ends too abruptly | **Talk Release Delay (s)** (hold before fade-out starts) and **Talk Fade Out (s)**. |
| Hands come down late, after the voice has stopped | **Talk Release Lead (s)** (needs lip sync on the character). The release itself does not freeze the pose: the gesture decelerates to rest as its weight fades, so a hand caught mid-stroke settles instead of hanging. |
| Feet slide at cruise speed | Re-run **Measure Clips** (on the Set's Inspector or in the Body Animation Editor's Content mode) so measured clip speeds are current, then check **Slowest Playback Adjustment** / **Fastest Playback Adjustment** are not clamping too aggressively. |
| Stops feel theatrical on short walks | **Min Distance For Full Stop** (raise it) and **Planted Stops While Walking** (leave off for walking arrivals). |
| Turns snap | **Turn In Place Above**, **Use A 180° Turn Above**, **Move Crossfade (s)**. |
| Pointing re-aim too slow/fast | **Re-Aim Crossfade (s)**. |
| Actions cut into each other | **Chain Crossfade (s)** and the per-entry **Fade In Seconds Override** and **Fade Out Seconds Override** fields. |

## Diagnostics

The config's **Diagnostic Detail** (`Off`, `State`, `Detail` or `Firehose`) controls how much a character
writes to the Console. It ships as `Off`, which still logs every warning and error. Raise it to `State`
on the one character you are diagnosing, and put it back afterward. Transitions log under
`LogCategory.Animation`; `State` logs at `Info` and `Detail` or `Firehose` at `Debug`, so the SDK's log
level must allow them.

`CaptureSnapshot` returns what the Inspector's **Live** strip and the editor's Live mode draw. Live
mode's **Last Action Request** card shows the last action asked for by name, what it resolved to and
its strength, or why nothing played, at any verbosity. The per-transition entries of the transition
log need `State` or higher.

## Working with an AI coding agent

Four Convai tools let an agent set a character up and explain what it is doing (see [AI coding](ai-coding.md)):

| Tool | What it does |
|---|---|
| `Convai.ConfigureBodyAnimation` | Adds the component, gives a character with no content yet the shipped animation set in a new profile of its own (see the note at the top of this page), and optionally adds movement and tunes it (Speed Mode, Jog Beyond, Never Jog Under, Acceleration, turn rate). A requested Animation Set or Config is saved in a new profile for that character, so a shared profile is never changed. Previews by default. |
| `Convai.DiagnoseBodyAnimation` | Why a character is or is not animating: the same setup checklist and findings the Inspector shows, the rig's scale calibration, and a per-behavior breakdown of what is working, what is inert for want of clips, and what is a documented fallback. Read-only. |
| `Convai.InspectBodyAnimationContent` | The animation set's full inventory: the Idle/Talk/Listen/Think pools, every action with the names and aliases `PlayAction` accepts, locomotion coverage, pointing directions. Read-only. |
| `Convai.TuneBodyAnimationPersonality` | **How Expressive**, **How Calm**, **Keeps Busy When Alone** and the four character types. Because a config can be shared, it copies the config for the named character before changing anything (the same **Make Unique For This Character** step) and asks for explicit consent first. |

The tools share the Inspector's setup service, so they describe a character the same way. They do not
create a set or config, tag clips, measure clips, generate masks or touch an Animator Controller; the
response names the window mode or menu path that does.

## Samples

`ConvaiApproachOnConversation` (**Add Component** > **Convai** > **Samples** > **Approach On Conversation**)
walks the character up to the player when it becomes ready to converse (stopping at 1.8 m by default)
and turns to face them, using only `ConvaiNavMeshLocomotion.MoveToAsync` and
`ConvaiBodyAnimationController.FaceTowards`. Copy and adapt it. It needs a `ConvaiBodyAnimationController`
and a `ConvaiPlayer` in the scene.

## Performance and platform support

The runtime assemblies contain no `UnityEditor` dependency and add no Animation Rigging package.
The public support floor is Unity 6000.0.80f1, valid Humanoid Avatars, and in-place locomotion clips
for advanced synchronization. Snapshot capture is on demand and may allocate; do not call its
allocating overload every frame.

Body Animation runs inside Unity only, with no transport, threading or platform-conditional code, so it runs wherever Unity's animation system does, WebGL included. Movement needs a baked NavMesh: without one the character idles, talks, gestures and points but never walks. Verify Windows, Android IL2CPP, and WebGL with a platform build of your project.

## Common pitfalls

- **The character talks but never moves, and the Inspector shows Not Set Up or Action Needed:** read
  **Setup Check**, which names what is missing, then press **Set Up This Character**. If **Humanoid Rig**
  is **Blocked**, set the model's **Rig** > **Animation Type** to **Humanoid**. If the character carries an
  Animator Controller, use the **Clear Controller** fix: Body Animation drives the Animator directly and
  a controller fights it for the same output.
- **Runtime stays inactive:** verify a valid Humanoid Avatar, a Set, and at least one looping idle.
- **The character animates but never walks:** add `ConvaiNavMeshLocomotion` (the **Add Movement** fix) and
  bake a NavMesh. Setup reports a missing NavMesh as a note, so it is easy to miss. A character with no
  movement component is a complete, supported setup.
- **Overlay takes over legs or root:** assign and validate the Set's upper-body mask.
- **Feet slide or turns snap:** re-run **Measure Clips** on the exact imported clips, then see [Tuning guide: symptom to knob](#tuning-guide-symptom-to-knob).
- **Set swap remains queued:** finish or stop the active action, pointing or alignment. It resolves on its
  own within 10 s (see [Swapping animation sets under load](#swapping-animation-sets-under-load)).
- **A feature is turned on but nothing happens:** beat gestures and ambient activities play authored clips,
  and the shipped set tags none. Tag an action with the cue the feature needs (the **Content** mode's action
  list has the cue as a column), or leave the feature off. Setup mode reports this, and reports the reverse
  case (tagged content with the setting off) with **Turn On**. Referential gestures still play through
  Convai Body Language without tagged clips.
- **The Console fills with animation transition lines:** **Diagnostic Detail** was raised and left there. Set
  it back to **Off** (**Feel** > **Diagnostics** in the Body Animation Editor, or the config's own Inspector).
- **An action runs but nothing moves (the Action layer stays at 0%):** read Live mode's **Last Action
  Request** card. Either the name is not in the set (the Console lists the set's actions; a **Play
  Gesture** action with no `gesture` parameter and no **Default Gesture** looks for a set action named
  after the action itself), **Action Strength** is 0 in the config (**Restore Full Strength** fixes it),
  or the entry's **Target Weight** is 0. The Setup checklists report all three.

## See also

- [Embodiment](embodiment.md): how Body Animation fits with the other embodiment features.
- [Body language](body-language.md): procedural posture, breathing and gestures on top of the animation.
- [Gaze](gaze.md): where the character looks, including while it walks.
- [Actions catalog](actions-catalog.md): the ready-made movement and gesture action behaviors.
