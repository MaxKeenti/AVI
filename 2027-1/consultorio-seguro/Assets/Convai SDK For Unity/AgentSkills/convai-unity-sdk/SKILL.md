---
name: convai-unity-sdk
description: Set up, configure, or diagnose Convai conversation scenes in Unity using SDK-aware tools. Use for connection, audio, character targeting, actions, embodiment, transcripts, context, or narrative issues. Repository-only code or documentation work does not require scene inspection.
---

# Convai Unity SDK

## Where these tools come from

Convai tools reach a client through Unity CLI MCP (`unity mcp`, with `com.unity.pipeline` in the project) while the Unity Editor is open on the project; the setup steps and tested versions are in "Set up the Unity CLI route in an existing project" in `Documentation/ai-coding.md` in the SDK package.

This skill names commands by catalog ID, such as `Convai.GetProjectStatus`. Discover how the current client exposes that command.

- With grouped tools, find the Convai group whose schema lists `GetProjectStatus` and call it with `{"command":"GetProjectStatus","args":{}}`. Group numbers can change. For other Convai commands, use the group that lists the command and put its inputs under `args`.
- With individual tools, call `Convai_GetProjectStatus` with no arguments. Other individual tools follow the same `Convai_X` pattern.
- From a shell, the command is `unity command Convai GetProjectStatus`.

The Editor can report receiving a Convai call from either a client or the shell. Confirm connectivity with calls from the client you are using. Verify Claude Code and Codex in separate fresh sessions if you use both.

For ChatGPT desktop / Codex setup and skill discovery, read [ChatGPT / Codex setup](references/chatgpt-codex.md). The same SDK workflows below apply across clients.

The [packaged manifest](skill-manifest.json) records the accepted tool contract and skill versions. For feature setup and personality tuning, read the common [feature authoring results](resources/foundation-tools.md#feature-authoring-results): request completion and current readiness are separate.

## Operating rules

These workflows apply to scene operations. For repository code, tests, or documentation, use file and shell tools and load only relevant API references; an unavailable Editor does not block independent repository work. User instructions take precedence over skill guidelines within host permissions. If a skill rule blocks requested work, link the file, quote the rule, and explain the remaining dependency while completing independent authorized work.

1. Establish scene state with `Convai.GetProjectStatus`, `Convai.InspectScene`, and `Convai.ValidateSetup`, then use the diagnosis matching the symptom. Reuse current results; inspect again after mutations, domain reload, or evidence that targets changed.
2. Use returned instance IDs. If multiple plausible targets remain, inspect and resolve the ambiguity before any mutation that depends on the choice. Continue work on unambiguous targets.
3. Make routine reversible choices within the request. Ask for missing values only when they cannot be detected or safely defaulted; a missing Character ID does not block independent scene authoring. Do not turn optional features into required setup questions.
4. Use Unity tools for generic GameObjects, scripts, scenes, assets, console reads, screenshots, and Play Mode. Use Convai tools for SDK scene configuration and diagnosis. If a needed tool is unavailable, report the specific blocked operation and continue work that does not need it.
5. For tools that expose `dryRun`, preview with `dryRun=true` and inspect the result. What happens next depends on the request:
   - The request asks to set up, add, enable, or fix something: apply the valid preview with `dryRun=false` on the diagnosed instance, then diagnose again. Do not ask "apply it?"; the request already answered that. Scene authoring uses Undo; live-room operations require the corresponding requested outcome and must be checked for acknowledgement.
   - The request asks what is wrong, why, or whether: do not repair or execute gameplay actions. Report ranked causes and the proposed fix. Metadata tracing is diagnostic; `Convai.SendTextMessage` sends real input only with `dryRun=false` and requires a requested message or conversation test. `Convai.SimulateAction` executes real behavior in Play Mode and requires an execution request, even though it has no `dryRun` option.
6. Never request, print, set, or transmit API keys. No Convai tool accepts one. If a key appears in the conversation, do not repeat any part of it, not even in a refusal; call it "the key you pasted", point to **Edit > Project Settings > Convai SDK**, and advise rotating it. Never expose transcript text unless the user asked to see what was said; then use only `Convai.TraceRuntimeEvents` with `captureTranscripts=true` or `Convai.DiagnoseTranscripts` with `includeText=true`, and say so.
7. Enter or exit Play Mode, save the scenes you changed, and bake a NavMesh whenever the task needs it; these need no separate request unless the user restricts them. Verify setup and fixes in Play Mode when they affect runtime behavior, and exit Play Mode before authoring tools that require Edit Mode. A diagnosis-only request may reproduce a problem in Play Mode but does not authorize repairs or gameplay actions. Never claim visual or runtime quality without evidence from a diagnosis, trace, or Console read.
8. Custom action executors implement `IConvaiActionExecutor`. Create scripts through Unity script tools, attach them, then pass returned component IDs to `Convai.ConfigureActions`.
9. Every action executor must complete on success, failure, timeout, and cancellation. Never leave dispatcher work pending.

## Route

- First setup, or "make this scene talk": [quickstart](references/quickstart.md), then [workflows](references/workflows.md) for the decision order and the completion report.
- Something does not connect, hear, answer, or move in Play Mode: [runtime debugging](references/runtime-debugging.md).
- Custom actions, "make the character do X when asked": [custom actions](references/custom-actions.md).
- Dynamic context, attention, scene objects the character should know about: [dynamic context](references/dynamic-context-and-scene-objects.md).
- Tag many scene objects so characters know what they are (Scene Auto Tagger): [scene tagging](references/scene-tagging.md).
- Narrative sections and triggers: [narrative](references/narrative.md).
- The character should remember the player, "it forgot me", end-user IDs, or memory errors: [long-term memory](references/long-term-memory.md).
- More than one character, who the player is talking to, "only one character ever answers": [multiple characters](references/multiple-characters.md).
- Characters that talk among themselves while the player listens and joins with push-to-talk: the group conversation section of [multiple characters](references/multiple-characters.md#group-conversation).
- Any face, gaze, gesture, posture, or lip-sync question, before you know which feature it is: call `Convai.DiagnoseEmbodiment`; its `capabilities` name the next tool. The per-feature workflows are in [embodiment](references/embodiment.md).
- "Why isn't it looking at me?": the Gaze section of [embodiment](references/embodiment.md#gaze).
- Exact inputs, outputs, and boundaries of every tool: [tool contract](resources/foundation-tools.md). Read it before calling a tool whose arguments you have not seen; do not infer argument names.

Read only the route needed for this task. In the [tool contract](resources/foundation-tools.md), locate the selected tool's section; use the exposed tool schema for exact arguments rather than loading unrelated tool details. A tool error is evidence to diagnose, not a reason to repeat the same mutation indefinitely. A Convai failure is an MCP error whose text carries the whole Convai JSON; read the body before assuming the tool broke. `Convai.ValidateSetup` finding blocking issues is a normal result with `success=false`. A call that timed out can still take effect, so read state back before retrying a mutation.

Lead with outcome. For scene work, report changed instance IDs, readiness, saved scenes, blockers, and unverified checks. Stop when the requested change and relevant verification are complete; distinguish setup readiness from observed runtime behavior.
