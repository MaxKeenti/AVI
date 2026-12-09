# Embodiment: face, gaze, body and emotion

For feature authoring, read the common [feature authoring results](../resources/foundation-tools.md#feature-authoring-results). Check `complete` and `blockers` for request completion, then current `readiness` and the tool-specific `details` before claiming the feature works. Failure guidance is in `data.details` and `data.nextSteps`.

Embodiment is Convai's name for the features that give a character a body and a face: where it looks (Gaze), what it feels (Emotion), how it moves (Body Animation), how it holds itself (Body Language), and Lip Sync. They are separate, optional components that cooperate. Add the ones the request wants and leave the rest out; adding Convai Character and then the features is the whole setup.

Exact inputs and outputs for every tool named here are in the [tool contract](../resources/foundation-tools.md). Full references: `Documentation/embodiment.md`, `gaze.md`, `emotion.md`, `body-animation.md`, `body-language.md`, `lip-sync.md` and `conversation-flow.md`.

## Before you know which feature it is

Needs a Convai Character in the open scene. A Humanoid rig is needed for head and eye aiming and posture; a Generic rig still gets expression and lip sync when the face has blendshapes. Face blendshapes on the head mesh drive expression and lip sync. An Animator is needed only for body animation.

1. Start with `Convai.DiagnoseEmbodiment`. One call reports the rig, every feature the character has, which of them will do something, and what stops the rest. It names the per-feature tool to call next.
2. Read the readiness word before concluding anything is broken. `NotInstalled` is often deliberate: a character that should not gesture is correctly configured without Body Animation. `Blocked` means the rig cannot support it. `Inert` means set up, unblocked, and still not visibly doing anything; the blocker line says why. `Working` means it will.
3. Read the rig first, because every feature shares it. A face rig Convai could not recognize confidently is the usual cause of "expression does nothing". Fix it with the convention on the **Character Rig** component or a **Custom Rig Convention Map**, not by changing the feature.
4. Set a character up with `Convai.ConfigureEmbodiment`: it works out the rig and adds the named features in one undoable step. It previews by default; apply with `dryRun=false`. It adds components only; every knob belongs to the feature's own Configure tool.
5. Tune each feature with its own Configure and Diagnose pair (Gaze, Emotion, Body Animation, Body Language, Lip Sync).

A feature with no settings asset is working, not unfinished; the built-in defaults are tuned to look right. Presets are optional: one preset hands a settings asset to every feature at once, and `Convai.InspectEmbodimentPresets` shows which presets the project has and whether they are valid. Never create a preset or a settings asset through these tools; name the menu path instead.

Every feature degrades gracefully when a peer is absent. Gaze with no Emotion still looks around; Body Language with no Body Animation still breathes. Never add a feature just to make another one work.

## Gaze

Adding the Gaze component is the only required step. It resolves the head and eye bones from the rig, treats the camera tagged MainCamera as the player, and runs on the SDK defaults with no profile asset. It needs a rig with a head bone, which is the one thing that can stop it working, and either a camera tagged MainCamera or a Player Anchor with an Explicit Anchor per character.

1. Run `Convai.DiagnoseGaze` first. It reports which bones resolved, whether the rig faces the right way, and what the character treats as the player.
2. For "why isn't it looking at me?", read the `watches` block: it names whether the Explicit Anchor on the character's Player Anchor or the main camera decided the answer.
3. Add and tune gaze with `Convai.ConfigureGaze`. It previews by default; apply with `dryRun=false`.
4. Use `Convai.MarkGazeTarget` to make a prop worth looking at. The player counts as priority 10, so a target above that outranks the player during conversation.

A character with no Gaze Profile is working, not broken; the profile only tunes personality. Everything beyond the component's own settings lives on the profile, which these tools never create or edit. Name the menu path instead.

## Body Animation

Body Animation makes a character idle, talk, gesture, point and walk. Adding the component and assigning content are the only required steps; there is no Animator Controller. It needs an Animator with a valid Humanoid avatar, which is the one thing that can stop it working, and a baked NavMesh only if the character should walk. It is content-gated: several behaviours stay inert until the animation set carries clips for them, and that is a content gap, not a setup fault.

1. Run `Convai.DiagnoseBodyAnimation` first. Its readiness separates `NotInstalled`, `Blocked` (the rig) and `Inert` (no animation set).
2. Read the per-behaviour `features` list before concluding anything is broken. `NeedsContent` is set up with no clips on this character; `ContentIdle` means the clips exist and the setting that plays them is off; `FallbackTier` means a documented fallback is running and nothing is wrong.
3. Add and set up the character with `Convai.ConfigureBodyAnimation`. It previews by default; apply with `dryRun=false`.
4. Run `Convai.InspectBodyAnimationContent` before writing code: it lists every action name and alias `PlayAction` accepts, plus locomotion coverage.
5. Tune personality with `Convai.TuneBodyAnimationPersonality`. One config can be shared by many characters, so it copies the config for the named character first and needs `makeConfigUnique` consent.

Movement is optional. A character with no movement component idles, talks, gestures and points; never report its absence as a fault. Never create an animation set, tag a clip, measure clips or edit an Animator Controller through these tools; name the Body Animation Editor window or the menu path instead.

## Body Language

Body Animation moves the body; Body Language adds breathing, posture, weight shifts, sway, co-speech gesturing and embodied listening. Adding the component is the only required step: no clips, no Animator Controller and no profile asset. It needs an Animator with a Spine bone mapped, which is the one thing that can stop it working. A character with no personality assigned is working, not unfinished.

1. Run `Convai.DiagnoseBodyLanguage` first. Its readiness separates `NotInstalled` and `Blocked` (the rig). There is no content state; this module needs none.
2. For "why isn't this character moving?", read `whyItMightNotMove`. It orders the causes cheapest first: a blocked rig, Expressiveness set to Subtle, a master switch such as Sway On The Spot turned off, a rig with no hips, or another module holding the pose.
3. Read the `coordination` block before concluding anything is broken. With Body Animation present, walking and full-body actions reduce posture and gesticulation while head-beats and breathing stay. With Gaze present, Gaze composes the head gestures. With neither, nothing ducks the character and it moves its own head.
4. Add the component with `Convai.ConfigureBodyLanguage`. It previews by default; apply with `dryRun=false`. It refuses a rig that cannot drive the module rather than adding something inert.
5. Run `Convai.InspectBodyLanguagePersonalities` before assigning a personality. A personality shared by several characters tunes all of them.

A missing optional bone is a legitimate rig. No shoulders means shoulder lift and tension stay off; no hips means no weight shifts. Every amplitude, cadence and toggle lives on the Body Language Profile, which these tools never create or edit; name the menu path or the Inspector field instead.

## Emotion

Emotion gives a character a face that reacts to what is said. It needs a skinned mesh with blendshapes under the character, which is the one thing that can stop it working.

1. Run `Convai.DiagnoseEmotion` first. Its readiness separates `NotInstalled`, `Blocked` (no face to move) and `Inert`: set up, unblocked, and never going to change expression because emotion detection is Off.
2. Read the `behaviour` block, not stored values; it reports what a user would observe.
3. For "what is this character resting at?", read `restingMood.decidedBy`: the personality's own resting mood, this character's override, or an override forcing a neutral rest that suppresses the personality. A runtime `SetMood` call outranks all three, and in Play Mode the live value is reported beside the authored one.
4. Add the component with `Convai.ConfigureEmotion`. It previews by default; apply with `dryRun=false`. It writes only fields on the character: detection, the personality reference and this character's resting mood.
5. Run `Convai.InspectEmotionPersonalities` before assigning a personality. A personality used by several characters tunes all of them, and the four that ship with the SDK cannot be edited in place.
6. Change how a character feels with `Convai.TuneEmotionPersonality`. It previews first and refuses a shared or SDK-shipped personality until `makePersonalityUnique` is passed, then copies it for that character and writes only the copy.

No tool here creates a personality from nothing.
