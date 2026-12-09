# Gaze

The Convai Gaze module (`Convai.Modules.Gaze`, module id `convai.gaze`) gives Convai characters
anatomically believable eye contact. The eyes lead with real ballistic saccades, the head follows
with natural latency, the torso recruits for large angles, and the whole body turns when the player
walks behind the character. The conversation's dialogue state drives all of it, and you author it
through a single `ConvaiGazeProfile` asset. This page is for anyone who adds gaze to a character, tunes it or drives
it from code.

## Quick start

1. Select your Convai character and add the Gaze component (**Add Component** > **Convai** > **Embodiment** > **Gaze**,
   `ConvaiGazeController`) to the same GameObject that carries `ConvaiCharacter` / `EmbodimentContext`.
2. Press Play.

That is the entire required setup. The component resolves the head, neck and eye bones from the
character's Avatar and watches the player's view: the Convai Manager's Player Camera when set,
otherwise `Camera.main`, which is also the player's eyes in extended reality (XR). It runs on built-in
tuning with no profile asset.

The Inspector shows **Ready** when it works on Play, or **Action Needed** when a **Setup Check** row
blocks it: a missing head bone, several Character Rigs, or no Convai Character above it.

### Giving it a personality

Assign a `ConvaiGazeProfile` to tune how the character looks at things. The **Gaze Profile** field is
the first row of the Inspector's **Personality** section. Drop any profile there, including the ones
that ship with the SDK, and clear it to go back to the built-in defaults. The section header always
names the profile the character is on. To make a new one, use **Assets** > **Create** > **Convai** >
**Embodiment** > **Gaze Profile**, or press **Assign Default Profile** to get a copy of the shipped one.

The dials write into the profile asset itself. A shipped profile is copied into your project on the
first change, and a shared one offers **Make Unique For This Character**. See
[Who owns your character's settings](embodiment.md#who-owns-your-characters-settings).

The profile's **Personality** section is where almost all tuning happens:

- The **Character Type** row of four one-click demeanors (see [Character types](embodiment.md#character-types)). Each fills the whole per-state behavior
  table and every other field that carries feel, so switching between two of them leaves nothing
  of the first behind. The pill matching the profile's current values is highlighted, and
  **Reset To SDK Defaults** puts it back the way it was.
- Three dials over the top: **Eye Contact**, **Liveliness** and **Head Movement**. They are derived
  from the fields they drive rather than stored separately, so hand-editing a state row moves the
  dial and is never silently overwritten.

| Character Type | What it reads as in Gaze |
|---|---|
| **Composed** | A calm listener: still and locked on while you speak, nodding almost every turn, then holding you more lightly while it talks. |
| **Warm** | Approachable and readable: the head joins every look early, it nods along, and the eyes move over your face. |
| **Energetic** | A strong presence: unbroken eye contact, an economical head, sparse blinks, a still idle. |
| **Reserved** | The eyes do the work and the head barely moves. No idle curiosity, very sparse blinks. |

For a shyer character, start from **Reserved** or **Warm** and turn **Eye Contact** down. Everything
else (120 settings across five further sections) is there when you need it and folded away when you
do not.

### The Gaze Editor window

Open it from **Convai** > **Gaze Editor**, or from the **Open Gaze Editor** button at the
bottom of the component's Inspector. It is never a required step; it carries what does not belong on
a first-run surface:

| Tab | What it is for |
|---|---|
| **Setup** | The gaze checklist (rig, character, who it watches, profile) plus the optional components below. Its **Open Embodiment Editor** button opens the Embodiment Editor's Rig section, which shows each bone and the facing-direction check |
| **Feel** | The complete profile surface, profile duplication, and the shared-profile warning |
| **Targets** | Every object in the scene worth looking at, one-click marking, and the advanced targeting settings |
| **Live** | What the character is looking at right now, and why. The tab stays visible outside Play Mode and shows **Not Running** |

### Optional components

Gaze already gives a character eyes, a head, idle life, blinking, nodding, conversational rhythm and
body turns. Six further features each live behind their own small component. None is added
automatically. Tick them on the Gaze Editor window's **Setup** tab, which adds and removes the
components for you, or add them by hand from **Add Component** > **Convai** > **Gaze** > **Optional**.

| Feature | Needs | What it adds |
|---|---|---|
| **Notices When You Look** | `PlayerAttentionSensor` | The character can tell whether the player is looking at it, and reacts sooner when the player is |
| **Talks About What It Sees** | `GazeDynamicContextBridge` | Publishes its attention to the Convai service so "it" and "that" resolve to the right object |
| **Looks At What It Mentions** | `GazeReferentialGlances` | Glances at an object when it says that object's name |
| **Notices What You Look At** | `GazeJointAttention` | Follows your attention to the same object it looks at, then returns. Active while Idle or Listening |
| **Looks At Other Characters** | `CharacterGazeTargetProvider` | Multi-character scenes: change who looks at whom, priorities, distance and idle glances (every gaze character already looks at the others with its defaults). **Publish Self** off keeps others from looking at this one; **Look At Others** off keeps this one from looking at them |
| **Pupil Response** | `ConvaiEyePupilDriver` | Close-up and VR polish; needs eye materials exposing a pupil-scale property |

Marking a specific object as worth looking at is per-object authoring and stays manual: select
**Add Component** > **Convai** > **Gaze** > **Target** on it, or select it and press **Mark The Selected Object** on the
window's **Targets** tab.

### Custom and generic rigs

> **Warning:** The head bone's local +Z must be the character's
> visual forward and +Y must be up. A rig exported any other way aims sideways. You can check this
> before pressing Play: the Rig section of **Convai** > **Embodiment Editor** measures the angle and
> reports pass or fail, and the Scene view draws the head's believed-forward ray on the selected
> character in Edit Mode.

Humanoid rigs work without further setup. For a Generic or animator-free biped:

1. Select **Add Component** > **Convai** > **Embodiment** > **Character Rig** on the `EmbodimentContext` root.
2. Assign the semantic Head and optional Neck and Eye transforms, or press **Lock In What Convai Found** as a starting point. Explicit mappings win over Humanoid resolution and name fallback.
3. If the visual root or paired eye optical axes are not local `+Z`/`+Y`, turn on **Use Authored Axes** under **Gaze Axis Calibration** in the Character Rig Inspector, and author Root Forward/Up and each eye's local optical-forward axis.
4. Preview Center, Left, Right, Up and Down, then press **Stop Gaze Preview** (or close the Inspector) and confirm the scene has no unsaved transform overrides. The preview refuses to run while another Animation preview owns the scene; stop that one first.

Keep exactly one Character Rig beneath an `EmbodimentContext`. Eyes use paired `LeftEye`/`RightEye`
bones when mapped, otherwise all four horizontal `EyeLook*` blendshapes, otherwise gaze runs head-only.

## How it decides what to look at

Each frame the character picks a target, decides how much to commit to it, then moves eyes, head and torso on top of the Animator pose.

- Target priority, highest first: a scripted `GazeAt()`, then the player anchor (priority 10), other characters (7) and world objects (5). A higher priority preempts a lower one at once.
- Per state: Idle looks around and ignores the player; Attending, Listening and Speaking hold the player; Thinking breaks contact in short beats; Reacting and Interrupted re-acquire at once; Settling eases off.
- Attending is also the beat where the character notices the player, before the Convai service confirms it. See [Noticing the player before the service does](conversation-flow.md#noticing-the-player-before-the-service-does).

Every per-state value is one row of the profile's **Behavior Per Conversation State** table. To aim the main target somewhere else, set the Player Anchor's **Explicit Anchor**, or supply your own `IGazeTargetProvider` at a higher priority.

### Eye contact modes

The **Eye Contact Style** control in the Gaze component's **Who It Looks At** section is the product-level
switch for how strongly the character commits to the player:

| Mode | Conversational states | Idle | Use for |
|---|---|---|---|
| **Focused** (`SpeakingFocus`) | full player focus only while the character's voice is heard or `DialogueState.Speaking` is active | profile-driven | dialogue characters and camera presenters |
| **Natural** (`Natural`, default) | the profile's per-state table (Speaking has high engagement with authored social breaks) | ambient life, player suppressed | living characters with authored personality |
| **Held** (`ConversationLock`) | full commitment: engagement 1, no aversion, full head participation, body turns on | ambient life, player suppressed | characters that never look away during a conversation but stay alive between conversations |
| **Always** (`AlwaysLock`) | full commitment | full commitment (Idle included) | kiosk greeters, demo booths |

**Focus Style** in the Gaze Editor window sets how a focus mode holds the player. **Relaxed**
(`Social` in code, recommended) pins the player while keeping subtle eye life. **Locked** (`Exact` in
code) also suppresses aversion, face scanning and head-gesture offsets, while keeping blinks, lids,
pupils and body turns.

```csharp
gaze.EyeContactMode = GazeEyeContactMode.ConversationLock;  // runtime-settable, ramps smoothly
gaze.FocusFidelity = GazeFocusFidelity.Social;               // recommended focused behavior
gaze.EyeContactMode = GazeEyeContactMode.AlwaysLock;        // never look away, Idle included
```

While a focus mode is active, focus targets whatever the player anchor resolves to. A scripted
`GazeAt()` still wins in Relaxed focus; Locked focus rejects it unless **Let Scripts Override A Locked
Focus** is on. With **Ignore Glances While Focused** on (the default), `GlanceAt()` and glances built
on it are absorbed: the handle completes at once without settling. **Aim Point** in the Gaze Editor
window (**Automatic**, **Exact** or **Offset**) sets where on the anchor the character looks; Offset
suits rotated custom, XR and cutscene anchors.

### Following the conversation

In a room with more than one participant, **Follows The Conversation** on the Gaze component makes a
character that is not in its own turn look at whoever is talking.

| Mode | What it does |
| --- | --- |
| **Anyone** (default) | Turns to the player on the player's turn, and to another character on theirs. The player barging in over a speaking character takes the floor immediately. |
| **Player** | Reacts to the player only. For a cast that attends the player but does not converse among itself. |
| **Characters** | Reacts to other characters only. For crowds and background conversations that should not notice the player. |
| **Off** | Never follows anyone else's turn. |

Listeners turn at slightly different moments, stay with a speaker through short pauses, and do not
attend a speaker more than 10 m away or far behind them. The character being spoken to, and any
character under **Held** or **Always**, keeps its own eye contact instead. Everything except the mode
is tuned in the profile's **Reactions** section. In Play Mode the Inspector's **Live** section, the Gaze
Editor window and `Convai.DiagnoseGaze` report a **Following the conversation** line that names who is
watched, or why the speaker was not.

### Player attention

**Notices When You Look** (`PlayerAttentionSensor`) tells the character whether the player is
looking at it, from the forward ray of the player's view. For XR eye tracking, implement
`IPlayerGazeRaySource` (`Convai.Modules.Gaze.Providers`) and register it in **Player Gaze Ray Source**
in the Gaze Editor, or with `ConvaiGazeController.SetGazeRaySource(...)`. The sensor publishes
`player_attention` (`looking_at_me` or `away`) to the Convai service. **Glances Back When Watched**
makes an idle character glance back sooner the longer the player stares.

#### Reading it from code

The same sensor answers the question about anything else in the scene, so
a project never ends up with two disagreeing ideas of where the player's attention is:

```csharp
sensor.PlayerAttention;                       // smoothed 0..1, "how much are they looking at me"
sensor.IsPlayerLooking;                       // post-hysteresis yes/no about this character
sensor.IsPlayerLookingAt(panel.transform);    // immediate yes/no about anything else
sensor.IsPlayerLookingAt(spot, subjectRadiusMeters: 0.4f); // or about a place with nothing there
sensor.TryGetPlayerGazeRay(out Ray ray);      // the resolved line of sight itself
```

`IsPlayerLookingAt` is an immediate reading with no smoothing, so require it to stay true for a
moment when you mean "has been looking at it".

## Walking gaze

While the character is going somewhere, it watches a point down its path and settles onto what it
came for as it arrives. Body turns are suspended while traveling, and an eye-contact lock still wins.

There is no setup. The behavior applies to `Walk To Target`, `Follow The Player`,
`ConvaiNavMeshLocomotion.MoveTo`, or a character your own code moves. A `ConvaiTravelIntent`
component appears on the character the first time it moves and is never serialized. An action step
that names a target declares it as the journey's subject automatically. Otherwise, say so in one call:

```csharp
ConvaiTravelIntent travel = character.GetComponent<ConvaiTravelIntent>();
travel.SetSubject(player);          // a person
travel.SetSubject(doorPosition);    // or a place
travel.ClearSubject();              // when the journey ends
```

Movement code can also call `travel.ReportTravel(direction, speed01, remainingDistance)` every frame
while moving to get the arrival settle; it expires on its own when the calls stop.

Tune it in the Gaze Profile's **While Walking** section. **Watches Where It Is Going** turns the whole
behavior off. **Glances At Its Destination** (periodic looks at the destination or at whoever is
being followed) is off by default. Turn off **Notice Movement Itself** on `ConvaiTravelIntent` to keep
it quiet on a character whose gaze does not use it.

## Scripted gaze

```csharp
ConvaiGazeController gaze = GetComponent<ConvaiGazeController>();

// Look at a prop for 3 seconds, allowed to turn the body, even while Idle:
GazeHandle handle = gaze.GazeAt(prop.transform, new GazeOptions
{
    Priority = 10,
    HoldSeconds = 3f,
    Engagement = 1f,       // explicit, so it works in any dialogue state
    AllowBodyTurn = true
});

bool aligned = await handle.Settled;   // completes when the character is visibly looking
await handle.Completion;               // completes when the hold ends
handle.Release();                      // end early; idempotent, cancellation-safe
```

### One-shot glance

For a quick "look there for a moment, then carry on", call `GlanceAt`, a
committed but low-priority scripted request that auto-expires and never turns the body:

```csharp
gaze.GlanceAt(prop.transform, 1.2f);   // flick the eyes over for about 1.2 s, then resume policy
gaze.GlanceAt(worldPoint);             // default 1.2 s hold
```

A glance sits below any explicit `GazeAt()` but above ambient life. Under a focus mode it may be
absorbed (see [Eye contact modes](#eye-contact-modes)).

### Ask the gaze controller where the player is

Anything that measures to the player (how near they are, which way to
turn) should ask the gaze controller rather than resolving them itself, or it disagrees with the
character's own eyes the moment a project uses split-screen, a multiplayer rig or a cutscene camera:

```csharp
if (gaze.TryGetPlayerAnchor(out Transform player))
{
    float distance = Vector3.Distance(character.position, player.position);
}
```

This returns the same anchor the eyes use (the **Explicit Anchor**, otherwise the player's view), at
the player's eye line rather than the rig's root.

To make another transform the player for one character, set **Who Is The Player?** on the Gaze
component, or `gaze.PlayerAnchorOverride = someTransform;` at runtime. For your own targeting,
implement `IGazeTargetProvider` on a component in the character hierarchy, or register a plain object
with `ConvaiGazeController.RegisterTargetProvider`.

### Composed action behavior pattern

For example, a pick-up action that looks first:

```csharp
public async Task<ConvaiActionExecutionResult> ExecuteAsync(
    ConvaiActionInvocation invocation, CancellationToken ct)
{
    GazeHandle look = _gaze.GazeAt(target, new GazeOptions { Engagement = 1f, HoldSeconds = 4f });
    using (ct.Register(look.Release))
    {
        await look.Settled;          // character visibly looks at the object first
        await PickUpAsync(target, ct);
        look.Release();
        return ConvaiActionExecutionResult.Succeeded();
    }
}
```

For "look at X" actions from the Convai service you do not need to write one at all. Gaze ships
ready-made action behaviors (**Look At Target**, **Watch The Player** and **Scan Environment**); see
[Attention pack](actions-catalog.md#attention-pack). Holding a glance on each action step's target is
off by default (**Looks At Action Targets**); see [Performance reactions](actions-extending.md#performance-reactions).

## World objects and grounding

- Select **Add Component** > **Convai** > **Gaze** > **Target** (`ConvaiGazeTarget`) on any GameObject to make it a
  gaze candidate. Its priority defaults to 5, below the player's 10; raise it above 10 to outrank the
  player. The **Aim At** offset puts the eyes on the exact point you want, and a selected target draws
  its aim point and range as gizmos.
- On a World Object (`ConvaiWorldObject`), the target drops out while the object or its group has
  **Gaze Enabled** off and reports the object's name to the Convai service. The Scene Auto Tagger adds
  it to World Objects when gaze is on.
- **Talks About What It Sees** republishes the gazed object as `current_attention_object`, so the
  service resolves "it" and "that". **Looks At What It Mentions** glances at a World Object when the
  character's own line names it; tune **Glance Duration**, **Cooldown (s)** and **Max Mention Words**.

## XR notes

Gaze is XR-correct without any XR package dependency: the player anchor resolves `Camera.main`
when the Convai Manager has no Player Camera set, the XR Origin camera carries the MainCamera tag and sits exactly at the player's eyes, and the
camera transform is treated as the eye position (no height offset). Practical notes:

- **Lean-ins**: vergence converges the eyes at close range on both eye drivers. Verify with a
  lean-in of about 30 cm; eyes should cross-converge smoothly and diverge on back-off.
- **Seated/standing height**: a head-mounted display (HMD) far above or below the character's head
  can exceed the head's pitch range, and the aim undershoots (watch **Off Target** in the **Live** tab).
- **Teleports and camera cuts**: one catch-up saccade, never a slow drag across the room.
- **Split-screen and multiplayer**: set **Who Is The Player?** per character; the automatic
  camera fallback only ever picks Game-view cameras rendering to the screen.
- **Face Presence**: set it to **Face** on the player anchor in VR, where the camera sits between the
  player's eyes, so the character's eyes move over the face.

## Pupil response

Select **Add Component** > **Convai** > **Gaze** > **Optional** > **Pupil Response** (`ConvaiEyePupilDriver`) to dilate a character's
pupils as it becomes engaged or emotional. It works with the Sofia character in the LipSync Sample
(the Reallusion RL5 cornea shader's `_PupilScale` property). For a different rig, point **Renderers**
at the eye meshes (or leave it empty to find every mesh whose material exposes **Shader Property
Name**), and use **Invert Sign** if a larger value should shrink the pupil. **Max Dilation (%)** (default 12) caps the effect as a percentage
of each renderer's authored base value. A rig whose eye shader exposes no matching property logs one
actionable warning and the driver stays inert.

## Settings

The settings an agent most often changes, all on the Gaze Profile unless noted:

| Setting | What it does |
|---|---|
| **Eye Contact Style** on the component (default **Natural**) | How strongly the character commits to the player. See [Eye contact modes](#eye-contact-modes). |
| **Follows The Conversation** on the component (default **Anyone**) | Whose turns a listener follows. |
| **Who Is The Player?** on the component (default empty) | The transform treated as the player; empty uses the player's view. |
| **Won't Look Through Walls** (default off) | Gates gaze on an unobstructed line to the player and other characters, with throttled raycasts per character. |
| **Softens When You Get Close** (default on) | Softens eye contact when the player comes very close. Bypassed under **Held** and **Always**. |
| **Save Performance In Crowds** (default off) | Throttles distant characters and skips off-screen ones, for scenes with many gaze characters. |
| **Looks At Action Targets** (default off) | Holds a glance at each action step's target while it runs. |
| **Gaze Changes With Emotion** (default on) | Lets the dominant emotion change eyelid aperture, look-away direction and eye tempo. |
| **Diagnostic Detail** (default **Off**) | How much the character writes to the Console. See [Diagnostics](#diagnostics). |

## Common pitfalls

- The character never looks at the player and the Inspector shows **Action Needed**: Gaze cannot find the head bone. Set the model's **Rig** > **Animation Type** to **Humanoid**, or add a Character Rig (**Add Component** > **Convai** > **Embodiment** > **Character Rig**) and set **Head**; the Inspector offers **Add Character Rig** inline. No Gaze Profile is only a suggestion.
- The character looks at the wrong thing: **Who Is The Player?** is empty, so Gaze watches the Convai Manager's **Player Camera**, otherwise `Camera.main`. The Inspector prints what it resolved; tag a camera `MainCamera` or assign the field.
- The character looks past the player or stares to one side: the head bone's local forward is not the character's forward. In Edit Mode the Scene view draws the head's forward ray; **Convai** > **Gaze Editor** > **Setup** measures the angle while playing and passes under 45°.
- The head turns but the eyes never move: the rig has no eye bones and no complete `EyeLook*` set. Map the eye bones on the Character Rig, or add the blendshapes. Head-only gaze is a supported configuration.
- The character stares or looks away too much: change **Eye Contact Style**, or use the **Eye Contact**, **Liveliness** and **Head Movement** dials in the Gaze Editor rather than editing the state table.
- A chosen object is ignored: add **Add Component** > **Convai** > **Gaze** > **Target** to it and raise its priority above 10 to outrank the player, or use `GazeAt`. Under a locked mode, glances are absorbed unless you turn off **Ignore Glances While Focused** in the **Targets** tab.
- Body turns snap or never play: with Body Animation, turns use its turn-in-place clips, which need **Enable Turn In Place** and measured turn clips. Without them Gaze uses a smooth procedural turn whose fastest moment is **Fallback Turn Speed** (default 90°/s).
- The Console fills with gaze lines: **Diagnostic Detail** was raised and left there. Set it back to **Off** (**Feel** > **Advanced** in the Gaze Editor). The **Live** section keeps working.

## Working with an AI coding agent

Three Convai tools cover gaze (see [AI coding](ai-coding.md)). They share code with the Inspector
and the Gaze Editor window, so an agent and the Editor describe a character the same way.

| Tool | What it does |
|---|---|
| `Convai.DiagnoseGaze` | Why a character is or is not looking at the player: which head and eye bones resolved, whether the rig faces the right way, what it treats as the player and which setting decided that, the profile in use, the optional components, and live gaze state in Play Mode |
| `Convai.ConfigureGaze` | Adds Gaze to a character and tunes eye contact, who it watches, body turns and the optional components. Previews by default |
| `Convai.MarkGazeTarget` | Marks scene objects as worth looking at |

Configuration never creates or edits an asset: it assigns an existing Gaze Profile, or names the
menu path that creates one. A setting left out of a request is left as it was. The diagnosis's
`watches` section names which link of the player chain won, which answers most "it is looking at the
wrong thing" reports.

## Diagnostics

- Gaze ships silent: the profile's **Diagnostic Detail** (`TraceVerbosity`) is `Off`, so a
  character writes nothing to the Console during normal play. Warnings and errors (an unusable rig,
  no resolvable eye driver) ignore this setting and are always logged.
- Raise it to `State` while debugging for target changes, policy switches and body turns, `Detail`
  for arbiter scores, saccade decisions and aversion beats, or `Firehose` for throttled per-tick
  angle dumps. Every line carries target names, angles, amplitudes and durations under
  `LogCategory.Gaze`.
- The last 64 events are always kept in memory, whatever the verbosity, for the **Live** views.
- **Off Target** in the **Live** section is the angle between where the eyes point and where the
  target is. It answers "why is it not looking at me". Brief spikes during saccades and look-aways
  are normal.
- `ConvaiGazeController.CaptureSnapshot()` reports the same data (target, engagement, per-stage
  angles, eye phase, blink, body-turn status, and the transition trace) for your own runtime heads-up display (HUD).

## See also

- [Embodiment](embodiment.md): how Gaze fits with the other embodiment features.
- [Conversation flow](conversation-flow.md): the dialogue states Gaze follows.
- [Multi-character conversation](multi-character-conversation.md): rooms with several characters.
- [Actions catalog](actions-catalog.md): the ready-made gaze action behaviors.
