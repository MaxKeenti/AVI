# Embodiment

Embodiment is Convai's name for the features that give a character a body and a face: where it
looks, what it feels, how it moves, and how it holds itself. They are separate, optional components
that cooperate, so add the ones you want and leave the rest out.

| Feature | Component | What it does |
|---|---|---|
| [Conversation flow](conversation-flow.md) | `ConvaiConversationFlowController` | Tracks whether the character is idle, listening, thinking or talking. Most other features read this. |
| [Gaze](gaze.md) | `ConvaiGazeController` | Where the character looks: eye contact, glances, attention. |
| [Emotion](emotion.md) | `ConvaiEmotionController` | Facial expression and mood. |
| [Body animation](body-animation.md) | `ConvaiBodyAnimationController` | Gestures, idles and walking, played from an animation set. |
| [Body language](body-language.md) | `ConvaiBodyLanguageController` | Posture, breathing and small movements that keep the body alive. |
| [Lip sync](lip-sync.md) | `ConvaiLipSyncComponent` | Mouth shapes that follow the character's voice. |

The first five live under **Add Component** > **Convai** > **Embodiment**; Convai Lip Sync is under
**Add Component** > **Convai** > **Lip Sync**. The Embodiment menu also has four supporting entries:
**Character Rig** and **Preset** (both below), **NavMesh Locomotion** for characters that walk a
navigation mesh, and **Travel Intent** for telling the character where a journey is heading.

## Getting a character working

Add **Convai Character**, then add the features you want. Convai works out everything else.

1. Add **Convai Character** to your model's root.
2. Add the features you want from **Add Component** > **Convai** > **Embodiment**.
3. Open **Convai** > **Embodiment Editor** and press **Set Up This Character**.

The third step is optional (the character works without it), but it is how you see what Convai
worked out, which matters when something looks wrong.

### What Convai adds for you

When a feature starts, it needs a few pieces of shared infrastructure. Convai adds them
automatically:

- Embodiment Context (`EmbodimentContext`): the switchboard the features use to find each
  other and the character's rig. It is added silently, because it is created the moment any feature
  resolves itself, which is before there is a session to log to.
- Character Rig (`StandardRigBinding`): works out which bones are the head, spine and limbs,
  and which meshes carry face blendshapes, for Humanoid, ARKit, CC3/CC4 and other common rigs.
- Per-frame scheduling and coordination for the face, so two features never write the same
  blendshape.

These are ordinary components. You can select them in the Hierarchy, read what they resolved, and
see them change when the rig changes. They are deliberately left visible, because you cannot debug a
component you cannot see.

## When something looks wrong

Open **Convai** > **Embodiment Editor**. The window has three tabs: **Setup**, **Presets** and **Live**.

**Setup** reports, in plain language:

- Whether the model's rig is Humanoid (head and eye aiming need it).
- Which face-blendshape convention was detected and how confident that detection was.
- Which bones resolved and what each missing one costs you, before Play Mode too.
- Whether the head bone faces the character's forward (gaze needs local +Z forward and +Y up).
- Which features are on the character and which are not. **Add** sets a feature up the same way
  its own setup does, so Gaze arrives with its recommended extras.

A low-confidence face rig is the usual cause of "expression does nothing". Set the convention
yourself in **Rig Type** on the Character Rig component, or supply a **Custom Rig Convention Map**.

**Presets** lists the preset assets in the project and whether each one is valid. **Live**, in Play
Mode, shows the character's conversation state and its current emotion scores.

### If a component says it is not on a Convai character

A feature that needs the embodiment context but cannot find one disables itself and logs:

```text
[<ComponentType>] '<object name>' is not on a Convai character, so it has nothing to drive. Move
this component onto the object with the Convai Character component (or one of its children).
```

Move the component onto the same GameObject as Convai Character, or onto one of its children,
and re-enable it.

### When a rig is missing a bone or a blendshape

Open the **Character Rig** component on your character. Something that needs a bone Convai could not
resolve logs, once:

```text
[<object name>] This rig has no '<bone>' bone, so anything that needs it stays inactive. Assign
it under Custom Rig Setup on the Character Rig component, or use a rig whose humanoid avatar maps
that bone.
```

Fix it under the **Custom Rig Setup** section on **Character Rig**: assign the transform
that plays that role on your rig (for example, Hips, Head, or Left Upper Arm) into the matching
override field.

Blendshapes that features need but Convai could not find on any mesh are logged together in one warning:

```text
[<object name>] Missing blendshapes (<count>): <blendshapes>. Features that drive these shapes
stay inactive. Add them to the face mesh, or map their actual names under Custom Rig Convention Map.
```

Fix it either by adding the blendshape to your face mesh under the name Convai expects, or by
assigning a `CustomRigConventionMap` asset (**Assets** > **Create** > **Convai** > **Embodiment** > **Custom Rig
Convention Map**) to the **Custom Rig Convention Map** field on **Character Rig**, and mapping the
semantic name to whatever your rig calls it.

The bone message is logged once per bone, and the blendshape message again only when the set of
missing blendshapes changes, so neither repeats every frame. Fix the mapping and it resolves normally without needing to re-enable anything.

## Controlling features from code

Each feature is a component, so you reach it the way you reach any Unity component, with no facade
to learn:

```csharp
GetComponent<ConvaiGazeController>()?.GlanceAt(door, 1.5f);
GetComponent<ConvaiEmotionController>()?.SetMood("curious", 0.7f);
```

Every feature degrades gracefully when a peer is absent. Gaze with no Emotion still looks around;
Body Language with no Body Animation still breathes. You never have to add a feature to make another
one work.

## Presets: one asset for a character's whole personality

A *preset* hands one settings asset to each feature in a single step. Presets are optional: each
feature also reads the profile assigned on its own component.

1. Create one with **Assets** > **Create** > **Convai** > **Embodiment** > **Preset**.
2. Add a row per feature. The feature is a dropdown, and its settings slot only offers assets
   that feature accepts, so you cannot mistype an ID or assign the wrong kind of asset.
3. Add the Preset component (`ConvaiEmbodimentPresetBinding`) to your character from **Add Component** >
   **Convai** > **Embodiment** > **Preset**, and assign the preset in the **Preset** slot.

The binding applies the preset's rows to each feature on the character as that feature enables, so
a feature on an inactive object gets the preset when it is switched on. By default (**Preserve
Missing Slots** on), a feature with no matching row keeps whatever profile is already assigned on
its own component instead of having it cleared.

The preset's Inspector has a **Setup Check** section that reports anything wrong, with a one-click fix
for each. A **Preset Library** (**Assets** > **Create** > **Convai** > **Embodiment** > **Preset Library**) is an
optional collection you can look up and swap by ID at runtime through `ApplyPresetById`, for
characters that change persona mid-session.

## Each feature's settings asset

Every feature runs without one. A settings asset shapes how a character behaves and is not needed to
turn a feature on. Leave the slot empty and the feature uses built-in defaults tuned to look right.

| Feature | Settings asset | Create it with |
|---|---|---|
| Conversation Flow | `ConvaiConversationFlowProfile` | **Assets** > **Create** > **Convai** > **Embodiment** > **Conversation Flow Profile** |
| Gaze | `ConvaiGazeProfile` | **Assets** > **Create** > **Convai** > **Embodiment** > **Gaze Profile** |
| Emotion | `ConvaiEmotionProfile` | **Assets** > **Create** > **Convai** > **Embodiment** > **Emotion Profile** |
| Body Animation | `ConvaiBodyAnimationProfile` (bundles a Set and a Config) | **Assets** > **Create** > **Convai** > **Embodiment** > **Body Animation Profile** |
| Body Language | `ConvaiBodyLanguageProfile` | **Assets** > **Create** > **Convai** > **Embodiment** > **Body Language Profile** |
| (shared) Facial composition | `ConvaiFacialCompositionProfile` | **Assets** > **Create** > **Convai** > **Embodiment** > **Facial Composition Profile** |
| Lip Sync (map, not a preset slot) | `ConvaiLipSyncMapAsset` | **Assets** > **Create** > **Convai** > **Lip Sync** > **Lip Sync Map** |

Assign one on the feature's own component, or route it through a preset row (above). One asset can
be shared by any number of characters that should behave alike; each is a plain ScriptableObject, so
it is diffable, reviewable and safe to hand-edit.

### Facial Composition Profile

This asset belongs to no single feature. It settles the one question Emotion and lip sync both have a
claim on: when a character is speaking and smiling, how much of the mouth belongs to each of them.

Blendshapes are sorted into regions (Mouth, Brow, Eye, Cheek, Jaw) by name patterns, and each region
says how the Emotion, LipSync and Custom layers mix, separately for while the character is idle and
while it is speaking. The shipped defaults give the mouth almost entirely to LipSync during speech
while the brow stays with Emotion, which is what reading a speaking face expects.

Patterns match ignoring case and word separators, so the shipped set covers every common naming
style without editing: `Jaw_Open` matches Character Creator's `Jaw_Open`, ARKit's `jawOpen` and
`Jaw Open` alike, and `Eye_Blink` matches `eyeBlinkLeft`.

You rarely need to author one. With no profile assigned the runtime builds the built-in default
itself, so there is nothing to import and nothing that can go missing from a build. Author one when
a rig names its blendshapes unusually, or when you want a different balance during speech.

The hand-back at the end of speech has its own timing. Lip sync lets go of the mouth over **Speech
Ramp Down Duration** (default 0.4 s), but the emotion expression returns to full strength over the longer
**Emotion Return Duration** (default 1.2 s), easing in at both ends. The longer return keeps an expression with an
open-jaw component (surprise carries one) from snapping the character's mouth open the instant it
finishes a sentence; the expression settles back the way a face relaxes after talking.

## Who owns your character's settings

Every settings asset is either yours or the SDK's, and the Editor treats the two
differently.

### Settings the SDK ships

Some assets live inside the SDK root. In an Asset Store install they can be edited, but the next
Convai update replaces anything you change. In a UPM install they cannot be edited, because the package
is read-only. You never have to think about this on a character: the moment
you change any control, the SDK copies the settings into your project, points the character at the
copy, applies your change there, and tells you what it created with a **Show Me** link. Nothing is
asked of you first and nothing is lost.

The copy lands beside the character's own prefab when it has one, and otherwise in
`Assets/Convai/<Module>/`.

You see a read-only notice only if you open one of these assets on its own in the Project
window. There is no character to copy it for in that case, so the controls are disabled and the
notice offers **Create A Project Copy** instead.

### Settings shared with other characters

An asset in your own project can be used by several
characters at once. That is often deliberate (one personality for a whole crowd), so the Editor
does not interfere: it names how many characters are affected (`Shared By 4 Characters`) and leaves
the controls working. If you want this character to differ, **Make Unique For This Character** gives
it a private copy and leaves the others exactly as they were.

For Body Animation, the copy is carried by a new profile for that character, since the profile is
where the controller reads its config. The shared profile is never changed.

## Character types

Gaze, Emotion, Body Animation and Body Language each offer the same four Character Types in a
**Character Type** row on their Inspector. The names come from `CharacterDemeanor`
(`Convai.Domain.Embodiment.Semantics`), so **Warm** means the same kind of character in every
feature.

| Character Type | Reads as |
|---|---|
| **Composed** | Receptionist, clerk, guide. Calm, even and deliberate. |
| **Warm** | Approachable and readable at a glance. The default personality. |
| **Energetic** | Host, tour guide, streamer. Big, fast and lively. |
| **Reserved** | Guard, officiant. Shows as little as possible. |

Only the names are shared. Each feature applies a type in its own terms, writing its own settings,
and applying **Warm** on one feature does not apply it anywhere else. Applying a type is an
ordinary undoable edit, and every value it sets stays editable afterward. Each feature's page lists
what its types change.

## Adding your own feature

The extension points, in the order you are likely to need them:

**Tick in the right order.** Implement `IEmbodimentTickable` and register it on the character's
context, so your writes land in a defined place relative to Convai's instead of wherever Unity's
`Update` order happens to put them:

```csharp
using Convai.Runtime.Embodiment;
using UnityEngine;

public sealed class MyFeature : MonoBehaviour, IEmbodimentTickable
{
    private EmbodimentContext _context;

    public EmbodimentTickPhase Phase => EmbodimentTickPhase.Expression;
    public int TickOrder => 100;   // lower ticks earlier within the phase

    private void OnEnable()
    {
        if (EmbodimentContext.TryResolveFor(this, out _context))
            _context.RegisterTickable(this);
    }

    private void OnDisable() => _context?.UnregisterTickable(this);

    public void EmbodimentTick(float deltaTime)
    {
        // Your per-frame work.
    }
}
```

`Phase` runs Cognition, then Expression, both from `Update`: decide, then actuate. A write that must
land on top of the Animator pose belongs in your component's own `LateUpdate`. `TickOrder` is
how you declare your position within a phase. Registration order plays no part, so reparenting your
component cannot change who writes first.

The built-in tickables declare these orders. Pick a value between two of them to run between them;
the default of `0` runs before every built-in in the phase.

| Phase | `TickOrder` | Tickable |
|---|---|---|
| Cognition | 10 | `ConvaiNavMeshLocomotion` (arrival, turning, travel push) |
| Cognition | 20 | `ConvaiTravelIntent` |
| Cognition | 30 | `PlayerAttentionSensor` |
| Cognition | 40 | `GazeJointAttention` |
| Cognition | 50 | `GazeReferentialGlances` |
| Cognition | 60 | Speech energy from the character's voice level (internal) |
| Cognition | 70 | Speech pulses (onset, emphasis, sustain, release) from that energy (internal) |
| Cognition | 100 | `ConvaiConversationFlowController` |
| Cognition | 300 | `ConvaiEmotionController` |
| Cognition | 400 | `ConvaiBodyLanguageController` |
| Cognition | 500 | `ConvaiGazeController` |
| Cognition | 600 | `GazeDynamicContextBridge` |
| Expression | 400 | `ConvaiBodyAnimationController` |

Register in `OnEnable` and pair it with `UnregisterTickable` in `OnDisable`. Registering the same
instance twice is a no-op. Outside Play Mode there is no scheduler yet and `RegisterTickable`
returns `false`. That is the normal answer and does not signal an error, and a caller that ignores
the result behaves correctly. A module derived from `ConvaiCharacterModule<TProfile>` that implements
`IEmbodimentTickable` is registered and unregistered by the base class, so it needs neither call.

**Read the rig semantically.** `IStandardRigBinding` gives you "the head bone" and "the jaw-open
blendshape" without caring whether the character is ARKit, CC3, CC4 or MetaHuman. Reach it from
`EmbodimentContext.RigBinding`, and re-resolve what you cached when `RigBindingChanged` fires.

**Writing to the face** is not an extension point. The facial compositor is internal, and the
supported way to put an expression on a character is the Emotion feature and its profile, not a
custom layer. If you write blendshapes yourself, write them on a mesh Convai does not drive.

Cross-feature contracts (how Gaze tells Body Animation to turn, how Emotion publishes its state)
are `internal` to the package, along with the context's underlying service registry. They are not a
published extension point: a customer project cannot implement or consume them, and they are free to
change between releases without a migration note. The components and their profiles do not.

## Requirements

- A Humanoid rig for head/eye aiming and posture. A Generic rig still gets emotion and lip sync
  if the face has blendshapes.
- Face blendshapes on the head mesh for expression and lip sync.
- An Animator for Body Animation.

Nothing here needs a package dependency beyond what the SDK already ships.

## Common pitfalls

- A feature disables itself and says it is not on a Convai character: it sits outside the character. Move it onto the Convai Character's GameObject or a child. See [If a component says it is not on a Convai character](#if-a-component-says-it-is-not-on-a-convai-character).
- Expression does nothing: the face rig convention was detected with low confidence. Set **Rig Type** on the Character Rig component, or assign a **Custom Rig Convention Map**.
- A feature stays inactive and the Console names a bone or blendshape: the rig lacks it. See [When a rig is missing a bone or a blendshape](#when-a-rig-is-missing-a-bone-or-a-blendshape).
- Head and eyes aim sideways: the head bone's local +Z is not the character's forward. The Embodiment Editor's **Setup** tab measures it.
- A custom tickable writes before or after the wrong feature: pick a `TickOrder` between two built-in values from the table in [Adding your own feature](#adding-your-own-feature), and do post-Animator writes in `LateUpdate`.

## Working with an AI coding agent

Convai exposes Embodiment to AI coding agents through the Model Context Protocol (MCP) on the Unity CLI, with
three Convai tools; [AI coding](ai-coding.md) covers the setup. Reach for the first one before you know which feature your question is about:

| Tool | What it does |
|---|---|
| `Convai.DiagnoseEmbodiment` | Surveys one character: the rig, every feature it has, which ones do something and what is stopping the rest, its preset, and (in Play Mode) what it is doing right now. Read-only. |
| `Convai.ConfigureEmbodiment` | Works out the rig now instead of at runtime, adds the features you name through each feature's own setup, and assigns an existing preset. Previews first; one undo step. |
| `Convai.InspectEmbodimentPresets` | Lists the presets in your project and whether each one is valid. |

Each feature reports one of four values, and they mean different things: `NotInstalled` (the
component is not there, often the right answer), `Blocked` (the rig cannot support it),
`Inert` (set up, nothing wrong, and still nothing visible happens), and `Working`.

The agent never creates or edits a preset or a settings asset. When one is missing, it tells you
the menu path that makes it. Tuning stays with each feature's own tools.

## See also

- [Conversation flow](conversation-flow.md): the dialogue state the other features read, and its timings.
- [Gaze](gaze.md): tuning the Gaze feature.
- [Emotion](emotion.md): tuning the Emotion feature.
- [Body animation](body-animation.md): tuning the Body Animation feature.
- [Body language](body-language.md): tuning the Body Language feature.
- [Lip sync](lip-sync.md): mouth shapes from the character's voice.
- [Setup](setup.md): getting the SDK connected in the first place.
- [Troubleshooting](troubleshooting.md): fixes for common problems.
