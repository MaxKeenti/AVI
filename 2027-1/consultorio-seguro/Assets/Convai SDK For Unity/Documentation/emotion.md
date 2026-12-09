# Emotion

Emotion gives a character facial expression and mood. The Convai service detects what each reply feels like, and the Emotion component turns that into an expression on the character's face, settling back to a resting mood between replies. Read this guide to set up, tune and debug how a character's face shows emotion, or to set a mood from game code.

## Detection mode

**Emotion Detection** on `ConvaiEmotionController` (in the Inspector, under **Advanced**) controls emotion detection entirely from Unity. This setting is the source of truth: the SDK requests detection from it when the room connects and does not consult any emotion configuration on the Convai service or the dashboard.

There are two ways to work out a character's feelings, and each gives up something the other offers.

| Mode | What it does | What it gives up |
| --- | --- | --- |
| **Responsive**: updates while the reply is spoken<br>(`EmotionDetectionMode.Responsive`, the default) | Reads each part of the reply as it arrives, matching the wording against an emotion vocabulary. The face can change several times within one reply and moves while the character is still speaking. | It matches wording rather than meaning, and the vocabulary is built on English, so a character speaking another language reads less accurately. |
| **Accurate**: one reading of the whole reply<br>(`EmotionDetectionMode.Accurate`) | Reads the finished reply together with the character's backstory and settles on one emotion for it. Because it weighs meaning rather than wording, the expression fits what was said and works well in any language. | One reading per reply instead of several, and on a long reply it arrives near the end of it. |
| **Off**: no emotional reaction<br>(`EmotionDetectionMode.Off`) | Requests no emotion detection. A character with actions can still receive an emotion along with the actions the service sends. | None |

Pick **Responsive** for English characters and short conversational turns, where the face moving in time with the reply matters most. Pick **Accurate** for characters speaking any other language, or wherever a wrong expression costs more than a late one.

A character with no enabled `ConvaiEmotionController` is treated as **Off**. Attaching the component turns emotions on in **Responsive**; removing or disabling it, or choosing **Off**, turns them off. You can tell whether a character has emotions by inspecting that one component.

The mode is read when the room connects. In roster and group rooms only the active character's mode is sent, and the service applies it to every member.

Native and WebGL builds request the same detection for a given mode. To read the mode a character requests, use `ConvaiCharacter.EmotionDetectionMode`.

## Runtime events

Each emotion from the service is published once, as `ConvaiManager.Events.OnCharacterEmotionChanged`, for every character in the room. Filter by `CharacterId` to follow one character. This raw event is a diagnostic tap; for gameplay, read the resolved emotion from `ConvaiEmotionController.Current`.

Each emotion from the service is a label, such as `Joy`, plus a scale that Unity clamps to 1 to 3 before publishing `CharacterEmotionChanged`.

### `CharacterEmotionChanged` correlation fields

`UtteranceId` is the `TurnId` of the reply the emotion belongs to: the ID on the reply's
`CharacterSpeechStateChanged` and `CharacterTurnCompleted` events and, when the SDK saw the reply's text, its
`CharacterTranscriptReceived` events. The service sends only `emotion` and `scale`, so `Timestamp` is the receive
time. The emotion controller ignores an event whose `Timestamp` is older than the last one it accepted.

An emotion that arrives after its reply was cut short (interrupted or aborted) is dropped until the character's
next reply starts, so a reply that was cut off does not change the expression afterward.

## How expression reaches the face

Expression recipes name what should move in semantic terms (`MouthSmileLeft`,
`BrowOuterUpRight` and so on) rather than naming blendshapes on one particular mesh. At runtime a curated
per-convention lookup table covering ARKit, Reallusion CC3, Reallusion CC4 Extended and MetaHuman
resolves those semantics against whichever blendshapes the character's own face has. One profile
therefore works on any supported rig with no per-character authoring.

A semantic the mesh does not provide resolves to nothing and is skipped; it is never mapped onto
some other blendshape. Rig-convention detection returns unknown rather than guessing when the
evidence is weak; for a rig matching none of the supported conventions, assign a
`CustomRigConventionMap`.

An empty recipe list uses Convai's restrained production defaults for joy, trust, sadness, anger,
fear, surprise, disgust, and anticipation, so a profile always drives a face. Use the recipe list
only for character-specific art direction.

## Presentation

Detection on the Convai service does not control how the face looks. The emotion module controls Unity presentation:

- `EmotionTaxonomyAsset` maps the service's labels and aliases to canonical labels such as `joy`, `fear`, and `anticipation`.
- `ConvaiEmotionProfile` controls smoothing, intensity offsets, and shader material-property output.
- `ConvaiEmotionController.Current` returns the composed `EmotionReading` after taxonomy resolution and profile processing.

Use `ConvaiEmotionController.Current.DominantLabel` and `Current.DominantScore` when UI should match the face. Use `ConvaiEmotionController.Current.GetScore(...)` or `Current.CopyScoresTo(...)` when you need the full composed score table.

Unknown labels from the service log a warning and fall back to neutral. Add expected labels as taxonomy aliases instead of changing the service contract.

### Choosing an emotion in the Inspector

Every setting that names an emotion is a dropdown of the emotions that character understands,
never a text box. That covers the personality's Resting Mood and per-emotion
overrides, the character's own resting-mood override and held expression, the mood after an action
succeeds or fails, expression recipes, material binding slots, the Set Mood and React behaviors, and
the per-emotion modifiers in Body Animation, Body Language and Gaze.

A stored name the vocabulary does not define stays selected and is marked
`(not in this character's vocabulary)`, so opening an Inspector never silently rewrites authored
data. You cannot type a name in by hand.

### Using your own emotions

The dropdowns are built from the character's vocabulary, so authoring your own vocabulary changes
what every one of them offers, with no code change:

1. Select **Assets** > **Create** > **Convai** > **Embodiment** > **Emotion Vocabulary**. A new asset starts as a copy of the built-in
   vocabulary, so nothing is lost by creating one.
2. Rename, remove or add entries to suit your art direction. One entry must stay marked as the
   neutral baseline. Keep the words the service sends as **Aliases** on the matching entry, so
   detection still resolves.
3. Assign the asset to the character's personality under **Emotion Vocabulary**.

Characters on a personality with no vocabulary assigned use the built-in set.

### Prosody coupling

**Prosody Coupling** on `ConvaiEmotionProfile` (0 to 1, default 0, in the Response Shaping section) makes expression a touch brighter on emphatic speech and a touch softer in quiet lulls while the character speaks. 0 turns it off.

## Material property output

`ConvaiEmotionProfile` can drive arbitrary shader float properties from composed emotion scores (blush, tear glisten, sweat sheen, or any other bring-your-own (BYO) shader effect) with zero built-in shader knowledge in the SDK. Author entries in the **Material Binding** slot list (Output Bindings section), each mapping a taxonomy **Emotion Label** to a shader **Property Name** (for example, `_EmotionBlush`) plus a **Min Value** and **Max Value** pair (defaults `0` and `1`) written at zero and full intensity.

- Targets are the rig's facial meshes, or every `SkinnedMeshRenderer` under the character root.
- Writes go through a per-renderer `MaterialPropertyBlock`, so the shared material is never changed and other systems' property-block writes survive.
- When several slots drive the same property, the strongest slot wins that frame.
- Disabling the controller or swapping profiles writes each property back to its slot's **Min Value**.
- A property missing from one material is ignored. If no target material has it, one warning names the likely typo.

```text
// BYO-shader example: drive a custom "_EmotionBlush" float on the face material from anger/
// embarrassment-adjacent labels, and a "_EmotionSweat" float from fear.
// Material Binding slots: [
//   { EmotionLabel: "anger", PropertyName: "_EmotionBlush", MinValue: 0, MaxValue: 0.6 },
//   { EmotionLabel: "fear",  PropertyName: "_EmotionSweat", MinValue: 0, MaxValue: 1 }
// ]
```

## Persona baseline

By default a character's face relaxes to true neutral between emotions from the service. `ConvaiEmotionProfile` can give a character a resting mood it settles toward instead. A "warm" character can rest on `joy` so it looks friendlier when nothing else is happening, and the mood is never reported as an active emotion:

- **Baseline Emotion Label**: canonical taxonomy label for the resting mood (for example, `joy`). Empty (the default) or `neutral` means no baseline.
- **Baseline Intensity** (`0` to `1`, default `0`): resting strength of the mood. `0` disables the resting mood entirely, and the face relaxes to true neutral between emotions.
- **Expressiveness**: a per-label score-gain table (default gain `1`, range `0` to `2`) applied to the intensities of incoming emotions from the service before smoothing, so a character can be authored to "smile readily" (`joy` gain `> 1`) or "rarely look angry" (`anger` gain `< 1`). Labels not listed default to gain `1`.

The Inspector presents these two fields as **Resting Mood**, a dropdown listing **Neutral** plus every non-neutral emotion this character's vocabulary defines, and a **Resting Mood Strength** slider (`0.05` to `1`) that appears once a mood is chosen. Picking a mood while the strength is still `0` seeds a strength that visibly lands, so you are not left with a control that looks set and does nothing.

The fastest way to get a friendly character is the **Character Type** row above these two fields: one click writes an entire coherent personality, resting mood included (see [Character types](#character-types)). If you then change a value that type owns, the row shows **Custom**, and clicking a type applies it again.

Calibrate the resting strength by eye: `0.2` is effectively invisible, `0.45` to `0.6` reads as friendly, and above `0.7` starts to read as a fixed grin. **Expressiveness** does not help here, because it applies to incoming emotions from the service only and never to the resting baseline. Neither does the profile's overall strength trim.

Resting on a non-neutral mood without also enabling **Micro Expressions Enabled** can look static, and the Inspector calls this out with an info box.

The baseline is a separate channel from the transient (service-driven) state:

- `ConvaiEmotionController.Current.DominantLabel` and `DominantScore` report only the transient state. An active baseline never appears as the dominant emotion and never leaks into downstream consumers (Body Language, Gaze) as a fake active emotion.
- `ConvaiEmotionController.Current.MoodLabel` and `MoodScore` report the persona baseline: the character's resting temperament, independent of whatever transient emotion is currently playing.

When an emotion from the service arrives it dominates the face; as it decays, the face settles to the persona baseline rather than to zero, then holds there until the next event from the service. Small movements (see [Personality behaviors](#personality-behaviors)) keep that resting face from reading as frozen.

```csharp
// EmotionReading exposes both channels side by side.
EmotionReading reading = character.GetComponentInChildren<ConvaiEmotionController>().Current;
Debug.Log($"Active: {reading.DominantLabel} ({reading.DominantScore:0.00})");
Debug.Log($"Resting mood: {reading.MoodLabel} ({reading.MoodScore:0.00})");
```

### Per-character resting mood

`ConvaiEmotionController` (not the shared Emotion Profile) exposes its own **This Character Rests At** popup, a per-character resting-mood override, so two characters sharing one `ConvaiEmotionProfile` can still rest at different moods, or one character can rest at true neutral while the personality authors a warm baseline for everyone else. The full resting-mood precedence chain, highest priority first:

| Priority | Source | Behavior |
|---|---|---|
| 1 (highest) | `SetMood()` (runtime) | Explicit runtime override; suppresses everything below it until `ClearMood()` or a session reset (see [Runtime mood control](#runtime-mood-control)). |
| 2 | **This Character Rests At** (this character, Inspector) | **(Use the profile's resting mood)** defers to row 3; the **Neutral** option (no resting mood) forces a truly neutral rest (taxonomy neutral label, `0` intensity), suppressing the personality's Persona Baseline rather than falling through to it; any other label overrides the Persona Baseline outright, at the strength set in **How Strong**. |
| 3 (lowest) | Profile Persona Baseline | `ConvaiEmotionProfile`'s **Baseline Emotion Label** and **Baseline Intensity**, shared by every character on the profile unless overridden above. |

Mood drift (see [Personality behaviors](#personality-behaviors)) tints whichever of these wins rather than replacing it.

Beneath the popup, a compact line always summarizes the effective resting mood, so you do not need to cross-reference the profile asset. For example: `This character rests at joy at 0.45.`, or `The personality's resting mood (joy at 0.55) is overridden on this character.`, or `This character is set to rest neutral, so it holds no resting mood at all.` If the label does not exist in this character's vocabulary the line says so instead of reporting a typo as though it had taken effect.

### Runtime mood control

`ConvaiEmotionController.SetMood(label, intensity, transitionSeconds = 1.5f)` and `ConvaiEmotionController.ClearMood(transitionSeconds = 1.5f)` let gameplay code change a character's resting mood at runtime, smoothly crossfading rather than snapping:

```csharp
ConvaiEmotionController controller = character.GetComponentInChildren<ConvaiEmotionController>();

// Character just received good news: ease into a happier resting mood over 2 seconds.
controller.SetMood("joy", 0.5f, transitionSeconds: 2f);

// Later, return to the authored baseline (profile Persona Baseline, or this character's own
// resting-mood override when set) over the default 1.5-second transition.
controller.ClearMood();
```

- An empty, neutral or unrecognized label, or a non-positive `intensity`, means "transition to no mood". An unrecognized label logs a warning once.
- `ClearMood` returns to the authored baseline, which is not necessarily zero. `transitionSeconds <= 0` snaps.
- Both are safe no-ops on a disabled component and never throw.
- A session reset (disconnect or error) discards a `SetMood` override.

The controller also integrates with Actions automatically. It registers an action reaction with the
character's `EmbodimentContext` (no setup required): after each
action step's outcome, it briefly nudges mood toward a configurable success and failure emotion pair
(**Mood After Actions** group on the component: **When It Succeeds**, **When It Fails**, **How Strong**,
**How Long It Lasts** and **Ease In And Out Over**; `joy` and `sadness` by default), then lets it lift off. The nudge rides on top
of the mood layer, so a gameplay `SetMood` is still there afterward. See [Performance reactions](actions-extending.md#performance-reactions).
The nudge does nothing unless the dispatcher's **Lifelike Reactions** toggle is on.

### Holding an emotion and short reactions

```csharp
public void LockEmotion(string label, float intensity = 1f, float transitionSeconds = 0f);
public void UnlockEmotion();
public void PlayEmotionBeat(string label, float intensity, float seconds);
public void StopEmotionBeat();
```

- `LockEmotion` holds the face at one emotion and ignores emotion events from the service until
  `UnlockEmotion`. `transitionSeconds = 0` snaps; a positive value eases toward the held emotion
  over roughly that long. `UnlockEmotion` lets the face relax back to neutral until the next
  event from the service.
- `PlayEmotionBeat` is a short reaction: the emotion rises on top of whatever the character feels,
  holds for `seconds`, then decays back on its own. Events from the service keep arriving underneath, and an
  active `SetMood` is untouched. `StopEmotionBeat` lets it decay now, for an interrupted reaction.
  A beat has no effect while the emotion is locked, and locking ends one in flight. The **React**
  action behavior uses it.

### Reacting to emotions from gameplay code

`ConvaiEmotionController` exposes two resolved, hysteresis-aware events so gameplay code can react
to what the character expresses or feels, without re-implementing the smoothing and hysteresis
logic itself:

```csharp
private ConvaiEmotionController _emotion;

private void OnEnable()
{
    _emotion = GetComponentInChildren<ConvaiEmotionController>();
    _emotion.DominantEmotionChanged += HandleDominantEmotionChanged;
    _emotion.MoodChanged += HandleMoodChanged;
}

private void OnDisable()
{
    _emotion.DominantEmotionChanged -= HandleDominantEmotionChanged;
    _emotion.MoodChanged -= HandleMoodChanged;
}

private void HandleDominantEmotionChanged(string label, float score) =>
    Debug.Log($"Character's expressed emotion changed to {label} @ {score:F2}");

private void HandleMoodChanged(string label, float score) =>
    Debug.Log($"Character's resting mood changed to {label} @ {score:F2}");
```

- `DominantEmotionChanged` (`Action<string, float>`) fires when `Current.DominantLabel` changes, with the label and `Current.DominantScore`.
- `MoodChanged` (`Action<string, float>`) fires when `Current.MoodLabel` changes, from the baseline taking effect, `SetMood`, `ClearMood` or mood drift.
- Both fire only on label transitions, never for score-only movement, and on the main thread after `Current` updates. A subscriber exception is caught and logged.
- This is distinct from `ConvaiManager.Events.OnCharacterEmotionChanged`, which relays the raw,
  per-character emotion packet from the service as received (before smoothing, hysteresis and the persona
  baseline are applied). Use it for logging or telemetry of what the service sent, and use
  `DominantEmotionChanged` and `MoodChanged` for reacting to what the character actually expresses.

## Personality behaviors

These behaviors are authored on the Emotion Profile, and the Emotion Editor's **Feel** mode groups them. None has a runtime API.

- Mood drift: **Mood Drift Enabled**, **Mood Drift Rate**, **Mood Recovery Rate**, **Mood Drift Max Intensity**. Sustained emotions slowly tint the resting mood, and a session reset clears it.
- Picking up other characters' moods: **Contagion Enabled**, **Contagion Strength**, **Contagion Radius**, **Contagion Max Intensity**. Needs a second character with Emotion nearby.
- Mixing emotions: **Hold Before Switching**, **Cut In If Stronger By**, **Secondary Emotion Strength**, **Most Emotions At Once**.
- Small movements: **Micro Expressions Enabled**, **Micro Expression Amplitude**, **Speech Accent Strength**, **Micro Expression Stillness**.
- Conversation-beat reactions (need small movements on): **Listening Reaction Strength**, **Thinking Reaction Strength**, **Reacting Accent Strength**, **Interrupted Flinch Strength**.
- Per-emotion timing: **Emotion Dynamics** overrides **Lerp Speed** and **Decay Speed** for chosen labels.

## Character types

Emotion offers the four shared [Character types](embodiment.md#character-types) through the Inspector's **Character Type** row, the four shipped personalities, and code. In Emotion, a type sets the resting mood, per-emotion strength, timing, mixing, small movements and conversation-beat reactions together. It never touches the vocabulary, the expression recipes, the material output or the overall strength trim.

| Character type | Shipped asset | Rests at | Reads as |
|---|---|---|---|
| Composed | `ConvaiDefault_Emotion_Composed.asset` | `trust` at `0.45` | Calm and even; small movements are on but quiet. |
| Warm | `ConvaiDefault_Emotion_Warm.asset` | `joy` at `0.55` | Smiles and trusts readily; the samples' default. |
| Energetic | `ConvaiDefault_Emotion_Energetic.asset` | `joy` at `0.6` | Every emotion amplified, fast to arrive. |
| Reserved | `ConvaiDefault_Emotion_Reserved.asset` | None | Every emotion damped (`0.7` gain), slow to arrive and let go. |

The shipped assets are under `Defaults/Embodiment/Modules/Emotion/` in the SDK root, and none names a blendshape, so each works on any supported face rig. To build one in code:

```csharp
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.Emotion.Profiles;

// Pass null for the taxonomy to use the built-in emotion vocabulary.
ConvaiEmotionProfile profile = ConvaiEmotionProfile.CreatePreset(CharacterDemeanor.Warm, taxonomy);
```

## Setting a character up

Select **Add Component** > **Convai** > **Embodiment** > **Emotion** on the character. The Inspector opens on a checklist rather than a
wall of empty fields:

| Row | What it checks |
| --- | --- |
| **Convai Character** | The component sits on (or under) a Convai character, so it can receive that character's emotions. |
| **Face** | A skinned mesh with blendshapes exists to drive. |
| **Face Rig** | Which blendshape naming convention the mesh follows, and how confident the match is. Detected, never asked. |
| **Emotion Profile** | Whether an Emotion Profile is assigned. Setup creates one. |

Pick a **Character Type** (Composed, Warm, Energetic or Reserved) and press **Set Up Emotions**.
That creates an Emotion Profile next to the character's own prefab, assigns it, and reports what it
found. Nothing else is required.

If the rig cannot be matched, setup says so and points at `CustomRigConventionMap` rather than
failing quietly. Expressions still work for whatever channels do resolve.

## The Inspector

Once set up, the Inspector carries the common path only:

- **Character Type**: four buttons. The active one is highlighted.
- **Resting Mood**: a dropdown of the emotions this character's vocabulary defines, plus a strength
  slider. Choosing a mood gives it a usable strength automatically.
- **How Strongly It Shows** and **How Quickly It Reacts**: two sliders.
- **Never Sits Perfectly Still**, **Mood Follows The Conversation**, **Shows More Than One Emotion
  At Once**: three toggles. The last one is on when **Most Emotions At Once** is above 1;
  turning it off sets that to 1, and turning it on raises 1 to 2.
- **Picks Up Other Characters' Moods**: shown as unavailable, with the reason, in a scene that has
  only one Convai character.
- **Live**: what the character is feeling, plus a **Try It** and **Stop** row for previewing an
  expression in Play Mode.
- **Advanced**: emotion detection (with what the selected mode is better at, and what it gives
  up), the Emotion Profile reference, the detected face rig, this character's own resting-mood
  override, hold-one-expression, and the post-action mood reaction.

When something is configured in a way that cannot work, the Inspector says so and offers the fix as
a button: emotions switched off while a personality is assigned, a resting mood with no strength, a
resting mood with no small movements to keep it alive, or reacting to other characters in a scene
that has none.

Everything writes to the Emotion Profile. A shipped personality is copied for this character on the
first change, and a shared one says so and changes every character using it. See
[Who owns your character's settings](embodiment.md#who-owns-your-characters-settings).

## The Emotion Editor window

Open it from **Convai** > **Emotion Editor**, or with the **Open Emotion Editor** button at the bottom of the
Inspector. The window is never a required step; the Inspector carries the common path on its own.

- **Setup**: the same **Setup Check** checklist, plus every finding with its fix.
- **Feel**: every setting, grouped into nine plain-language sections. Each setting declares which
  toggle it depends on, and is disabled rather than merely explained when that toggle is off. The
  four conversation-beat reactions sit under **Small Movements**, because the small-movement layer
  is what composes them: with it off they do nothing, whatever their strengths say.
- **Expressions**: the resolved mapping for this character's face (naming convention, confidence,
  meshes and shape counts), then the authored recipes and material effects.
- **Live**: the full picture in Play Mode: the current feeling, the resting mood, and a bar per
  emotion carrying a non-zero score. The tab stays visible outside Play Mode and shows **Not Running**.

The left pane lists every character in the open scenes with a status dot, so a scene of characters
can be swept without hunting through the Hierarchy.

### Unknown emotion validation

Every emotion label on the personality is checked against the character's vocabulary. A label that
does not resolve shows a warning that suggests the closest match, for example
`This character's vocabulary has no emotion called 'joyy' — did you mean 'joy'?`.

### Trying an expression

The Inspector's **Live** section has a preview row: an emotion dropdown, a strength slider, and
**Try It** and **Stop**. **Try It** calls the public `LockEmotion(label, strength)`; **Stop** calls
`UnlockEmotion()`, which releases the lock and clears the held target so the face relaxes instead
of staying frozen. The **Live** section appears only in Play Mode.

## Emotion Timeline window

The **Open Emotion Timeline** button in the Emotion Editor window's **Live** mode opens a profiler-style Editor window that plots a
selected character's emotion life over time: one line per taxonomy label's output score, the
resting mood score drawn as a separate emphasized line, and vertical markers wherever
`ConvaiEmotionController.DominantEmotionChanged` or `MoodChanged` fired. Pick the character from the **Character** menu
(or enable **Follow Selection**), enter Play Mode, then press **Start**. **Stop** ends the capture without discarding it; **Clear**
empties the plot. Use it to tune a character's temperament or to see why a mood feels wrong.

## Working with an AI coding agent

Four Convai tools let an AI coding agent set a character up and answer questions about it (see
[AI coding](ai-coding.md)).

| Tool | What it does |
| --- | --- |
| `Convai.ConfigureEmotion` | Adds the Emotion component, assigns a personality the project already has, and sets emotion detection and this character's own resting mood. Previews by default. |
| `Convai.DiagnoseEmotion` | Explains why a character's face is not doing anything, with the setup checklist, which settings actually show, what it rests at and which setting decided that, and the live reading in Play Mode. Read-only. |
| `Convai.InspectEmotionPersonalities` | Lists the personalities in the project, which character type each is, and which characters use it. Read-only. |
| `Convai.TuneEmotionPersonality` | Changes character type, resting mood, expression strength and speed, and the feel switches. |

The tools never create a personality from nothing and never edit a shared or shipped one in place:
tuning previews first, asks for consent, then gives the character its own copy and reports its path.
Diagnosis reports what you would see, not what is stored, and names which link of the resting-mood
chain won.

## Common pitfalls

Run `Convai.DiagnoseEmotion` when a check fails: it names the setting or the part of the rig responsible.

- The face does not move when you use **Try It** in the **Live** section: the face rig was not matched. The Console names the reason; assign a `CustomRigConventionMap` for an unsupported convention.
- Live shows an active emotion at rest: only the resting mood should be non-zero after half a minute of idling. Give the character a resting mood rather than locking an emotion.
- The resting face looks frozen: **Never Sits Perfectly Still** is off. Turn it on.
- An emotion takes over the mouth while the character talks: lip sync should keep the mouth shapes. Make sure the character has Convai Lip Sync and a Facial Composition Profile that gives the mouth to lip sync during speech.
- Emotions never arrive: the character has no enabled Emotion component, or **Emotion Detection** is **Off**. The mode is read when the room connects, so reconnect after changing it.
- A character reacting to other characters' moods does nothing: **Picks Up Other Characters' Moods** needs a second character with Emotion in the scene.

## See also

- [Embodiment](embodiment.md): how Emotion fits with the other face and body features.
- [Lip sync](lip-sync.md): the speech animation that shares the face with Emotion.
- [Conversation flow](conversation-flow.md): the dialogue states the conversation-beat reactions follow.
- [Working with events](working-with-events.md): the raw `OnCharacterEmotionChanged` event.
