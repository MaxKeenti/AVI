# Convai foundation tool reference

Each heading gives the command's catalog ID and its individual MCP tool name (`Convai_X`). With grouped tools, find the Convai group whose schema lists the command, then send the command name and its inputs under `args`. For example, use `{"command":"GetProjectStatus","args":{}}` for project status. Discover the group by its schema because group numbers can change. The [input parameter table](#input-parameter-table) lists arguments, defaults, and accepted values.

All tools return `{ success, message, data }`. See [How the tools behave](#how-the-tools-behave) for what a failure looks like.

The tools below match `SDK/Editor/ConvaiMcpToolCatalog.cs` relative to the SDK root. Contract version: 16.

## How the tools behave

- A Convai failure (`success=false`) is an MCP error: `isError` is true, and `unity command` exits with code 6. The text starts with `Error: Pipeline server returned 400 Bad Request: Command Execution Failed.` and continues with the whole `{ success, message, data }` envelope as compact JSON. Read `message` and `data` from that JSON.
- An argument Pipeline itself rejects, such as a missing required argument, exits with code 2 and returns plain text with no Convai JSON.
- `Convai.ValidateSetup` is the exception. Finding blocking issues is a normal result with `success=false` and the findings in `data`, not an MCP error, while `unity command` still exits with code 6 so a script can stop on it.
- Object IDs are strings. Arguments declare them as strings, and integers beyond 2^53 in results become strings. Pass an ID back exactly as you received it. A number still works, but MCP loses precision above 2^53.
- A command has a 60 second limit unless it declares a `timeout` argument. `Convai.WaitForCharacterReady`, `Convai.WaitForMultiCharacterState`, `Convai.SetConversationTarget`, and `Convai.SimulateAction` declare one, default 75. Keep it above `timeoutSeconds` so Convai reports its own timeout.
- A timeout does not cancel the work, and its effects may still land. Read state back before retrying a mutation, and never retry one automatically.
- A domain reload fails a call in progress immediately with a visible error, and that work does not continue. The MCP session recovers by itself; wait for Editor readiness and inspect again.
- There are no output schemas. Rely on the results described in this reference.
- `Convai.SimulateAction` advertises `parameters` as a string, because Pipeline describes an open JSON object that way. Send a JSON object.
- Every `Convai_*` tool is marked destructive by the client, even when it only reads, because the CLI recognizes only snake_case `get_` and `list_` names as read-only. A client may ask permission more often than expected.
- `Convai.GetProjectStatus` reports `pipelineVersion`, `not installed` when the package is absent.
- From a shell, the same tools are `unity command Convai X --arg value`.

## Feature authoring results

The 12 tools in the table below share this contract. It applies to previews, applied changes, already-satisfied requests, and blocked success results. Diagnosis, conversation, group conversation, multi-character, and Scene Auto Tagger tools keep their own result shapes.

Every success `data` object has exactly these keys, in this order:

```text
dryRun, complete, changes, blockers, requiredInputs, warnings, notes, readiness,
characterInstanceId, componentInstanceId, affectedInstanceIds, details,
sceneDirty, sceneSaved, nextSteps
```

- `complete` means the request is fully applied, or would be fully applied in a dry run, and `blockers` is empty. `blockers` also carries the feature's current blocker when `readiness.state` is `Blocked`, so `complete` is false then even if every requested change was written. It does not certify runtime behavior. A preview can be complete while current `readiness.state` is `NotInstalled`; an accepted request to turn emotion detection Off can be complete while readiness is `Inert`.
- `changes` describes the requested changes. `blockers` retains each tool's strings or `{ code, message }` entries. Do not assume every blocker is an object. `requiredInputs` contains request-field names only, never explanatory blocker sentences.
- `warnings` names concerns to act on; `notes` contains information about the operation. Both are always arrays. `nextSteps` is always an array, empty when there is nothing further to suggest.
- `readiness` is null when the tool has no readiness report. Otherwise it contains `state`, `isWorking`, `blocker`, and `message`, with null for unknown values. It describes current state, including during preview. For ConfigureGaze, `Ready` means the former ready flag is true; `Working` means functional but not fully ready; `NotInstalled` and `Blocked` identify the other cases. `isWorking` remains independent of that state.
- `characterInstanceId` and `componentInstanceId` are explicit selectors, null when absent. `characterInstanceId` always names the character GameObject, the ID `Convai.InspectScene` lists. `affectedInstanceIds` is always an array of distinct IDs in first-seen order. An affected ID can identify a GameObject, component, or asset; do not substitute a character GameObject for an affected component or personality asset.
- `details` is an object containing the tool-specific fields listed below. Each tool keeps the same immediate detail keys across preview, blocked, and applied success results, using null when unknown. An existing explanatory object is retained rather than replaced by null.
- `sceneDirty` reports the active scene's dirty state; `sceneSaved` is false. These tools do not save scenes.

| Tool | Fields under `details` |
| --- | --- |
| `Convai.ConfigureLipSync` | None (`{}`) |
| `Convai.ConfigureNarrative` | `managerInstanceId`, `backendWrites` |
| `Convai.ConfigureGaze` | `capabilities`, `requestedCapabilities` |
| `Convai.MarkGazeTarget` | `results` |
| `Convai.ConfigureBodyLanguage` | `personality`, `availablePersonalities` |
| `Convai.ConfigureBodyAnimation` | `checks`, `movement` |
| `Convai.ConfigureEmotion` | `detection`, `restingMood`, `personality`, `availablePersonalities` |
| `Convai.ConfigureEmbodiment` | `rig`, `capabilities`, `preset` |
| `Convai.ConfigureActions` | None (`{}`) |
| `Convai.ConfigureTranscripts` | None (`{}`) |
| `Convai.TuneBodyAnimationPersonality` | `current`, `sharing` |
| `Convai.TuneEmotionPersonality` | `applied`, `ownership`, `requiresConsent`, `createdAssetPath`, `behaviour`; changed fields are in common `changes` |

For these tools, failure `data` has exactly `code`, `details`, and `nextSteps`, in that order. `details` is an object, empty when there is no extra information; `nextSteps` is an array. Failure-specific fields such as `requiredInputs`, `validCapabilities`, menu paths, ownership information, and target IDs are inside `details`. Read the envelope's `message` for the explanation, including Embodiment rollback information. Error codes are unchanged.

## `Convai.GetGuidance` (`Convai_GetGuidance`)

- Input: `topic` — `Overview`, `Setup`, `Actions`, `DynamicContext`, `Vision`, `Narrative`, `Embodiment`, `Events`, `Runtime`, `Gaze`, `BodyAnimation`, `BodyLanguage`, `Emotion`, `MultiCharacter`, or `SceneTagging`.
- Returns a one-sentence `Summary`, `SkillReference` (the skill file that holds the topic's workflow), `ConvaiTools` (the catalog IDs for the topic), and `Documentation` paths. Paths resolve against the installed SDK, so they open in every install layout. Workflows live in the skill, not in this response.

## `Convai.GetProjectStatus` (`Convai_GetProjectStatus`)

- No input.
- Returns SDK, Unity, Pipeline and tool-contract versions (`pipelineVersion` reads `not installed` when the package is absent); credential presence; non-secret server and feature settings; Editor state; package root.
- It never returns the API key. Never ask the user to paste one into chat.

## `Convai.InspectScene` (`Convai_InspectScene`)

- Input: `includeInactive` (default `true`).
- Returns open scenes plus managers, rooms, players, characters, counts, component IDs, GameObject IDs, names, active state, Character IDs, and player names.
- Each character also carries a `modules` list: which Convai capabilities it has, a `readiness` word (`NotInstalled`, `Blocked`, `Inert`, `Working`), a one-line summary, `findingCount` (warnings plus errors) and, when something is wrong, a `blocker` sentence. Use it to see a capability exists before choosing a feature tool; use `Convai.DiagnoseEmbodiment` when you need the detail.
- Pass returned instance IDs to later operations. Names are display context, not stable identifiers.

## `Convai.ValidateSetup` (`Convai_ValidateSetup`)

- Input: `scope` — `All` (default), `Project`, or `Scene`.
- Returns `errors`, `warnings`, and `nextSteps`. `success` is false when `errors` is not empty.
- `Project` warns when credentials are missing, invalid, or failed their last validation. A key that is set but not yet validated is not reported.
- `Scene` is the report Welcome, the Room Manager inspector and **Validate Scene Setup** show. It counts inactive objects. More than one `ConvaiPlayer` with none assigned to the manager is an error, inactive players included, because the runtime then selects no player. A `ConvaiManager` without a `ConvaiRoomManager` is not an error, because the manager adds one when the scene starts; a `ConvaiRoomManager` on a different GameObject from the manager is a warning, because the manager then adds its own and the other one's settings are not used. It gives a scene fact the same severity as `Convai.DiagnoseConversation`.
- Validation is read-only. Run before and after mutations.

## `Convai.ConfigureRoom` (`Convai_ConfigureRoom`)

- Requires an explicit target GameObject instance ID; previews by default.
- Ensures `ConvaiManager` and `ConvaiRoomManager`, then writes the inline settings you pass.
- Inline settings are all optional: `inputMode`, `connectOnStart`, `serverEndpoint`, `visionMode`, `pushToTalkKey`. Omit one to keep the room's current value. A room the tool adds starts from the defaults: HandsFree, connect on start, Connect, vision Off, and T. `visionMode` is `Off` (audio connection, backend vision disabled) or `On` (video connection with vision config); it also sets the connection type.
- Never changes microphone processing (echo cancellation, noise suppression, gain control, microphone access), push-to-talk policy or interruption options. `inputMode` changes only the mode. Those settings are edited on `ConvaiRoomManager`.
- Rejects Vision On without a vision publisher and frame source under the room, judged on the settings the call leaves behind, instead of opening a modal prompt.

## `Convai.ConfigurePlayer` (`Convai_ConfigurePlayer`)

- Requires an explicit target GameObject instance ID; previews by default.
- Adds/configures `ConvaiPlayer` and binds an explicit or unambiguous same-scene manager.
- Never repurposes or modifies `Main Camera`.

## `Convai.ConfigureCharacter` (`Convai_ConfigureCharacter`)

- Requires an explicit target GameObject instance ID; previews by default.
- Adds/configures `ConvaiCharacter`, `AudioSource`, and `ConvaiAudioOutput`, then binds manager ownership and active target.
- Empty Character ID permits independent authoring but returns `complete=false` and `requiredInputs=["characterId"]`.

## `Convai.SetupConversationScene` (`Convai_SetupConversationScene`)

- Input: optional `managerInstanceId`, `playerInstanceId`, `characterInstanceId`; `characterId` (the dashboard Character ID, pass it here when known instead of a second `Convai.ConfigureCharacter` call); `characterName`, `playerName`, `playerId`; `inputMode` (`HandsFree` or `PushToTalk`); `connectOnStart`; `createPlaceholders`; `dryRun`.
- Active-scene orchestrator; previews by default.
- Selection order is explicit instance ID, one unambiguous existing component, then a safe placeholder when none exists.
- Creates `[Convai Manager]`, standalone `Convai Player`, and visible Capsule `Convai Character` as needed; configures Audio, HandsFree, automatic connection, audio output, and explicit ownership.
- Applies all unblocked work, reports ambiguity instead of guessing, and never saves or enters Play Mode.

## `Convai.DiagnoseConversation` (`Convai_DiagnoseConversation`)

- Read-only in Edit and Play Mode.
- Returns `readyToRun`, configuration/runtime snapshots, and ranked issues with stable codes, evidence, auto-fixability, and suggested tool arguments.
- `readyToRun` is false only when an issue has severity `Error`. `ROOM_AUTO_ADDED` (a Convai Manager without a Convai Room Manager, which the Convai Manager adds at start), `ROOM_NOT_ON_MANAGER`, `VIDEO_PIPELINE_INCOMPLETE` and `CHARACTER_AUDIO_OUTPUT_MISSING` do not block it; the room connects without frames, and the voice plays through the character's `AudioSource`.
- `configuration.conversationTargeting` carries the rule that picks between characters and its four numbers, plus `isShippedDefault` so you can tell a tuned scene from an untouched one.
- `runtime.conversationAvailability` and `runtime.playerCanTalk` answer "would a message sent right now reach anybody". `Preparing` means the room is connected but the addressed character has not been announced yet, which is the state that silently swallowed messages before it was reported. `runtime.addressedCharacter` names who the player is talking to in either shape of room.
- `runtime.multiCharacter` carries the roster: each membership's status, failure code, whether it is the active target, and the verdict behind the last targeting decision.
- `runtime.longTermMemoryStatus` (`active`, `skipped_no_end_user`, or `not_reported`) and `runtime.hasEndUserId` say whether the current room is remembered. The end-user ID itself is never returned.
- Optional `includeRecentMultiCharacterEvents` adds up to 20 sanitized target, roster, and availability events when a runtime trace is active. It never adds transcript text.
- Use Unity Console tools when it suggests console evidence; the diagnostic never changes runtime state.

## `Convai.ConfigureConversationTargeting` (`Convai_ConfigureConversationTargeting`)

- Edit Mode only. Uses Undo, never saves the scene, never touches credentials.
- Input: `managerInstanceId` (0 uses the only manager in the loaded scenes), `targetingMode` (`LookAt`, `Proximity`, `Manual`), `maxDistance`, `maxAngle`, `switchMargin` (LookAt only), `proximityMargin` (0 to 0.9, Proximity only), `switchDelaySeconds`, `viewCameraInstanceId`, `clearViewCamera`, `initialCharacterInstanceId`, `clearInitialCharacter`, `includedCharacterInstanceIds`, `includeAllCharacters`, `dryRun`.
- Every field is optional and omitting one leaves that setting exactly as the project authored it. The request is planned in full before anything is written, so one bad value changes nothing.
- `includedCharacterInstanceIds` is the **exact** set, not an addition: a character left out is excluded from the next connection, and setting it switches the manager to an explicit selection, after which a character added later stays out until it is included too. Read the current set from `Convai.DiagnoseConversation` first, or send `includeAllCharacters` to go back to the default.
- Nothing here is needed to make a multi-character room work. A room already holds every active Convai Character in the loaded scenes and already works out who is being addressed; this tool exists for projects that want to change that.

## `Convai.ConfigureGroupConversation` (`Convai_ConfigureGroupConversation`)

- Edit Mode only. Previews by default, uses Undo, never saves the scene, never touches credentials.
- Adds or finds the `ConvaiGroupConversation` component that turns a multi-character room into a group conversation: the characters talk among themselves, the server picks who speaks, and the player joins with push-to-talk.
- Input: `targetInstanceId` (omit to use the component already in the loaded scenes, or else the only Convai Manager's GameObject), `sceneBrief`, `playerDisplayName`, `topics` (`id`, `text`, and an opener by `starterCharacterInstanceId` or `starterCharacterName`), `members` (`characterInstanceId`, `aliases`), `anchorInstanceId`, `clearAnchor`, `overrides` (`key`, `value`, `useServerDefault`), `driveGaze`, `dryRun`.
- Every field is optional and omitting one leaves it as authored. `topics` and `members` are exact lists that replace the authored ones. Override keys are the connect contract's: `hearing_range_m`, `pause_hysteresis_m`, `address_radius_m`, `group_radius_m`, `gaze_dwell_threshold`, `lull_seconds`, `player_reply_wait_seconds`, `reply_to_question_window_seconds`, `empty_transcript_timeout_seconds`, `greeting_reentry_seconds`, `line_timeout_seconds`. A key not listed is left alone, and `useServerDefault` stops overriding one.
- The connect's limits are checked before anything is written, so one bad value changes nothing: brief at most 4000 characters, player display name at most 64 characters, at most 20 topics, topic ids unique, at most 64 characters and not starting with `free-`, topic text at most 500, at most 5 aliases of at most 32 characters each. Override values must be finite and greater than 0 (`pause_hysteresis_m` may be 0); distances at most 1000 m, timings at most 3600 s, and `gaze_dwell_threshold` at most 1.
- Returns `groupConversationInstanceId`. An empty brief leaves `complete=false` with `requiredInputs=["sceneBrief"]`. Warnings name what the connect would still refuse or ignore: fewer than 2 or more than 4 characters joining the room, room input that is not Push To Talk, a disabled component or inactive GameObject, a second enabled group conversation component. Character IDs are not checked. A room with Vision On connects with audio only in this mode.

## `Convai.SetConversationTarget` (`Convai_SetConversationTarget`)

- Previews by default. Execution requires Play Mode and an explicit `dryRun=false`; the tool never enters or exits Play Mode.
- Input: `managerInstanceId`, exact `characterInstanceId`, `dryRun`, and `timeoutSeconds`.
- Goes through `ConvaiManager.TalkTo`, so a request made while the player is speaking is held until that utterance ends instead of splitting one sentence between two characters. This local deferral returns immediately with `queued=true`, `executed=false`, and `canonicalCommandRegistered=false`; another `TalkTo` before speech ends can replace it.
- Once the room registers the command, waits for the manager's Requested then Confirmed/Failed event sequence and returns route-epoch, previous-target, and authoritative-target evidence. A timeout distinguishes a command still waiting to register from one that is canonically pending; a disconnected or replaced room ends immediately with `ROOM_SESSION_CHANGED`.

## `Convai.UpdateCharacterRoster` (`Convai_UpdateCharacterRoster`)

- Previews by default. Execution requires Play Mode and an explicit `dryRun=false`; the tool never enters or exits Play Mode.
- Input: `operation` (`Add` or `Remove`), exact `characterInstanceId`, optional `roomManagerInstanceId`, optional `replacementTargetCharacterInstanceId` for removal, `dryRun`, and `timeoutSeconds`.
- Waits for the authoritative roster acknowledgement and returns added/removed memberships plus the resulting roster and route epochs.
- A room that connected with one character has no multi-character roster and cannot grow. Diagnose first; the tool reports this as `MULTI_CHARACTER_ROOM_REQUIRED` rather than reconnecting or changing scene setup.
- Its maximum timeout is 15 seconds, matching the runtime command. A timeout after canonical registration is reported as pending because that command can still reconcile later. A timeout while waiting to register behind another roster mutation reports `executed=false` and `pending=false` because no request was sent.

## `Convai.WaitForCharacterReady` (`Convai_WaitForCharacterReady`)

- Play Mode only and read-only. Requires an exact character instance ID; an optional room-manager ID disambiguates multiple rooms.
- Waits on the current membership's readiness rather than polling. Cancellation or timeout abandons only the wait and never cancels character startup.
- Returns membership status and failure code, conversation availability, and current route/roster epochs.

## `Convai.SimulateConversationTargeting` (`Convai_SimulateConversationTargeting`)

- Read-only in Edit and Play Mode and never contacts the backend.
- Uses an explicit camera, the manager's authored camera, Main Camera, the first enabled Game camera, or the owned player transform in that order, matching the live runtime (`viewSource` is `ExplicitCamera`, `AuthoredCamera`, `MainCamera`, `GuessedCamera` or `Player`). It never invents a view transform.
- Resolves an explicit manager from any loaded scene. Reports every character's distance, angle, raw/effective score, eligibility reason, the pure geometric proposal, and the proposal the live runtime would evaluate. When the current target is no longer eligible and nobody meets the geometry limits, the live proposal identifies the first eligible character in authoritative room-membership order and marks `recoveryFallbackApplied=true`.
- It explicitly does not apply switch delay, player-speech, or pending-command gates, so it never labels a proposal as a definite switch.
- Manual mode reports that geometry does not choose a target. In Play Mode only Ready room members are eligible; in Edit Mode the next-room selection is used.

## `Convai.SetupMultiCharacterRoster` (`Convai_SetupMultiCharacterRoster`)

- Edit Mode, preview-first orchestrator for the exact next-room roster and optional initial character.
- Requires at least two exact character instance IDs and validates non-empty, unique Character IDs before delegating one atomic Undo-backed write to `Convai.ConfigureConversationTargeting`.
- Never creates characters, changes credentials, saves the scene, connects a room, or changes Play Mode.

## `Convai.WaitForMultiCharacterState` (`Convai_WaitForMultiCharacterState`)

- Play Mode only and read-only. Waits on room events rather than requiring repeated diagnosis calls.
- Conditions may include authoritative target, exact roster size, minimum route/roster epoch, all-members-ready, and conversation availability. Every supplied condition must match.
- With no conditions, returns an immediate current-state snapshot instead of starting a wait.
- If the room disconnects or is replaced, ends immediately with `ROOM_SESSION_CHANGED` and current-room evidence rather than timing out on a retired session.
- Timeout changes no room state and returns a current sanitized snapshot for reconciliation.

### `Convai.SendTextMessage` (`Convai_SendTextMessage`)

- Input: required `text` (nonblank, at most 4096 UTF-16 characters; valid Unicode, with no control characters except tabs and line breaks), optional `playerInstanceId` (GameObject or component ID; omitted only when the active scene has exactly one player), `dryRun` (default `true`). The length bound belongs to this tool, not the backend.
- Requires Play Mode for both preview and submission, an active player owned by the initialized active manager, a connected room, an active addressed character ready to accept input, and a player-input subscriber. Group conversations require push-to-talk and reject typed input.
- Preview first. A requested conversation test or message authorizes `dryRun=false` after a valid preview; diagnosis alone does not. Submission uses `ConvaiPlayer.TrySendTextMessage` and returns immediately. It never changes the target or Play Mode.
- Returns only `dryRun`, `submissionAccepted`, `textLength`, and player/manager/character component IDs. Neither the supplied text nor reply text is returned. Never send credentials through this command.
- `submissionAccepted=true` means the runtime accepted the message, not that Convai answered. Compare `Convai.DiagnoseTranscripts(includeText=false)` before and after and use metadata-only runtime tracing to verify a reply. If submission fails during a subscriber call or the client times out, inspect metadata before retrying because delivery is uncertain.

## Feature tools

### `Convai.ConfigureActions` (`Convai_ConfigureActions`)

Uses [Feature authoring results](#feature-authoring-results).

- Input: `characterInstanceId`; `definitions[]` each with `name`, `description`, `parameters[]` (`name`, `description`, `type` of `Auto`, `Reference`, `String`, `Number` or as listed in the schema, `connector`, `choices[]`), `targetRequirement`, `executorInstanceId`, `timeoutSeconds`, `waitForBotSpeech`, `delayAfterBotSpeechSeconds`, and the optional `enabled`, `category`, `failurePolicy` and `answerDelivery` (omit one to keep its authored value); `objects[]` and `characters[]` each with `name`, `description`, `gameObjectInstanceId`; `initialAttentionObject`; `dryRun`.
- Upserts by name. Definitions and targets not mentioned are left alone. A definition with no `executorInstanceId` receives a UnityEvent placeholder and stays incomplete until wired.

### `Convai.DiagnoseActions` (`Convai_DiagnoseActions`)

- Input: `characterInstanceId` (0 uses the only character), `includeInactive`.
- Returns the Actions setup report the Troubleshooter shows, as `issues` keyed by finding id (`convai.actions.dispatcher.missing`, `convai.actions.behavior.unwired.<action>` and so on), plus every effective action with its enabled state, targets and dispatcher state. `ready` is true when no issue is a warning or an error. Only an Action Runner on the character's own GameObject counts. Read-only.

### `Convai.SimulateAction` (`Convai_SimulateAction`)

- Input: `characterInstanceId`, `actionName`, optional `target` (a registered target name), `parameters` (name to value map), `timeoutSeconds`.
- Both modes first read the command the way the character reads one from Convai, so values are coerced as they are at runtime. An unknown action or one with no action behavior returns `ACTION_NOT_FOUND`; an unknown parameter name, an unresolved target or reference, or a value outside a Choice parameter's choices returns `INVALID_PARAMETERS` with the explanation. Edit Mode stops there without running anything. Play Mode then dispatches through the real dispatcher and waits for the result; it has no `dryRun` flag, so a diagnosis-only request does not authorize that execution.

### `Convai.ConfigureLipSync` (`Convai_ConfigureLipSync`)

Uses [Feature authoring results](#feature-authoring-results).

- Input: `characterInstanceId`; `meshInstanceIds[]` (skinned meshes with blendshapes; omitted means detect); `profile` (`Auto`, `arkit`, `cc4_extended`, `metahuman`; `Auto` fails when detection is not unique); `mappingAssetPath`; `latencyMode` (`Balanced`, `UltraLowLatency`, `NetworkSafe`, `Custom`); `dryRun`.
- Assigns existing meshes, maps, and shipped profiles only. It never creates an asset.

### `Convai.DiagnoseLipSync` (`Convai_DiagnoseLipSync`)

- Input: `characterInstanceId`, `includeRuntimeMetrics`.
- Returns the Lip Sync checks the Troubleshooter and the component Inspector show, as `issues` keyed by finding id: `convai.lipsync.not-installed` (no Lip Sync component; an `Error` here, `Info` in the Troubleshooter because most characters need no lip sync), `convai.lipsync.meshes.missing`, `convai.lipsync.blendshapes.missing`, `convai.lipsync.profile.unknown`, `convai.lipsync.mapping.profile-mismatch`, `convai.lipsync.mapping.default-missing` and `convai.lipsync.mapping.poor-fit`. Also returns the configuration, and in Play Mode the runtime buffer state. `ready` is true only when the component is present and no issue is a warning or an error, so a character without lip sync is not ready. Read-only.

### `Convai.ConfigureTranscripts` (`Convai_ConfigureTranscripts`)

Uses [Feature authoring results](#feature-authoring-results).

- Input: `managerInstanceId`, `hostInstanceId`, `mode` (`EventRelay`, `ChatUI`, `WorldSpaceChatUI`), `speakerFilter` (`Any`, `Player`, `Character`; default `Any`), `characterIdFilter`, `dryRun`.
- Configures the facade, relay, or shipped chat UI. Never changes project settings. The relay raises `Entry Updated`, `Entry Finalized` (once per entry; use it for gameplay reactions), `Entry Corrected`, `Entry Removed` and `Reset`.

### `Convai.DiagnoseTranscripts` (`Convai_DiagnoseTranscripts`)

- Input: `managerInstanceId`, `includeText` (default `false`).
- Returns enablement, facade state, relays, UIs, and in Play Mode the timeline `version`, open and final entry counts, `health` (retained entries and text length, open, truncated and evicted entries), and per-entry metadata (id, order, speaker type, source, `isFinal`, outcome, response id, conversation line id (group conversation only), text length; character ids only). With `includeText=true` each entry also carries its text, speaker name and player id; set it only when the user asked to see what was said.

### `Convai.TraceRuntimeEvents` (`Convai_TraceRuntimeEvents`)

- Input: `operation` (`Start`, `Read`, `Clear`, `Stop`; default `Read`), `managerInstanceId`, `characterInstanceId`, `eventFilters[]`, `limit` (default 100), `captureTranscripts` (default `false`).
- `eventFilters` takes exact `ConvaiManager.Events` member names. Useful ones: `OnConnected`, `OnDisconnected`, `OnSessionError`, `OnCharacterReady`, `OnCharacterSpeechStateChanged`, `OnCharacterTurnCompleted`, `OnPlayerSpeakingStateChanged`, `OnMicMuteChanged`, `OnVadSttStateChanged`, `OnCharacterActionReceived`, `OnServerCommandResultReceived` (every server answer, including context-update and vision answers), `OnConversationTargetChanged`, `OnConversationAvailabilityChanged`, `OnRoomRosterChanged`. An empty list records every event.
- Recording begins at `Start` and holds at most 256 entries in editor memory; nothing spoken before `Start` can be recovered. The trace clears on Play Mode exit and domain reload.
- `captureTranscripts=true` adds `TranscriptEntryChanged` entries, one per history change from `ConvaiManager.Transcripts` (`changeKind`, `entryId`, `speakerType`, `outcome`, `textLength`, character id for character entries, and `transcriptText`), and `CharacterSpokenLine` entries (character id and `textLength`, never the text). Both have the category `Transcript`. Leave it `false` unless the user asked for the words.

### `Convai.ConfigureNarrative` (`Convai_ConfigureNarrative`)

Uses [Feature authoring results](#feature-authoring-results).

- Input: `characterInstanceId`, `managerHostInstanceId`, `sections[]`, `templateKeys[]`, `triggers[]` (shapes in the tool schema), `dryRun`.
- Upserts Unity-side configuration by section ID, key, and trigger identity. Never contacts the backend.

### `Convai.DiagnoseNarrative` (`Convai_DiagnoseNarrative`)

- Input: `characterInstanceId`, `includeInactive`, `includeContent` (default `false`; narrative text stays hidden unless the user asked for it).
- Looks only at the managers and triggers bound to this character. Returns the Narrative Design checks the Troubleshooter and the manager and trigger Inspectors show, as `issues` keyed by finding id: `convai.narrative.manager.missing` (an `Error` here, `Info` in the Troubleshooter because triggers work without a manager), `convai.narrative.manager.duplicate`, `convai.narrative.manager.character-invalid`, `convai.narrative.manager.version-changed`, `convai.narrative.manager.version-invalid`, `convai.narrative.section.duplicate`, `convai.narrative.section.orphaned`, `convai.narrative.template-key.duplicate`, `convai.narrative.sync.failed`, `convai.narrative.trigger.character-invalid`, `convai.narrative.trigger.id-missing`, `convai.narrative.trigger.player-tag-invalid`, `convai.narrative.trigger.player-layer-empty`, `convai.narrative.trigger.validation`, `convai.narrative.trigger.collider-missing` and `convai.narrative.trigger.collider-not-trigger`. `ready` is true when no issue is a warning or an error. Also returns local configuration and sanitized runtime state. A manager with no character, or a trigger with no character and Auto Resolve Character off, belongs to no character; `Convai.ValidateSetup` reports it once as `scene.narrative.manager-unbound.<name>` or `scene.narrative.trigger-unbound.<name>`. Never contacts the backend.

## Long-term memory tools

Both contact the Convai service with the project's API key, because memory settings belong to the character, not the scene. Neither returns memories or end-user IDs. See [long-term memory](../references/long-term-memory.md).

### `Convai.GetCharacterMemorySettings` (`Convai_GetCharacterMemorySettings`)

- Input: `characterInstanceId` (0 uses the only character in the active scene) or `characterId` for a character not in the scene.
- Read-only. Returns `characterId`, `memoryEnabled`, `endUserIdRequirement` (`required` or `optional`), and `pinnedVersion` with a note when the character connects to a pinned version.
- Without an API key it fails without sending a request.

### `Convai.SetCharacterMemorySettings` (`Convai_SetCharacterMemorySettings`)

- Input: the same character selection, `enabled` and/or `endUserIdRequirement` (omit one to keep it), and `dryRun` (default `true`).
- Use only when the user asked to change memory. The change applies to every app that uses the character, from the next connect; it is not undone by Unity Undo.
- The preview reads the current settings and lists `changes`; `dryRun=false` writes only those changes and keeps every other memory setting. A request that changes nothing writes nothing.
- A pinned version keeps its saved memory on/off; the end-user ID requirement applies to every version at once.

## Scene Auto Tagger tools

These tools run the **Convai** > **Scene Auto Tagger** pipeline: Convai Vision names and describes scene props, and the reviewed text becomes World Objects (`ConvaiWorldObject`). All work in Edit Mode only. `Convai.TagSceneObjects` and `Convai.DescribeSceneView` upload captured images and the guidance text to Convai, so call them only when the user asked to tag or describe the scene. See `Documentation/scene-auto-tagger.md`.

### `Convai.FindSceneTagCandidates` (`Convai_FindSceneTagCandidates`)

- Input: `objectInstanceIds` (omit to scan the active scene), `includeTagged` (default `false`), `excludePlainShapes` (default `true`), `minimumRelevance` (0–1; omit for the window's default), `limit` (default 100, up to 300).
- Read-only; uploads nothing. Returns `candidates` ranked by relevance, each with `instanceId`, `name`, `path`, `rendererCount`, `relevance`, `plainShape`, and `existing` World Object text (`authoredByHand` marks text the tagger will not replace), plus `skipped` counts. Characters and players are never candidates.
- Passing `objectInstanceIds` works like the window's Selected Objects: the relevance and plain-shape filters do not apply.

### `Convai.TagSceneObjects` (`Convai_TagSceneObjects`)

- Input: `targets[]` (`instanceId`, optional `note` up to 300 characters; up to 300 targets), `characterInstanceId` (0 uses the only character in the active scene) or `characterId`, `sceneDescription` (up to 800 characters), `focus` (up to 400), `quality` (`Fast` or `Accurate`), `includeLowInformation` (default `false`), `waitSeconds` (default 40, up to 50).
- Changes nothing in the scene. Each target is every active mesh under its GameObject, stopping at children that are World Objects or other targets.
- Starts a run and waits up to `waitSeconds`. `state` is `Running` (with `progress`) or `Completed`; while running, call `Convai.GetSceneTagRun` with the `runId`. Only one run can run at a time; a second start returns `RUN_IN_PROGRESS` with the running `runId`.
- A completed run lists every target with `status` (`Tagged`, `NotAnalyzed`, `NotEligible`, `CaptureFailed`, `LowInformation`, `AnalysisFailed`), the proposed `name` and `description` in full, `confidence`, and a `message` for objects that were not tagged. A run-level failure (`MISSING_API_KEY`, `UNAUTHORIZED`, `USAGE_LIMIT_REACHED`, `NATIVE_CORE_UNAVAILABLE`, `INVALID_REQUEST`) returns `success=false` with the same data.

### `Convai.GetSceneTagRun` (`Convai_GetSceneTagRun`)

- Input: `runId` (required), `waitSeconds` (default 40, up to 50), `cancel` (default `false`).
- Waits for, reads or cancels a run from `Convai.TagSceneObjects` or `Convai.DescribeSceneView`. A vision request already in flight finishes before a cancelled run stops.
- Runs last for this Editor session, and only the last eight are kept. A run ended by a script reload or entering Play Mode, or pushed out by newer runs, returns `RUN_NOT_FOUND`; one cancelled by request returns `RUN_CANCELLED`. Tag again in either case.

### `Convai.ApplySceneTags` (`Convai_ApplySceneTags`)

- Input: `runId` (required), `objects[]` (`instanceId`, optional replacement `name` and `description`; omit `objects` to apply every tagged object), `includeSpatialContext`, `enableGaze`, `createActionTargets` (all default `true`), `dryRun` (default `true`).
- The preview shows the text that would be written, fitted to the 64-character name and 320-character description limits (`shortened`), and notes objects whose hand-authored World Object is kept.
- `dryRun=false` writes everything in one Undo step and reports an `outcome` per object: `Applied`, `NotTagged`, `InvalidText`, `ObjectChanged` (moved or changed since capture; tag it again), `AuthoredMetadataPreserved`, `EditedComponentsPreserved`, or `LogicalGroupPreserved` (a group built in the window; edit it there). Marks the scene dirty and never saves it. Never generates standing positions.

### `Convai.DescribeSceneView` (`Convai_DescribeSceneView`)

- Input: `characterInstanceId` or `characterId` as above, `cameraInstanceId` (0 uses the last active Scene view), `waitSeconds`.
- Returns a short `name` and a `description` of the visible environment, up to 800 characters, to review and pass as `sceneDescription`. Changes nothing. Runs like `Convai.TagSceneObjects`, so it can return `Running`.

## Gaze tools

Configure and Mark Gaze Target results use [Feature authoring results](#feature-authoring-results); the diagnostic fields described below retain their diagnostic paths.

- Complete inputs, omission defaults and required flags are in the [input parameter table](#input-parameter-table).
- `Convai.DiagnoseGaze` answers "why isn't this character looking at me?". Read-only in Edit and Play Mode. Returns the preflight checks, the resolved head/neck/eye bone names, how the eyes are driven, the facing-direction angle, the profile in use, the optional components, the scene's gaze targets, and — in Play Mode — what the character is looking at right now.
- Each entry in `checks` has a `state` of `Ok`, `Info` (absent by choice), `Warning` (setup can fix it with `suggestedFix`, and gaze still works) or `Error` (gaze cannot run). Issue `severity` uses the same four words.
- Its `watches` block names which link decided the player: `PlayerAnchorProvider` (the Explicit Anchor on the character's Player Anchor), `MainCamera`, `GuessedCamera`, or `Unresolved`. This is the most common cause of wrong-looking gaze; read it before changing anything. `playerAnchorInstanceId` and the aim settings are saved on that Player Anchor, which `ConfigureGaze` adds when the character has none.
- `Convai.ConfigureGaze` adds the Gaze component and tunes eye-contact mode, focus fidelity, the player anchor, aim point, body-turn style, and the optional components. Edit Mode only; previews by default.
- Omitted settings are left unchanged. Omitting `capabilities` leaves the extras alone on a character that already has gaze, and gives a new one the recommended pair; passing an array sets the exact set, so `[]` removes them all.
- Neither tool creates or edits an asset. A character with no Gaze Profile is working, not broken — the response names `Assets → Create → Convai → Embodiment → Gaze Profile` rather than authoring one. Everything on the profile is out of scope for these tools.
- `Convai.MarkGazeTarget` adds or removes `ConvaiGazeTarget` on named GameObjects. The player publishes at priority 10, so a target above that outranks the player during conversation and the tool warns when you ask for it.

## Body animation tools

Configure and personality-tuning results use [Feature authoring results](#feature-authoring-results); the diagnostic fields described below retain their diagnostic paths.

- Complete inputs, omission defaults and required flags are in the [input parameter table](#input-parameter-table).
- `Convai.DiagnoseBodyAnimation` answers "why isn't this character doing anything?". Read-only in Edit and Play Mode. Returns the setup checklist, the troubleshooter findings, the rig's motion-scale calibration, the resolved animation content, the personality config and how many characters share it, movement settings, a per-behaviour breakdown, and — in Play Mode — layer weights, foot slide and the transition log.
- This module is **content-gated**, so read two fields before concluding anything is broken. `readiness.state` is `NotInstalled`, `Blocked` (the rig), `Inert` (no animation set) or `Working`. Each behaviour in `features` then carries its own `state`: `Working`; `NeedsContent` — set up, but this character has no clips for it; `ContentIdle` — the clips exist and the setting that plays them is off; `OffByChoice` — a shipped default, not a fault; `FallbackTier` — the preferred content is absent and a documented fallback is running, which is correct behaviour.
- Each entry in `checks` has a `state` of `Ok`, `Info`, `Warning` or `Error`, the same words issue `severity` uses, and a `suggestedFix` naming the Inspector action that fixes it (empty when there is none). A set authoring problem keeps its own severity, so a release blocker such as a non-looping idle or a missing upper-body mask is an `Error`. Each issue `code` is the finding id the Troubleshooter shows, such as `convai.body-animation.content.no-talk`.
- `Convai.ConfigureBodyAnimation` adds the component, assigns the shipped animation content, optionally adds movement, and tunes Speed Mode, Jog Beyond, Never Jog Under, Acceleration and turn rate. A requested `animationSetAssetPath` or `configAssetPath` is saved in a new profile for that character alone; an existing profile asset is never written. Edit Mode only; previews by default. Omitted settings are left unchanged. A character whose rig cannot host the module is told why and gets no component.
- Walk and jog speeds are deliberately not settable: the controller takes them from the animation content's measured clip speeds, which is what keeps the feet from sliding, and falls back to the config's Walk Speed and Jog Speed for unanalyzed clips. Diagnose reports the effective speeds and their source.
- Movement is genuinely optional. A character with no `ConvaiNavMeshLocomotion` idles, talks, gestures and points perfectly well; never report its absence as a fault.
- `Convai.InspectBodyAnimationContent` lists the Idle/Talk/Listen/Think pools, every action with the names and aliases `PlayAction` accepts, locomotion coverage across all 26 slots, and pointing directions. Call it before writing code that plays a gesture. Works from a character or straight from an Animation Set asset path.
- `Convai.TuneBodyAnimationPersonality` sets **How Expressive**, **How Calm**, **Keeps Busy When Alone** and the four character types. One config can be shared by many characters, so it copies the config for the named character first and returns `CONFIG_SHARED_CONSENT_REQUIRED` until you pass `makeConfigUnique`. A config only one character uses is written in place.
- Its `affectedInstanceIds` lists the config asset written. When it makes the personality unique, the list contains the new config first, followed by the new profile if one was created. A preview lists the existing config that would be written or copied, including when copy consent is still needed. The character GameObject is identified separately by `characterInstanceId`.
- No tool creates an Animation Set or Config, assigns or tags a clip, runs Measure Clips, generates an Upper Body Mask, or touches an Animator Controller. Responses name the Body Animation Editor mode or menu path that does. The personality tool's copy duplicates an existing asset, and the per-character profile Configure saves only references existing assets.

## Body language tools

Configure results use [Feature authoring results](#feature-authoring-results); the diagnostic fields described below retain their diagnostic paths.

- Complete inputs, omission defaults and required flags are in the [input parameter table](#input-parameter-table).
- `Convai.DiagnoseBodyLanguage` answers "why isn't this character moving?". Read-only in Edit and Play Mode. Returns the setup checklist, what the rig offers, which personality tunes the character and which behaviours it switches off, and — because this module shares the spine, shoulders and head with Body Animation and Gaze — a `coordination` block naming which other Convai modules are on the character and what each one changes.
- Each entry in `checks` has a `state` of `Ok`, `Info` (a legitimate rig without that bone), `Warning` (setup can fix it with `suggestedFix`) or `Error` (the module cannot run). A missing personality is a `Warning` when the project has one to assign; the character still works on the SDK defaults. Each issue `code` is the finding id the Troubleshooter shows, such as `convai.body-language.rig`.
- Read `coordination` before concluding anything is broken. Every one of those relationships degrades silently, so "the module is broken" and "another module is holding the pose" look identical from outside.
- `Convai.ConfigureBodyLanguage` adds the component and assigns a Body Language Profile the project already has. Edit Mode only; previews by default. A character whose rig cannot drive the module is told why and gets no component.
- `Convai.InspectBodyLanguagePersonalities` lists the profiles the project has, each one's expressiveness, the behaviours it switches off, and which characters already use it.
- No tool creates or edits a Body Language Profile. A character with no profile is working, not broken — it runs on the SDK defaults, and responses name the menu path that creates one.

## Emotion tools

Configure and personality-tuning results use [Feature authoring results](#feature-authoring-results); the diagnostic fields described below retain their diagnostic paths.

- Complete inputs, omission defaults and required flags are in the [input parameter table](#input-parameter-table).
- `Convai.DiagnoseEmotion` answers "why isn't this character's face doing anything?". Read-only in Edit and Play Mode. Returns the setup checklist, the troubleshooter findings, how the character detects feelings, which personality tunes it, what it rests at, a per-behaviour breakdown, and — in Play Mode — the live reading.
- `readiness.state` is `NotInstalled`, `Blocked` (no skinned mesh with blendshapes), `Inert` — set up, unblocked, and still never going to change expression because emotion detection is Off — or `Working`. `Inert` is the state that looks fine and is not.
- Each entry in `checks` has a `state` of `Ok`, `Info`, `Warning` or `Error`, the same words issue `severity` uses, and a `suggestedFix` naming the Inspector action that fixes it (empty when there is none). A missing personality is a `Warning`: the character works on the defaults, and the Inspector can create one. Each issue `code` is the finding id the Troubleshooter shows, such as `convai.emotion.detection-off`.
- **Never report a setting from its stored value; read the `behaviour` block.** Three settings look on and do nothing: a personality that did not come from a character type stores `false` for switches the documentation calls on by default; the four conversation-beat reactions only play when **Never Sits Perfectly Still** is on; and **Picks Up Other Characters' Moods** does nothing in a scene holding one character.
- Emotion detection has three settings and the user-facing words matter: **Responsive** updates while the reply is spoken and is the default, **Accurate** reads the whole reply once and works in any language, **Off** means the character never receives anything to feel. Use these UI labels for setup explanations; use internal names such as NRCLex or LLM when relevant to a technical question.
- `restingMood.decidedBy` names which link of the chain won: `ProfileBaseline`, `InitialMoodOverride`, `ForcedNeutralOverride` — an override deliberately forcing a neutral rest, which suppresses the personality rather than falling through to it — or `None`. In Play Mode the live value is reported beside the authored one, because a runtime `SetMood` call and mood drift are indistinguishable from outside the runtime.
- `Convai.ConfigureEmotion` adds the component, assigns an existing personality, and sets emotion detection and this character's own resting mood. Edit Mode only; previews by default. It writes only fields on the character, so it can never restyle another character.
- `Convai.InspectEmotionPersonalities` lists the personalities the project has, each one's character type, what it rests at, whether it ships with the SDK, and which characters use it.
- `Convai.TuneEmotionPersonality` sets character type, resting mood, expression strength and speed, and the feel switches. These live on a personality that may be shared, so it returns `PERSONALITY_SHARED_CONSENT_REQUIRED` until you pass `makePersonalityUnique`, then gives the character its own copy and writes only that. A personality only one character uses and that does not ship with the SDK is written in place.
- No tool creates a personality from nothing, edits a shared or SDK-shipped personality in place, or authors an emotion vocabulary or expression recipe. Responses name the Emotion Editor or the setup route that does.

## Embodiment tools

Configure results use [Feature authoring results](#feature-authoring-results); the diagnostic fields described below retain their diagnostic paths.

Embodiment is the layer the five expressive features share: the rig they all depend on, and the preset that hands each one its settings. **Reach for these first** — before you know which feature a question is about.

- Complete inputs, omission defaults and required flags are in the [input parameter table](#input-parameter-table).
- `Convai.DiagnoseEmbodiment` surveys one character end to end: the rig, every feature it has, which of them will actually do something, its preset, and — in Play Mode — what it is doing right now. Read-only. Each entry in `capabilities` names that feature's own `configureTool` and `diagnoseTool`, so one call tells you which tool to reach for next.
- `readiness` uses one vocabulary for the character and for every feature: `NotInstalled`, `Blocked`, `Inert`, `Working`. `NotInstalled` is usually a deliberate choice, not a fault — a character that should not gesture is correctly configured without Body Animation. `Blocked` means the rig cannot support it. `Inert` means set up, unblocked, and still nothing visible will happen; `blocker` says why in one sentence.
- Read `rig` before concluding a feature is broken. Every feature depends on it, and a face rig Convai could not recognize confidently is the documented usual cause of "expression does nothing" — the fix is the **Character Rig** component's convention or a **Custom Rig Convention Map**, not the feature.
- `Convai.ConfigureEmbodiment` works out the rig now instead of at runtime, adds the features you name, and assigns an existing preset — one collapsed undo step. Edit Mode only; previews by default. Each feature is added through its own setup, so Gaze added here gets the same capabilities and camera wiring as `Convai.ConfigureGaze` gives a fresh character; every other knob belongs to the feature's own Configure tool.
- `Convai.InspectEmbodimentPresets` lists the presets the project has, each one's validity verdict and entries, plus every feature a preset can carry and the menu path that creates its settings asset.
- No tool creates or edits a preset or a settings asset. A feature with no settings asset is working, not unfinished — it runs on Convai's built-in defaults, and responses name the menu path that creates one.
- The same survey reaches `Convai.InspectScene` and `Convai.ValidateSetup`: every character's `modules` list carries the readiness word and blocker for each feature, and for the Embodiment layer itself.

## Error handling

- `PLAY_MODE_ACTIVE`: authoring tools require Edit Mode. For an authorized authoring task, exit Play Mode and retry unless the user restricted mode changes. For diagnosis-only requests, continue read-only diagnosis.
- Invalid or missing IDs: inspect again; never fall back to a name guess.
- Missing credentials: complete independent offline authoring and direct the user to Project Settings. Recheck credential presence after the user reports configuring it; do not poll unchanged status.
- Compilation or domain reload: wait for Editor readiness, then repeat the last read-only inspection before continuing.

## Input parameter table

The table lists every request argument and nested member. `[]` identifies array elements, so `definitions[].name` is the name inside each definition. Types describe values sent by the client; object IDs remain strings. For `SimulateAction.parameters`, send an object even though Pipeline advertises a string, as explained above.

The default column is the value in a fresh request when the argument is omitted. `null` usually leaves an authored setting unchanged; it is not the default of a newly created scene component. Required flags describe what the client must supply, independently of the value shown in the default column. Nested required flags apply when that object is supplied. The four `timeout` rows are client timeouts, separate from request-owned `timeoutSeconds`.

Numeric limits repeat the explicitly declared minimum and maximum. Additional string lengths, list sizes, conditional requirements and scene rules are described in the tool sections and exposed schema.

<!-- MCP INPUT CONTRACT -->
| Tool | Parameter | Type | Default when omitted | Required | Choices | Numeric limits |
| --- | --- | --- | --- | --- | --- | --- |
| Convai.ApplySceneTags | createActionTargets | boolean | true | no | - | - |
| Convai.ApplySceneTags | dryRun | boolean | true | no | - | - |
| Convai.ApplySceneTags | enableGaze | boolean | true | no | - | - |
| Convai.ApplySceneTags | includeSpatialContext | boolean | true | no | - | - |
| Convai.ApplySceneTags | objects | object[] | null | no | - | - |
| Convai.ApplySceneTags | objects[].description | string | null | no | - | - |
| Convai.ApplySceneTags | objects[].instanceId | string | 0 | yes | - | - |
| Convai.ApplySceneTags | objects[].name | string | null | no | - | - |
| Convai.ApplySceneTags | runId | string | null | yes | - | - |
| Convai.ConfigureActions | characterInstanceId | string | 0 | yes | - | - |
| Convai.ConfigureActions | characters | object[] | [] | no | - | - |
| Convai.ConfigureActions | characters[].description | string | "" | no | - | - |
| Convai.ConfigureActions | characters[].gameObjectInstanceId | string | 0 | yes | - | - |
| Convai.ConfigureActions | characters[].name | string | "" | yes | - | - |
| Convai.ConfigureActions | definitions | object[] | [] | no | - | - |
| Convai.ConfigureActions | definitions[].answerDelivery | string | null | no | UseCharacterSetting, RememberOnly, MentionIfRelevant, TellThePlayer | - |
| Convai.ConfigureActions | definitions[].category | string | null | no | - | - |
| Convai.ConfigureActions | definitions[].delayAfterBotSpeechSeconds | number | 0 | no | - | min 0 |
| Convai.ConfigureActions | definitions[].description | string | "" | no | - | - |
| Convai.ConfigureActions | definitions[].enabled | boolean | null | no | - | - |
| Convai.ConfigureActions | definitions[].executorInstanceId | string | 0 | no | - | - |
| Convai.ConfigureActions | definitions[].failurePolicy | string | null | no | UseDispatcherDefault, StopBatch, ContinueBatch | - |
| Convai.ConfigureActions | definitions[].name | string | "" | yes | - | - |
| Convai.ConfigureActions | definitions[].parameters | object[] | null | no | - | - |
| Convai.ConfigureActions | definitions[].parameters[].choices | string[] | null | no | - | - |
| Convai.ConfigureActions | definitions[].parameters[].connector | string | null | no | - | - |
| Convai.ConfigureActions | definitions[].parameters[].description | string | "" | no | - | - |
| Convai.ConfigureActions | definitions[].parameters[].name | string | "" | yes | - | - |
| Convai.ConfigureActions | definitions[].parameters[].type | string | Auto | no | Auto, Reference, String, Number, Bool, Choice | - |
| Convai.ConfigureActions | definitions[].targetRequirement | string | None | no | None, Object, Character, Either | - |
| Convai.ConfigureActions | definitions[].timeoutSeconds | number | 0 | no | - | min 0 |
| Convai.ConfigureActions | definitions[].waitForBotSpeech | boolean | false | no | - | - |
| Convai.ConfigureActions | dryRun | boolean | true | no | - | - |
| Convai.ConfigureActions | initialAttentionObject | string | "" | no | - | - |
| Convai.ConfigureActions | objects | object[] | [] | no | - | - |
| Convai.ConfigureActions | objects[].description | string | "" | no | - | - |
| Convai.ConfigureActions | objects[].gameObjectInstanceId | string | 0 | yes | - | - |
| Convai.ConfigureActions | objects[].name | string | "" | yes | - | - |
| Convai.ConfigureBodyAnimation | accelerationMetersPerSecondSquared | number | null | no | - | - |
| Convai.ConfigureBodyAnimation | animationSetAssetPath | string | null | no | - | - |
| Convai.ConfigureBodyAnimation | autoJogDistanceMeters | number | null | no | - | - |
| Convai.ConfigureBodyAnimation | characterInstanceId | string | 0 | yes | - | - |
| Convai.ConfigureBodyAnimation | configAssetPath | string | null | no | - | - |
| Convai.ConfigureBodyAnimation | dryRun | boolean | true | no | - | - |
| Convai.ConfigureBodyAnimation | includeMovement | boolean | true | no | - | - |
| Convai.ConfigureBodyAnimation | minJogDistanceMeters | number | null | no | - | - |
| Convai.ConfigureBodyAnimation | profileAssetPath | string | null | no | - | - |
| Convai.ConfigureBodyAnimation | rotationDegreesPerSecond | number | null | no | - | - |
| Convai.ConfigureBodyAnimation | speedProfile | string | null | no | Walk, Jog, Auto | - |
| Convai.ConfigureBodyLanguage | assignDefaultPersonality | boolean | false | no | - | - |
| Convai.ConfigureBodyLanguage | characterInstanceId | string | 0 | yes | - | - |
| Convai.ConfigureBodyLanguage | dryRun | boolean | true | no | - | - |
| Convai.ConfigureBodyLanguage | personalityAssetPath | string | null | no | - | - |
| Convai.ConfigureCharacter | addAudioOutput | boolean | true | no | - | - |
| Convai.ConfigureCharacter | characterId | string | "" | no | - | - |
| Convai.ConfigureCharacter | characterName | string | "" | no | - | - |
| Convai.ConfigureCharacter | dryRun | boolean | true | no | - | - |
| Convai.ConfigureCharacter | managerInstanceId | string | 0 | no | - | - |
| Convai.ConfigureCharacter | targetInstanceId | string | 0 | yes | - | - |
| Convai.ConfigureConversationTargeting | clearInitialCharacter | boolean | null | no | - | - |
| Convai.ConfigureConversationTargeting | clearViewCamera | boolean | null | no | - | - |
| Convai.ConfigureConversationTargeting | dryRun | boolean | true | no | - | - |
| Convai.ConfigureConversationTargeting | includeAllCharacters | boolean | null | no | - | - |
| Convai.ConfigureConversationTargeting | includedCharacterInstanceIds | string[] | null | no | - | - |
| Convai.ConfigureConversationTargeting | initialCharacterInstanceId | string | null | no | - | - |
| Convai.ConfigureConversationTargeting | managerInstanceId | string | 0 | no | - | - |
| Convai.ConfigureConversationTargeting | maxAngle | number | null | no | - | - |
| Convai.ConfigureConversationTargeting | maxDistance | number | null | no | - | - |
| Convai.ConfigureConversationTargeting | proximityMargin | number | null | no | - | - |
| Convai.ConfigureConversationTargeting | switchDelaySeconds | number | null | no | - | - |
| Convai.ConfigureConversationTargeting | switchMargin | number | null | no | - | - |
| Convai.ConfigureConversationTargeting | targetingMode | string | null | no | LookAt, Proximity, Manual | - |
| Convai.ConfigureConversationTargeting | viewCameraInstanceId | string | null | no | - | - |
| Convai.ConfigureEmbodiment | capabilities | string[] | [] | no | - | - |
| Convai.ConfigureEmbodiment | characterInstanceId | string | 0 | yes | - | - |
| Convai.ConfigureEmbodiment | dryRun | boolean | true | no | - | - |
| Convai.ConfigureEmbodiment | presetAssetPath | string | "" | no | - | - |
| Convai.ConfigureEmbodiment | setUpRig | boolean | true | no | - | - |
| Convai.ConfigureEmotion | characterInstanceId | string | 0 | yes | - | - |
| Convai.ConfigureEmotion | dryRun | boolean | true | no | - | - |
| Convai.ConfigureEmotion | emotionDetection | string | null | no | Off, Accurate, Responsive | - |
| Convai.ConfigureEmotion | personalityAssetPath | string | "" | no | - | - |
| Convai.ConfigureEmotion | restingMood | string | "" | no | - | - |
| Convai.ConfigureEmotion | restingMoodStrength | number | null | no | - | - |
| Convai.ConfigureGaze | allowScriptedOverrides | boolean | null | no | - | - |
| Convai.ConfigureGaze | autoCreatePlayerAnchor | boolean | null | no | - | - |
| Convai.ConfigureGaze | bodyTurnStyle | string | null | no | SteppingTurn, SmoothRotation | - |
| Convai.ConfigureGaze | capabilities | string[] | null | no | PlayerAttention, AttentionGrounding, ReferentialGlances, JointAttention, CharacterGaze, PupilResponse | - |
| Convai.ConfigureGaze | characterInstanceId | string | 0 | yes | - | - |
| Convai.ConfigureGaze | clearPlayerAnchorOverride | boolean | null | no | - | - |
| Convai.ConfigureGaze | dryRun | boolean | true | no | - | - |
| Convai.ConfigureGaze | eyeContactMode | string | null | no | Natural, ConversationLock, AlwaysLock, SpeakingFocus | - |
| Convai.ConfigureGaze | focusFidelity | string | null | no | Social, Exact | - |
| Convai.ConfigureGaze | lockBlocksGlances | boolean | null | no | - | - |
| Convai.ConfigureGaze | playerAnchorAimMode | string | null | no | Auto, ExactTransform, LocalOffset | - |
| Convai.ConfigureGaze | playerAnchorAimOffset | object | null | no | - | - |
| Convai.ConfigureGaze | playerAnchorAimOffset.x | number | 0 | no | - | - |
| Convai.ConfigureGaze | playerAnchorAimOffset.y | number | 0 | no | - | - |
| Convai.ConfigureGaze | playerAnchorAimOffset.z | number | 0 | no | - | - |
| Convai.ConfigureGaze | playerAnchorInstanceId | string | null | no | - | - |
| Convai.ConfigureGaze | profileAssetPath | string | null | no | - | - |
| Convai.ConfigureGroupConversation | anchorInstanceId | string | null | no | - | - |
| Convai.ConfigureGroupConversation | clearAnchor | boolean | null | no | - | - |
| Convai.ConfigureGroupConversation | driveGaze | boolean | null | no | - | - |
| Convai.ConfigureGroupConversation | dryRun | boolean | true | no | - | - |
| Convai.ConfigureGroupConversation | members | object[] | null | no | - | - |
| Convai.ConfigureGroupConversation | members[].aliases | string[] | [] | no | - | - |
| Convai.ConfigureGroupConversation | members[].characterInstanceId | string | 0 | yes | - | - |
| Convai.ConfigureGroupConversation | overrides | object[] | null | no | - | - |
| Convai.ConfigureGroupConversation | overrides[].key | string | "" | yes | hearing_range_m, pause_hysteresis_m, address_radius_m, group_radius_m, gaze_dwell_threshold, lull_seconds, player_reply_wait_seconds, reply_to_question_window_seconds, empty_transcript_timeout_seconds, greeting_reentry_seconds, line_timeout_seconds | - |
| Convai.ConfigureGroupConversation | overrides[].useServerDefault | boolean | false | no | - | - |
| Convai.ConfigureGroupConversation | overrides[].value | number | null | no | - | - |
| Convai.ConfigureGroupConversation | playerDisplayName | string | null | no | - | - |
| Convai.ConfigureGroupConversation | sceneBrief | string | null | no | - | - |
| Convai.ConfigureGroupConversation | targetInstanceId | string | 0 | no | - | - |
| Convai.ConfigureGroupConversation | topics | object[] | null | no | - | - |
| Convai.ConfigureGroupConversation | topics[].id | string | "" | no | - | - |
| Convai.ConfigureGroupConversation | topics[].starterCharacterInstanceId | string | 0 | no | - | - |
| Convai.ConfigureGroupConversation | topics[].starterCharacterName | string | "" | no | - | - |
| Convai.ConfigureGroupConversation | topics[].text | string | "" | yes | - | - |
| Convai.ConfigureLipSync | characterInstanceId | string | 0 | yes | - | - |
| Convai.ConfigureLipSync | dryRun | boolean | true | no | - | - |
| Convai.ConfigureLipSync | latencyMode | string | Balanced | no | Balanced, UltraLowLatency, NetworkSafe, Custom | - |
| Convai.ConfigureLipSync | mappingAssetPath | string | "" | no | - | - |
| Convai.ConfigureLipSync | meshInstanceIds | string[] | [] | no | - | - |
| Convai.ConfigureLipSync | profile | string | "Auto" | no | - | - |
| Convai.ConfigureNarrative | characterInstanceId | string | 0 | yes | - | - |
| Convai.ConfigureNarrative | dryRun | boolean | true | no | - | - |
| Convai.ConfigureNarrative | managerHostInstanceId | string | 0 | no | - | - |
| Convai.ConfigureNarrative | sections | object[] | [] | no | - | - |
| Convai.ConfigureNarrative | sections[].sectionId | string | "" | yes | - | - |
| Convai.ConfigureNarrative | sections[].sectionName | string | "" | no | - | - |
| Convai.ConfigureNarrative | templateKeys | object[] | [] | no | - | - |
| Convai.ConfigureNarrative | templateKeys[].key | string | "" | yes | - | - |
| Convai.ConfigureNarrative | templateKeys[].value | string | "" | no | - | - |
| Convai.ConfigureNarrative | triggers | object[] | [] | no | - | - |
| Convai.ConfigureNarrative | triggers[].activationMode | string | Collision | no | Collision, Proximity, Manual, TimeBased | - |
| Convai.ConfigureNarrative | triggers[].hostInstanceId | string | 0 | no | - | - |
| Convai.ConfigureNarrative | triggers[].playerLayerMask | integer | -1 | no | - | - |
| Convai.ConfigureNarrative | triggers[].playerTag | string | "Player" | no | - | - |
| Convai.ConfigureNarrative | triggers[].proximityRadius | number | 3 | no | - | - |
| Convai.ConfigureNarrative | triggers[].timeDelay | number | 0 | no | - | - |
| Convai.ConfigureNarrative | triggers[].triggerId | string | "" | yes | - | - |
| Convai.ConfigureNarrative | triggers[].triggerName | string | "" | no | - | - |
| Convai.ConfigureNarrative | triggers[].triggerOnce | boolean | true | no | - | - |
| Convai.ConfigurePlayer | dryRun | boolean | true | no | - | - |
| Convai.ConfigurePlayer | managerInstanceId | string | 0 | no | - | - |
| Convai.ConfigurePlayer | playerId | string | "" | no | - | - |
| Convai.ConfigurePlayer | playerName | string | "Player" | no | - | - |
| Convai.ConfigurePlayer | targetInstanceId | string | 0 | yes | - | - |
| Convai.ConfigureRoom | connectOnStart | boolean | null | no | - | - |
| Convai.ConfigureRoom | dryRun | boolean | true | no | - | - |
| Convai.ConfigureRoom | inputMode | string | null | no | HandsFree, PushToTalk | - |
| Convai.ConfigureRoom | pushToTalkKey | string | null | no | - | - |
| Convai.ConfigureRoom | serverEndpoint | string | null | no | Connect, RoomSession, DemoConnect | - |
| Convai.ConfigureRoom | targetInstanceId | string | 0 | yes | - | - |
| Convai.ConfigureRoom | visionMode | string | null | no | Off, On | - |
| Convai.ConfigureTranscripts | characterIdFilter | string | "" | no | - | - |
| Convai.ConfigureTranscripts | dryRun | boolean | true | no | - | - |
| Convai.ConfigureTranscripts | hostInstanceId | string | 0 | no | - | - |
| Convai.ConfigureTranscripts | managerInstanceId | string | 0 | no | - | - |
| Convai.ConfigureTranscripts | mode | string | EventRelay | no | EventRelay, ChatUI, WorldSpaceChatUI | - |
| Convai.ConfigureTranscripts | speakerFilter | string | Any | no | Any, Player, Character | - |
| Convai.DescribeSceneView | cameraInstanceId | string | 0 | no | - | - |
| Convai.DescribeSceneView | characterId | string | null | no | - | - |
| Convai.DescribeSceneView | characterInstanceId | string | 0 | no | - | - |
| Convai.DescribeSceneView | waitSeconds | number | 40 | no | - | min 0, max 50 |
| Convai.DiagnoseActions | characterInstanceId | string | 0 | no | - | - |
| Convai.DiagnoseActions | includeInactive | boolean | true | no | - | - |
| Convai.DiagnoseBodyAnimation | characterInstanceId | string | 0 | no | - | - |
| Convai.DiagnoseBodyAnimation | includeRuntimeState | boolean | true | no | - | - |
| Convai.DiagnoseBodyLanguage | characterInstanceId | string | 0 | no | - | - |
| Convai.DiagnoseBodyLanguage | includeRuntimeState | boolean | true | no | - | - |
| Convai.DiagnoseConversation | characterInstanceId | string | 0 | no | - | - |
| Convai.DiagnoseConversation | includeInactive | boolean | true | no | - | - |
| Convai.DiagnoseConversation | includeRecentMultiCharacterEvents | boolean | false | no | - | - |
| Convai.DiagnoseEmbodiment | characterInstanceId | string | 0 | no | - | - |
| Convai.DiagnoseEmbodiment | includeCapabilities | boolean | true | no | - | - |
| Convai.DiagnoseEmbodiment | includeRuntimeState | boolean | true | no | - | - |
| Convai.DiagnoseEmotion | characterInstanceId | string | 0 | no | - | - |
| Convai.DiagnoseEmotion | includeRuntimeState | boolean | true | no | - | - |
| Convai.DiagnoseGaze | characterInstanceId | string | 0 | no | - | - |
| Convai.DiagnoseGaze | includeRuntimeState | boolean | true | no | - | - |
| Convai.DiagnoseLipSync | characterInstanceId | string | 0 | no | - | - |
| Convai.DiagnoseLipSync | includeRuntimeMetrics | boolean | true | no | - | - |
| Convai.DiagnoseNarrative | characterInstanceId | string | 0 | no | - | - |
| Convai.DiagnoseNarrative | includeContent | boolean | false | no | - | - |
| Convai.DiagnoseNarrative | includeInactive | boolean | true | no | - | - |
| Convai.DiagnoseTranscripts | includeText | boolean | false | no | - | - |
| Convai.DiagnoseTranscripts | managerInstanceId | string | 0 | no | - | - |
| Convai.FindSceneTagCandidates | excludePlainShapes | boolean | true | no | - | - |
| Convai.FindSceneTagCandidates | includeTagged | boolean | false | no | - | - |
| Convai.FindSceneTagCandidates | limit | integer | 100 | no | - | min 1, max 300 |
| Convai.FindSceneTagCandidates | minimumRelevance | number | null | no | - | - |
| Convai.FindSceneTagCandidates | objectInstanceIds | string[] | null | no | - | - |
| Convai.GetCharacterMemorySettings | characterId | string | null | no | - | - |
| Convai.GetCharacterMemorySettings | characterInstanceId | string | 0 | no | - | - |
| Convai.GetGuidance | topic | string | Overview | no | Overview, Setup, Actions, DynamicContext, Vision, Narrative, Embodiment, Events, Runtime, Gaze, BodyAnimation, BodyLanguage, Emotion, MultiCharacter, SceneTagging | - |
| Convai.GetProjectStatus | (none) | - | - | - | - | - |
| Convai.GetSceneTagRun | cancel | boolean | false | no | - | - |
| Convai.GetSceneTagRun | runId | string | null | yes | - | - |
| Convai.GetSceneTagRun | waitSeconds | number | 40 | no | - | min 0, max 50 |
| Convai.InspectBodyAnimationContent | animationSetAssetPath | string | null | no | - | - |
| Convai.InspectBodyAnimationContent | characterInstanceId | string | 0 | no | - | - |
| Convai.InspectBodyLanguagePersonalities | folderPaths | string[] | [] | no | - | - |
| Convai.InspectEmbodimentPresets | folderPaths | string[] | [] | no | - | - |
| Convai.InspectEmotionPersonalities | folderPaths | string[] | [] | no | - | - |
| Convai.InspectScene | includeInactive | boolean | true | no | - | - |
| Convai.MarkGazeTarget | aimOffset | object | null | no | - | - |
| Convai.MarkGazeTarget | aimOffset.x | number | 0 | no | - | - |
| Convai.MarkGazeTarget | aimOffset.y | number | 0 | no | - | - |
| Convai.MarkGazeTarget | aimOffset.z | number | 0 | no | - | - |
| Convai.MarkGazeTarget | baseRelevance | number | null | no | - | - |
| Convai.MarkGazeTarget | dryRun | boolean | true | no | - | - |
| Convai.MarkGazeTarget | fullRelevanceDistance | number | null | no | - | - |
| Convai.MarkGazeTarget | gameObjectInstanceIds | string[] | [] | yes | - | - |
| Convai.MarkGazeTarget | maxDistance | number | null | no | - | - |
| Convai.MarkGazeTarget | priority | integer | null | no | - | - |
| Convai.MarkGazeTarget | remove | boolean | false | no | - | - |
| Convai.SendTextMessage | dryRun | boolean | true | no | - | - |
| Convai.SendTextMessage | playerInstanceId | string | 0 | no | - | - |
| Convai.SendTextMessage | text | string | "" | yes | - | - |
| Convai.SetCharacterMemorySettings | characterId | string | null | no | - | - |
| Convai.SetCharacterMemorySettings | characterInstanceId | string | 0 | no | - | - |
| Convai.SetCharacterMemorySettings | dryRun | boolean | true | no | - | - |
| Convai.SetCharacterMemorySettings | enabled | boolean | null | no | - | - |
| Convai.SetCharacterMemorySettings | endUserIdRequirement | string | null | no | required, optional | - |
| Convai.SetConversationTarget | characterInstanceId | string | 0 | yes | - | - |
| Convai.SetConversationTarget | dryRun | boolean | true | no | - | - |
| Convai.SetConversationTarget | managerInstanceId | string | 0 | no | - | - |
| Convai.SetConversationTarget | timeout | number | 75 | no | - | - |
| Convai.SetConversationTarget | timeoutSeconds | number | 10 | no | - | min 0.1, max 60 |
| Convai.SetupConversationScene | characterId | string | "" | no | - | - |
| Convai.SetupConversationScene | characterInstanceId | string | 0 | no | - | - |
| Convai.SetupConversationScene | characterName | string | "Convai Character" | no | - | - |
| Convai.SetupConversationScene | connectOnStart | boolean | true | no | - | - |
| Convai.SetupConversationScene | createPlaceholders | boolean | true | no | - | - |
| Convai.SetupConversationScene | dryRun | boolean | true | no | - | - |
| Convai.SetupConversationScene | inputMode | string | HandsFree | no | HandsFree, PushToTalk | - |
| Convai.SetupConversationScene | managerInstanceId | string | 0 | no | - | - |
| Convai.SetupConversationScene | playerId | string | "" | no | - | - |
| Convai.SetupConversationScene | playerInstanceId | string | 0 | no | - | - |
| Convai.SetupConversationScene | playerName | string | "Player" | no | - | - |
| Convai.SetupMultiCharacterRoster | characterInstanceIds | string[] | null | yes | - | - |
| Convai.SetupMultiCharacterRoster | dryRun | boolean | true | no | - | - |
| Convai.SetupMultiCharacterRoster | initialCharacterInstanceId | string | 0 | no | - | - |
| Convai.SetupMultiCharacterRoster | managerInstanceId | string | 0 | no | - | - |
| Convai.SimulateAction | actionName | string | "" | yes | - | - |
| Convai.SimulateAction | characterInstanceId | string | 0 | yes | - | - |
| Convai.SimulateAction | parameters | object | {} | no | - | - |
| Convai.SimulateAction | target | string | "" | no | - | - |
| Convai.SimulateAction | timeout | number | 75 | no | - | - |
| Convai.SimulateAction | timeoutSeconds | number | 10 | no | - | min 0.1, max 60 |
| Convai.SimulateConversationTargeting | includeInactive | boolean | true | no | - | - |
| Convai.SimulateConversationTargeting | managerInstanceId | string | 0 | no | - | - |
| Convai.SimulateConversationTargeting | viewCameraInstanceId | string | 0 | no | - | - |
| Convai.TagSceneObjects | characterId | string | null | no | - | - |
| Convai.TagSceneObjects | characterInstanceId | string | 0 | no | - | - |
| Convai.TagSceneObjects | focus | string | null | no | - | - |
| Convai.TagSceneObjects | includeLowInformation | boolean | false | no | - | - |
| Convai.TagSceneObjects | quality | string | Fast | no | Fast, Accurate | - |
| Convai.TagSceneObjects | sceneDescription | string | null | no | - | - |
| Convai.TagSceneObjects | targets | object[] | null | yes | - | - |
| Convai.TagSceneObjects | targets[].instanceId | string | 0 | yes | - | - |
| Convai.TagSceneObjects | targets[].note | string | null | no | - | - |
| Convai.TagSceneObjects | waitSeconds | number | 40 | no | - | min 0, max 50 |
| Convai.TraceRuntimeEvents | captureTranscripts | boolean | false | no | - | - |
| Convai.TraceRuntimeEvents | characterInstanceId | string | 0 | no | - | - |
| Convai.TraceRuntimeEvents | eventFilters | string[] | [] | no | - | - |
| Convai.TraceRuntimeEvents | limit | integer | 100 | no | - | min 1, max 256 |
| Convai.TraceRuntimeEvents | managerInstanceId | string | 0 | no | - | - |
| Convai.TraceRuntimeEvents | operation | string | Read | no | Start, Read, Clear, Stop | - |
| Convai.TuneBodyAnimationPersonality | archetype | string | null | no | Composed, Warm, Energetic, Reserved | - |
| Convai.TuneBodyAnimationPersonality | characterInstanceId | string | 0 | yes | - | - |
| Convai.TuneBodyAnimationPersonality | dryRun | boolean | true | no | - | - |
| Convai.TuneBodyAnimationPersonality | howCalm | number | null | no | - | - |
| Convai.TuneBodyAnimationPersonality | howExpressive | number | null | no | - | - |
| Convai.TuneBodyAnimationPersonality | howOftenSeconds | number | null | no | - | - |
| Convai.TuneBodyAnimationPersonality | keepsBusyWhenAlone | boolean | null | no | - | - |
| Convai.TuneBodyAnimationPersonality | makeConfigUnique | boolean | false | no | - | - |
| Convai.TuneEmotionPersonality | characterInstanceId | string | 0 | yes | - | - |
| Convai.TuneEmotionPersonality | characterType | string | null | no | Composed, Warm, Energetic, Reserved | - |
| Convai.TuneEmotionPersonality | dryRun | boolean | true | no | - | - |
| Convai.TuneEmotionPersonality | howQuicklyItReacts | number | null | no | - | - |
| Convai.TuneEmotionPersonality | howStronglyItShows | number | null | no | - | - |
| Convai.TuneEmotionPersonality | makePersonalityUnique | boolean | false | no | - | - |
| Convai.TuneEmotionPersonality | moodFollowsConversation | boolean | null | no | - | - |
| Convai.TuneEmotionPersonality | neverSitsPerfectlyStill | boolean | null | no | - | - |
| Convai.TuneEmotionPersonality | picksUpOtherCharactersMoods | boolean | null | no | - | - |
| Convai.TuneEmotionPersonality | restingMood | string | "" | no | - | - |
| Convai.TuneEmotionPersonality | restingMoodStrength | number | null | no | - | - |
| Convai.TuneEmotionPersonality | showsMoreThanOneEmotion | boolean | null | no | - | - |
| Convai.UpdateCharacterRoster | characterInstanceId | string | 0 | yes | - | - |
| Convai.UpdateCharacterRoster | dryRun | boolean | true | no | - | - |
| Convai.UpdateCharacterRoster | operation | string | Add | no | Add, Remove | - |
| Convai.UpdateCharacterRoster | replacementTargetCharacterInstanceId | string | 0 | no | - | - |
| Convai.UpdateCharacterRoster | roomManagerInstanceId | string | 0 | no | - | - |
| Convai.UpdateCharacterRoster | timeoutSeconds | number | 15 | no | - | min 0.1, max 15 |
| Convai.ValidateSetup | scope | string | All | no | All, Project, Scene | - |
| Convai.WaitForCharacterReady | characterInstanceId | string | 0 | yes | - | - |
| Convai.WaitForCharacterReady | roomManagerInstanceId | string | 0 | no | - | - |
| Convai.WaitForCharacterReady | timeout | number | 75 | no | - | - |
| Convai.WaitForCharacterReady | timeoutSeconds | number | 30 | no | - | min 0.1, max 60 |
| Convai.WaitForMultiCharacterState | expectedActiveCharacterInstanceId | string | 0 | no | - | - |
| Convai.WaitForMultiCharacterState | expectedRosterSize | integer | -1 | no | - | min -1 |
| Convai.WaitForMultiCharacterState | managerInstanceId | string | 0 | no | - | - |
| Convai.WaitForMultiCharacterState | minimumRosterEpoch | integer | -1 | no | - | min -1 |
| Convai.WaitForMultiCharacterState | minimumRouteEpoch | integer | -1 | no | - | min -1 |
| Convai.WaitForMultiCharacterState | requireAllCharactersReady | boolean | false | no | - | - |
| Convai.WaitForMultiCharacterState | requireConversationAvailable | boolean | false | no | - | - |
| Convai.WaitForMultiCharacterState | timeout | number | 75 | no | - | - |
| Convai.WaitForMultiCharacterState | timeoutSeconds | number | 30 | no | - | min 0.1, max 60 |
<!-- END MCP INPUT CONTRACT -->
