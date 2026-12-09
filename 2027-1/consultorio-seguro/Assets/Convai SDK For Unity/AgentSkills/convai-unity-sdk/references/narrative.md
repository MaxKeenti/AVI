# Narrative

For feature authoring, read the common [feature authoring results](../resources/foundation-tools.md#feature-authoring-results). Check `complete` and `blockers` for request completion, then current `readiness` and the tool-specific `details` before claiming the feature works. Failure guidance is in `data.details` and `data.nextSteps`.

`ConfigureNarrative` edits Unity-side manager, section mappings, template keys, and trigger components only. It never fetches or mutates backend Narrative Design.

Preserve unrelated mappings and all UnityEvent persistent listeners. Upsert sections by section ID, template keys by key, and triggers by explicit host/identity. Diagnose duplicate IDs, orphaned sections, invalid tags/layers, cached sync errors, and whether a trigger has fired.

Narrative content and trigger messages stay hidden by default. Ask for explicit content disclosure only when needed for the requested debugging task.
