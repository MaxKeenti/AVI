# Convai agent workflows

The feature authoring tools (lip sync, narrative, gaze, body language, body animation, emotion, embodiment, actions, transcripts, and personality tuning) share the common [feature authoring results](../resources/foundation-tools.md#feature-authoring-results). For those tools, check `complete` and `blockers` for request completion, then current `readiness` and the tool-specific `details` before claiming the feature works. Their failure guidance is in `data.details` and `data.nextSteps`. `Convai.SetupConversationScene` and the room, player, and character Configure tools keep their own results: they report `blockedSteps` and their own failure data.

## Foundation setup

Use [quickstart](quickstart.md) for the scene setup sequence. An end-to-end setup request authorizes reversible authoring within that scope. Apply unblocked work before asking for missing inputs; resolve ambiguous targets before changes that depend on them.

- Reuse current project, scene, and validation results instead of restarting inspection because another reference was opened.
- Use the known Character ID in `Convai.SetupConversationScene`; let it reuse unambiguous authored targets or create missing player/character placeholders.
- Use Audio, HandsFree and automatic connection unless the user chose otherwise. If the orchestrator cannot express that choice, use the relevant Configure tools. Do not add optional features or ask product-choice questions just to finish the foundation.
- To verify a requested conversation, use `Convai.SendTextMessage` in Play Mode after readiness, first previewing and then submitting a harmless message. Compare transcript metadata before and after; runtime acceptance does not prove a backend reply. Diagnosis alone does not authorize sending a message.
- Check credential presence only. Missing credentials do not block offline authoring; direct the user to Project Settings after completing independent work. Never accept a key in chat.
- Follow remaining `requiredInputs`, then inspect, validate, and diagnose the resulting scene. Save the scenes you changed. When credentials are configured, enter Play Mode to confirm the character connects, then exit. Honor explicit user restrictions on saves and mode changes.

## Diagnosis and repair

Choose the feature diagnosis that matches the symptom, using current project status, scene inspection, and relevant validation. Read Unity Console errors and warnings when compilation or runtime behavior is involved. Use [runtime debugging](runtime-debugging.md) for live-session evidence.

Rank likely causes with their evidence, affected object, and next useful check. A diagnosis-only request does not authorize repairs or real action dispatch. A fix request authorizes previewing and applying the supported repair on the diagnosed instance, then checking the result. Reuse current evidence and stop once the requested result is verified; repeat or broaden checks when new evidence warrants it.

Common symptoms and package-relative references:

- Cannot connect or speak: [runtime debugging](runtime-debugging.md), then project/scene validation and `Documentation/troubleshooting.md`.
- Missing character behavior: [quickstart](quickstart.md), then exact character inspection.
- Actions: [custom actions](custom-actions.md), then `Documentation/actions.md`.
- Dynamic context: [dynamic context](dynamic-context-and-scene-objects.md), then `Documentation/dynamic-context.md`.
- Vision: `Documentation/vision.md`, then `Documentation/dynamic-vision-context.md`. Configure a vision publisher and one frame source under the room hierarchy before setting Vision to On.
- Narrative: [narrative](narrative.md), then `Documentation/narrative-design.md`.
- Unclear face, gaze, gesture, posture, or lip-sync symptom: `Convai.DiagnoseEmbodiment`, then the feature tool named in its capabilities and the matching section of [embodiment](embodiment.md).

## Completion report

Lead with the result. Include changed instance IDs, validation/readiness, which scenes were saved, and any required input or manual work. Distinguish configuration readiness from what was actually observed in Play Mode. Omit empty categories and optional-feature checklists.
