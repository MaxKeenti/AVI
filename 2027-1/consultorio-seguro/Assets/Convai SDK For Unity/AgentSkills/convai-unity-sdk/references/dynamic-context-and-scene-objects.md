# Dynamic context and scene objects

Use Unity tools to create, name, position, tag, and script scene objects. Use Convai APIs for SDK-aware context and attention.

- Stable world state: send typed dynamic-context updates through the character facade.
- Current focus: update the attention object using explicit target identity.
- Gameplay events: call Convai from a small project script; do not encode behavior in object names.
- Actions targeting objects: register explicit targets through `ConfigureActions`, using returned GameObject IDs.
- Objects the character should know by name: add a World Object (`ConvaiWorldObject`) with a short name and description. For many props, use the Scene Auto Tagger, which captures them, proposes names and descriptions for review, and applies World Objects, action targets and gaze targets in one Undo step. It runs in Edit Mode and uploads captures to Convai Vision. When the user asked to tag the scene, run it with `Convai.FindSceneTagCandidates`, `Convai.TagSceneObjects`, `Convai.GetSceneTagRun` and `Convai.ApplySceneTags` ([scene tagging](scene-tagging.md) has the order); otherwise suggest it, or the **Convai → Scene Auto Tagger** window. `ConvaiSceneTagger.TagAsync` does the same from Editor code.

Diagnose acknowledgements with `TraceRuntimeEvents`; do not expose payload text when metadata proves delivery.
