# Body language

The Convai Body Language module (`Convai.Modules.BodyLanguage`, module id `convai.body-language`)
gives a Convai character conversational nonverbal direction: when to gesture, how to hold the
spine, how to breathe, how it shifts its weight while standing, and how the body participates in
listening. Body Animation moves the body; Body Language makes that movement communicate. You
author behavior in one `ConvaiBodyLanguageProfile` asset, and the single component
`ConvaiBodyLanguageController` applies it.

## What it does

Out of the box (the shipped `Natural` expressiveness preset) a character is alive by default:
it breathes, periodically shifts its weight, sways gently, gestures and pulses its posture while
speaking, leans in while listening, fidgets when idle, reacts to sudden emotion spikes with a
startle or an amused bounce, and its idle hands never sit perfectly rigid between authored
gestures. All of it composes over whatever the Animator/PlayableGraph is already playing. Body
Language never owns a clip; it only adds small, continuous swing-only deltas on top. It shares the
spine, shoulders and head with Body Animation and Gaze through one coordinated pose writer, so the
three never fight over a bone, and Gaze composes its head gestures.

One dial controls how much of this shows:

| `ExpressivenessPreset` | Reads as |
|---|---|
| `Subtle` | Minimal, understated: small amplitudes, slower cadences, and the optional behaviors (shrugs, idle hand motion) mostly or fully absent. |
| `Natural` (shipped default) | Clearly visible at a normal 2 m conversational camera distance, without reading as performative. |
| `Expressive` | Larger, more frequent, more varied motion: an animated, lively character. |
| `Theatrical` | Maximum amplitude/frequency/richness: a broad, theatrical performer. |
| `Custom` | Uses the profile's own `CustomExpressiveness` scalar (0 to 1) instead of a fixed anchor. |

## Quick start

1. Select **Add Component** > **Convai** > **Embodiment** > **Body Language** (`ConvaiBodyLanguageController`) on a
   Humanoid Convai character (the same GameObject that carries `ConvaiCharacter` /
   `EmbodimentContext`).
2. Read the Inspector's **Setup Check** card. It runs before Play and states what this rig
   offers (spine, torso, shoulders, stance, arms) and names anything that would stop the module.
3. Press Play. The character breathes at rest, shifts its weight and sways periodically, its
   posture morphs with the dialogue state and emotion, and while `Speaking`, head-beats and
   posture pulses ride the character's speech rhythm.

That is the whole setup. A profile is optional: with none assigned the module runs on built-in
defaults tuned to be visible at a normal conversational distance. Assign a
`ConvaiBodyLanguageProfile` when you want to shape the character. Drop one into the **Body Language
Profile** field, which is the first row of the Inspector's **Profile** section and always names the
asset in its header. Create one with **Assets** > **Create** > **Convai** > **Embodiment** > **Body Language
Profile**, or route one through a `ConvaiEmbodimentPreset` slot (module id `convai.body-language`).

### What the rig has to offer

The module needs a Spine bone (from the character's `StandardRigBinding`, or the Humanoid Avatar it
is built from) to do anything; a missing Spine makes it inert with one logged error, never
per-frame spam and never a throw. Everything else is optional and reported by the **Setup Check**
card, so you never have to press Play to discover what a rig cannot do:

| Bones | Present | Absent |
|---|---|---|
| Spine | Required; the module runs | Inert, with one logged error |
| Chest / UpperChest | Breath and posture distribute across the full torso | Redistributed onto Spine; the torso reads flatter |
| Shoulders (both) | Shoulder lift on inhale, shoulder tension | Both channels stay off |
| Hips | Pelvis weight shifts | No weight shifting |
| Full leg chain | Feet stay planted through a weight shift | Weight shifts run at a reduced travel so feet never slide |
| Both arms (Humanoid) | Idle hand motion, procedural gesture fallback | Both stay off; authored gestures are unaffected |

## Expressiveness dial and Character Type presets

The single **Expressiveness** dial (`Convai.Modules.BodyLanguage.ExpressivenessPreset`, see [What it does](#what-it-does), or a
`Custom` scalar) derives three gains from one resolved 0 to 1 value and applies them coherently across
the whole system:

- **Amplitude gain** scales how far everything moves; a `Subtle` character still holds its posture.
- **Frequency gain** makes beats, weight shifts, fidgets and listening tilts more frequent.
- **Richness gain** gates the optional behaviors (shrugs, hand micro-motion): none at `Subtle`, all at `Natural`.

Set it at runtime via `ConvaiBodyLanguageController.Expressiveness` (0 to 1; wins over the profile
until the next profile hot-swap) or author it on the profile. Expressiveness never scales breath
rate, which follows physiology instead of performance.

**Character Type presets** (Unity Editor only, `ConvaiBodyLanguageProfile` Inspector's **Character Type** row: **Composed**,
**Warm**, **Energetic** and **Reserved**) apply a one-shot multiplier pass over posture
bias/fidget/sway/beat-intensity/weight-shift-cadence fields onto the current asset. They are a
one-time Editor convenience, not a runtime API: applying one is an ordinary undoable asset edit,
not a live-swappable mode.

Those four are the shared [Character types](embodiment.md#character-types); applying **Warm** here
does not apply it anywhere else.

## Scripted API

Automatic direction (posture, breath, gesticulation, stance, sway, listening tilt-holds, reactions)
keeps running on its own, but a script or action behavior can also request specific nonverbal beats
and read what the body is currently doing.

```csharp
ConvaiBodyLanguageController bodyLanguage = GetComponent<ConvaiBodyLanguageController>();

// Scripted one-shot head gesture:
HeadGestureHandle nod = bodyLanguage.Nod(HeadGestureKind.Nod, intensity: 1f);
await nod.Completion;                  // completes when the program ends

// Scripted semantic gesture cue, with priority over automatic gesticulation:
bool accepted = bodyLanguage.PulseGesture(new GestureCue(GestureCueKind.Affirmative));

// Fire-and-forget one-shot reaction (no handle):
bodyLanguage.TriggerReaction(ReactionKind.AmusementBounce);

bodyLanguage.ClearScriptedOverrides();  // hand the head-gesture channel back to the automatic directors
```

**`Nod(HeadGestureKind kind, float intensity = 1f)`** requests a scripted one-shot head gesture
(`HeadGestureKind.Nod`/`Shake`/`Tilt`) at `intensity` (0 to 1, scales amplitude), sharing the same
single active/pending slot as the automatic co-speech beat and listening tilt-hold. It returns a
`HeadGestureHandle` whose `Completion` resolves when the program ends, whether naturally, superseded, or
cleared via `ClearScriptedOverrides()`. A refused request (the slot already occupied twice over),
or a call on a controller that cannot tick (disabled, not playing, inert from a missing rig, or
without an effective profile), returns an already-completed handle with `IsActive == false`. It
never returns `null`, never throws, and never hangs an `await`.

**`PulseGesture(GestureCue cue)`** requests a scripted semantic gesture cue routed through the
Body Animation gesture performer, with priority over automatic gesticulation. Dispatch
is synchronous, so it returns the dispatch outcome: `true` when the performer accepted the cue,
`false` when it was refused and substituted by a head-beat and posture pulse, or when the controller
cannot tick. It does not track the resulting clip through to its visual end. Never throws.

**`TriggerReaction(ReactionKind kind, float intensity = 1f)`** plays a one-shot reaction and returns no handle, since
every reaction lasts well under 2 s. It is a silent no-op on a controller that cannot tick.

| `ReactionKind` | Motion |
|---|---|
| `SurpriseFlinch` | Spine briefly straightens, shoulders jump. Also fires on its own on a sudden surprise. |
| `AmusementBounce` | Light amused chest bounce. Also fires on its own on a sudden joy. |
| `CatchBreath` | A quick, sharp intake. |
| `Sigh` | A long, deep, slow breath. |

**React To Sudden Emotion** gates the flinch and bounce; the breath toggles gate the other two.

**`Expressiveness`** (0 to 1, get/set): see [Expressiveness dial and Character Type presets](#expressiveness-dial-and-character-type-presets).

**`ClearScriptedOverrides()`** completes every outstanding `Nod` handle so an
awaiting caller unblocks, and hands the head-gesture channel back to the automatic directors.
Autonomous programs already in flight (a co-speech beat, a listening tilt-hold) are left running;
only the controller's own tracked scripted requests are canceled. It is idempotent and safe to call when
nothing is active.

`HeadGestureHandle` mirrors the Gaze module's `GazeHandle` recipe: `IsActive`, an awaitable
`Completion`, and an idempotent `Release()` that never throws on double release.

**Actions integration**: the controller registers an internal action-performance reactor on
the character's `EmbodimentContext` (no setup required) that requests a subtle acknowledgment
`Nod` when a `ConvaiActionDispatcher` starts a batch (see [Performance reactions](actions-extending.md#performance-reactions)).
No-op unless the dispatcher's **Lifelike Reactions** toggle is on.

**`Current`** on `ConvaiBodyLanguageController` is the read-model for "what the character is nonverbally doing right
now": dialogue state, posture openness/lean/tension, normalized breath phase, current gesture
suppression, whether a scripted head gesture is active (and which kind), the last gesture cue kind
attempted, the current lateral weight-shift, the resolved expressiveness, and the active reaction
kind. It is read-only telemetry for UI/analytics. Drive the body through `Nod`/`PulseGesture`/
`TriggerReaction` above, never by constructing a reading.

## Degradation matrix

| Missing / event | Behavior |
|---|---|
| Body Animation module (no gesture performer) | Semantic cues always refused (substituted by a head-beat/posture-pulse); suppression reads as `None`. |
| Gaze module (or disabled) | With no head-gesture consumer, Body Language self-actuates Neck/Head directly, within the same ±12° pitch/yaw and ±8° roll limits Gaze receives; torso-aim writes never happen (Gaze owns that entry); the listening tilt-hold's gaze-aversion gate always reads "not averting". |
| Voice level (muted, volume 0, or not measurable) | Fast channel falls back to the statistical cadence (state-gated, randomized, clearly slower). |
| UpperChest / Chest bones | Posture/breath redistribute across the surviving spine chain. |
| Shoulders | Tension channel disabled; the rest of the chain stays intact. |
| Hips (no pelvis bone) | Weight-shift program produces no pelvis motion (its spine counter-curve and sway still run). |
| Full leg chain (or **Keep Feet Planted** off) | Weight-shift pelvis travel auto-caps to a small skinning-safe offset instead of using the leg-IK re-pin. |
| Emotion module | Neutral (identity) modulation (no bias, ×1 scales); reactions never autonomously spike. |
| No exertion signal (no Body Animation module, or its **Share Physical Effort** is off) | Exertion rate/depth multipliers resolve to `1` (no-op); breathing unaffected by locomotion effort. |
| Controller disabled at runtime | Deltas fade out (or, on disable, restore instantly), never with a residual-pose snap. |
| Profile hot-swap | Policy re-resolves without a posture pop; the `Expressiveness` runtime override resets to the new profile's resolved value. |

Every row above logs once at `State` trace verbosity, never per frame.

## Watching it run

Select the character while the scene is playing. The Body Language component's Inspector adds a
**Live** section: whether the module is **Live** or **Inactive**, the dialogue state and profile in force, what
the rig resolved, the per-state policy currently in effect, posture as target and current values, the breath
phase and rate, which other Convai modules are sharing this body and what they are taking, and the
tail of the trace.

Before you press Play, the same Inspector's **Setup Check** card states what this rig can and
cannot do. A blocker gets one named cause with a button that fixes it, and an optional row (no
shoulders, no hips) says plainly which behavior is unavailable rather than coloring a legitimate rig
as a fault.

Set the profile's **Trace Verbosity** (`Off / State / Detail / Firehose`) for the Console side:
transitions, cue verdicts and degradations log under `LogCategory.BodyLanguage`, which the Convai
logging settings can raise or silence per category.

For your own overlays, `ConvaiBodyLanguageController.CaptureSnapshot()` returns everything
the Inspector draws and more: the live policy, posture and breath targets versus current values,
head-gesture state, the gesticulation, listening and fidget readouts, stance and sway samples,
motion-budget occupancy, reaction envelope values, and the resolved expressiveness with its three
derived gains.

The snapshot also carries a **motion meter**: alongside each channel's rotation it reports the
approximate linear travel at the sternum, `cm = tan(degrees) * SternumLeverMeters`, where
`SternumLeverMeters` approximates the lever arm from the spine base to the sternum that the
compositor resolves at bind time. It is not an anatomical measurement; it exists so a fraction-of-a-degree swing is legible as
"how far did the torso actually move" without a Scene view ruler.

## Common pitfalls

| Symptom | Likely cause | Fix |
|---|---|---|
| The controller is inert: nothing moves at all | No Spine bone resolved: the rig is not Humanoid, or the spine chain is not mapped in the Animator's Avatar. The controller logs one error via `ConvaiLogger` (`LogCategory.BodyLanguage`) and goes inert rather than throwing or spamming. | Confirm the character's Animator has a valid Humanoid Avatar with the spine chain mapped. Check the Console for `[ConvaiBodyLanguageController] The Character Rig has no Spine bone`. |
| No visible effect during conversation | In rough order of likelihood: (a) **Expressiveness** is `Subtle`; (b) the profile's amplitude fields are set very low; (c) **Let Emotion Shape The Body** is off on this profile; (d) another module is holding the pose (see the row below). | Press Play and read the component's **Posture** card, which shows each target beside its current value. If the target never moves off near-zero, the state policy and emotion are not reaching the directors; check the profile's **States** section. If the target moves but current does not follow, read **Master Weight**: `0` means it has not ramped in yet, or the rig did not bind. Or ask an assistant to run `Convai.DiagnoseBodyLanguage`, which orders the same causes for you. |
| No weight shifts or sway | **Shift Weight While Standing** / **Sway On The Spot** are off; or the state is Reacting, Interrupted or Settling, where weight shifts deliberately do not schedule; or another module is holding the pose. A rig with no hips also produces no weight shifts; that is a rig limit, not a fault. | Check the profile's **Stance & Sway** section, then the component's **Sharing This Body** card, which names every module sharing this body and what each one changes, before you press Play. |
| Something else is moving this character and you cannot tell which | Body Language shares the spine, shoulders and head with Body Animation and Gaze. When Body Animation plays a walk or a full-body action it takes the body back for the duration; when Gaze is present it composes the head gestures rather than Body Language self-actuating them. Both are deliberate hand-offs, not faults. | The component's **Sharing This Body** card names every module sharing this body and what each one changes, before you press Play. While playing, the **Live** section adds what is happening at this instant: **Body Shared With** says whether anything is currently reducing the motion and by how much, and **Head Moved By** says whether Gaze or Body Language itself is moving the head. **Posture Kept While Sharing**, in the profile's **Gesticulation** section, sets how much posture survives a reduction. |
| Body Language reports a misplaced component | The component sits outside the character: without a Convai Character or Embodiment Context on the same GameObject or a parent it switches itself off. | Move it onto the GameObject with `ConvaiCharacter`. The **Convai Character** row in **Setup Check** offers **Add Convai Character** if this GameObject should be the character root. |
| The character moves far less than expected | **Expressiveness** is **Subtle**; an authored talk clip or a walk owns the upper body (`UpperBody` suppression reduces posture on purpose, while head beats and breathing do not); or optional bones are missing (no shoulders means no breath lift; no full leg chain means smaller weight shifts). | Read **Setup Check** for the rig's capabilities, and raise **Expressiveness** to **Natural** or higher. See [Degradation matrix](#degradation-matrix). |
| The Console fills with body language lines | **Trace Verbosity** was raised and left there. | Set it back to **Off** in the profile's **Diagnostics** section. Warnings, errors and the Inspector's live readout keep working. |

**WebGL and IL2CPP:** the module is fully synchronous and uses no reflection, so it runs on WebGL's
single-threaded runtime and needs no `link.xml` entry. The **Nod Or Shake Head** action behavior is kept
by the scene or prefab reference that binds it.

## Working with an AI coding agent

Three Convai tools (see [AI coding](ai-coding.md)) give an agent
the same view of this module that the Inspector has. They read and assign; they never
create or edit a Body Language Profile.

| Tool | What it does |
|---|---|
| `Convai.ConfigureBodyLanguage` | Adds the component to a named character and gives it a personality that already exists in the project. Previews by default. Refuses a rig it cannot run on rather than adding something inert. |
| `Convai.DiagnoseBodyLanguage` | Answers "why is this character not moving?": what the rig offers, which personality tunes it and which behaviors that personality switches off, which other Convai modules share the body and what each one changes, and, in Play Mode, the live posture, breathing, weight shifts and gesture suppression. Read-only. |
| `Convai.InspectBodyLanguagePersonalities` | Lists the Body Language Profiles in the project, what each one's expressiveness is, which behaviors it switches off, and which characters already use it. Read-only. |

Diagnosis is the one to reach for first. Because this module shares the spine, shoulders and head
with Body Animation and Gaze, the most common reason a character looks still is
`Subtle` expressiveness, a master toggle off, a rig with no hips, or another module
holding the pose, not a fault in this module. The diagnosis names which, in the labels the Inspector shows.

Every amplitude, cadence and toggle lives on the profile asset and is edited there in the Inspector.

## Profile reference

### Expressiveness

| Field | Default | Range | Controls |
|---|---|---|---|
| **Expressiveness Preset** | Natural | Subtle/Natural/Expressive/Theatrical/Custom | The single dial; see [Expressiveness dial and Character Type presets](#expressiveness-dial-and-character-type-presets). |
| **Custom Expressiveness** | 0.5 | 0 to 1 | Used only when the preset is Custom. |

### Posture

| Field | Default | Range | Controls |
|---|---|---|---|
| **Openness Range** / **Lean Range** / **Shoulder Tension Range** | 14° / 12° / 8° | 1 to 30° | Spine/shoulder rotation a full ±1 posture bias maps to. |
| **Posture Responsiveness** | 4 | 0.5 to 20 | Posture spring settle speed. |
| **Posture Speed Limit** | 90°/s | 10 to 720°/s | Hard angular speed clamp for the posture spring. |
| **Posture Settle Time (s)** | 1.5 s | 0.1 to 10 s | Time constant the posture target slews toward a new goal over. |
| **Posture Fade Time (s)** | 0.6 s | 0.05 to 5 s | Fade time for the posture/breath master weight (enable/disable/suppression). |
| **Weight-Shift Range** | 5° | 1 to 15° | Spine rotation a full ±1 fidget/thinking lateral target maps to. |

### Stance and sway

| Field | Controls |
|---|---|
| **Shift Weight While Standing** | Master toggle for the pelvis weight-shift program. |
| **Time Between Weight Shifts (s)** / **Weight-Shift Timing Variance (s)** | Mean/jitter for the time between shifts. |
| **Weight-Shift Duration (s)** | How long a shift takes to settle into its new target. |
| **Weight-Shift Travel** | Lateral pelvis travel at a full shift (**Keep Feet Planted** recommended above about 4 cm). |
| **Hip Hike** / **Hip Turn** | Pelvis obliquity and yaw at a full shift. |
| **Keep Feet Planted** | Re-pins the feet via internal two-bone inverse kinematics (IK); auto-inactive without a full leg chain. |
| **Sway On The Spot** | Master toggle for the continuous postural sway. |
| **Sway Range** | Spine rotation a full ±1 sway sample maps to; kept sub-degree by default. |

### Idle presence

| Field | Default | Controls |
|---|---|---|
| **Vary Over Long Idles** | on | Master toggle for the multi-minute idle drift on breath depth/sway/fidget cadence. |
| **Scale With Camera Distance** | on | Master toggle for the camera-distance micro-motion amplitude scale. |

### Breathing

Breathing rate and depth per dialogue state come from the profile's **States** table (**Breaths Per
Minute**, **Breath Depth**, **Breath Unevenness**). These fields shape how much of that breath shows.

| Field | Controls |
|---|---|
| **Chest Expansion** | Chest/upper-chest expansion a full-depth inhale maps to. |
| **Shoulder Lift** | Shoulder lift a full-depth inhale maps to. |
| **Blend With Clip Breathing** | Ducks procedural depth against baked idle-clip breathing. |
| **Keep Head Level** | How level the head stays against breathing chest motion, 0 to 1. |
| **Catch Breath If Interrupted** / **Sigh When Settling** / **Inhale Before Speaking** | Toggles for the catch-breath on interruption, the sigh when settling and the inhale before speaking. |
| **Breathe Faster When Exerted** | Additional breathing-rate multiplier at full locomotion exertion. Default 0.4, range 0 to 1.5. Requires the Body Animation exertion signal; harmless no-op otherwise. |
| **Breathe Deeper When Exerted** | Additional breathing-depth multiplier at full locomotion exertion. Default 0.5, range 0 to 1.5. Requires the Body Animation exertion signal; harmless no-op otherwise. |

### Gesticulation

| Field | Controls |
|---|---|
| **Min Time Between Accents (s)** / **Accent Timing Variance (s)** | Minimum gap between fast-channel beats, and its jitter. |
| **Head Accent Strength** | Amplitude scale for the fast-channel head-beat. |
| **Posture Accent Strength** / **Accent Rise Time (s)** / **Accent Fall Time (s)** | How much the posture pulse adds and how it rises/decays. |
| **Speech Energy Sensitivity** | Multiplies a speech pulse's strength before it scales beat/pulse amplitude. |
| **Fallback Accent Interval (s)** / **Fallback Accent Variance (s)** | Mean/jitter for the no-provider fallback cadence. |
| **Posture Kept While Sharing** | Retained posture weight fraction when the talk overlay fully occupies the upper body; also scales the posture pulse under `UpperBody` suppression. Breathing stays at full weight regardless. |
| **Min Time Between Gestures (s)** | Minimum gap between semantic cue emissions. |
| **Shrug Size** | Peak shoulder lift of the procedural one-shot shrug. |
| **Move Hands While Idle** | Master toggle for idle wrist/finger micro-motion. |
| **Finger Motion** / **Wrist Motion** | Peak amplitude of the hand micro-life at full weight. |
| **Gesture Without Clips** / **Procedural Gesture Size** | Toggle and rotation scale for the procedural gesture fallback. |

### Listening and fidgets

| Field | Controls |
|---|---|
| **Weight-Shift Range** | Spine rotation a full ±1 fidget/thinking lateral target maps to. |
| **Time Between Fidgets (s)** / **Fidget Ease Time (s)** / **Fidget Hold Time (s)** | Mean seconds between fidget cycles, ease-in/out duration, and hold duration. |
| **Time Between Listening Tilts (s)** | Mean seconds between listening tilt-hold head gestures. |
| **Listening Tilt Strength** | Amplitude (0 to 1) of the listening tilt-hold. |

### Reactions

| Field | Controls |
|---|---|
| **React To Sudden Emotion** | Master toggle for both autonomous and scripted flinch/bounce. |
| **Flinch Size** | Spine/shoulder rotation a full-intensity startle flinch reaches. |
| **Amused Bounce Size** | Chest rotation a full-intensity amused bounce reaches. |

### Head gestures

| Field | Default | Range | Controls |
|---|---|---|---|
| **Nod Size** | 8° | 1 to 15° | Peak pitch a full-intensity Nod reaches. |
| **Shake Size** | 9° | 1 to 15° | Peak yaw a full-intensity Shake reaches. |
| **Tilt Size** | 6° | 1 to 15° | Peak roll a full-intensity Tilt reaches. |
| **Time Between Head Gestures (s)** / **Head Gesture Timing Variance (s)** | 0.6 s / 0.25 s | 0 to 5 s / 0 to 2 s | Minimum gap (and jitter) between head gestures. |

Every head gesture is limited to ±12° pitch/yaw and ±8° roll before Gaze or Body Language applies
it, so Nod and Shake sizes above 12° and Tilt sizes above 8° reach those limits.

### Emotion

| Field | Default | Controls |
|---|---|---|
| **Let Emotion Shape The Body** | on | Master toggle for emotion biasing of posture, gestures and breathing. |
| **Per-Emotion Adjustments** | hand-tuned big-six + neutral | Per-label openness/lean/shoulder-tension bias and gesture/breathing scales. |
| **Estimate Unlisted Emotions** | on | Derives a fallback modifier for labels not in the table. |

### Signals

Speech-pulse analyzer tuning: **Energy Rise Smoothing (s)**, **Energy Fall Smoothing (s)**, **Background
Level Window (s)**, **Speech Start Threshold**, **Speech End Threshold**, **Emphasis Sensitivity**,
**Min Time Between Pulses (s)** and **Continuous Speech Heartbeat (s)**. Rarely needs tuning per
character.

### Diagnostics

| Field | Default | Controls |
|---|---|---|
| **Trace Verbosity** | Off | `Off/State/Detail/Firehose` diagnostics gate. |

## Samples

The default Body Language profile is under `Defaults/Embodiment/Modules/BodyLanguage/` and is
routed through the standard `ConvaiEmbodimentPreset` slot (module id `convai.body-language`). A character built from a preset picks up the
module with no extra wiring.

A shipped profile is copied for your character on the first change, and a shared one says how many
characters it affects. See [Who owns your character's settings](embodiment.md#who-owns-your-characters-settings).

## See also

- [Embodiment](embodiment.md): how Body Language fits with the other embodiment features.
- [Body animation](body-animation.md): the authored animation Body Language layers onto.
- [Gaze](gaze.md): head and eye movement that composes Body Language's head gestures.
- [Emotion](emotion.md): the emotions that shape posture and breathing.
