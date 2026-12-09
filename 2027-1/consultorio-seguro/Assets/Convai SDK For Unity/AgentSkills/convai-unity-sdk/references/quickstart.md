# Quickstart

1. Call `Convai.GetProjectStatus`, `Convai.InspectScene`, and `Convai.ValidateSetup` with scope `All`.
2. Preview `Convai.SetupConversationScene` with `dryRun=true`, passing detected instance IDs and the known Character ID as `characterId`. Use Audio, HandsFree, connect-on-start, and placeholders unless the user requested otherwise. If the orchestrator cannot express the requested setup, use the relevant Configure tools without overwriting that choice.
3. For a setup request, apply the safe, unblocked work with `dryRun=false`. One call sets up the manager, room, player, character, audio output, ownership, and the Character ID; do not follow it with `Convai.ConfigureCharacter` to write the ID again. A missing Character ID does not block independent authoring. Resolve ambiguous targets before dependent changes; never guess an instance ID to force completion.
4. Follow remaining `requiredInputs` after independent setup. Ask for a Character ID only when neither the request nor the existing character provides one.
5. Reinspect, validate, and call `Convai.DiagnoseConversation`. State any remaining input or readiness gap.
6. Save the scenes you changed. When credentials are configured, enter Play Mode, start `Convai.TraceRuntimeEvents` with `operation=Start` and narrow `eventFilters`, diagnose the connection.
7. When a working conversation is requested, wait for the character to be ready, record `Convai.DiagnoseTranscripts(includeText=false)` as a baseline, preview `Convai.SendTextMessage` with a harmless test message and the inspected player ID, then apply with `dryRun=false`. Confirm new player and character transcript metadata and runtime activity before claiming a reply; submission acceptance alone is not a response. Keep transcript words hidden. Exit Play Mode when verification is complete. Honor explicit user restrictions on saves and mode changes.

Never modify Main Camera to create a player. Never ask whether to save, whether to create placeholders, or whether to use the recommended defaults.
