# Scene Auto Tagger

Scene Auto Tagger turns scene objects into reviewed Convai world objects. It runs in Edit Mode and sends selected object images to the Convai service through the bundled analysis library. It does not connect to the conversation room or start a conversation. Read it when you want characters to know scene objects without writing descriptions by hand.

## Try it

1. Configure credentials in **Edit** > **Project Settings** > **Convai SDK**.
2. Open **Convai** > **Scene Auto Tagger**. The **Setup** tab loads your account characters as a card grid with their avatars from the Convai dashboard; search by name and click a card. The list and avatars are saved in `Library/ConvaiSceneTagger`, so reopening the window does not download them again; choose **Refresh** after adding or renaming characters. **Open In Dashboard** opens the chosen character's dashboard page.
3. Add an optional scene description and description focus, then pick **Scope** and **Quality**. Turn on **Re-Analyze Tagged Objects** to include objects that already have Convai metadata. **Settings** holds **Minimum Local Relevance (%)**, the duplicate grouping mode, **Candidate Limit** (1 to 300), **Concurrent Requests** (1 to 6), **Exclude Plain Engine Shapes**, caching, debug captures and the runtime options that Apply uses. **Draft From Scene View** can suggest context from the current view. You can cancel the draft or edit its text.
4. Select **Explore Current Scene** or **Explore Selected Objects**. Explore finds objects, captures their views and analyzes them in one run. The first upload asks for consent. Accepting is stored in `EditorPrefs`, so it covers every project on this computer; declining asks again next time. While the run waits for the Convai service, queued rows show **Waiting** and the footer shows the elapsed time. If discovery finds nothing, the window stays in Setup and explains why (`No eligible objects found` or `No selected objects could be scanned`).
5. Review the completion summary in the right-hand pane. Its title is `Analysis Complete`, `Analysis Finished With Problems` or `Analysis Cancelled`, and it lists, by scene object name, the objects that need attention or were skipped. **Retry N Failed** analyzes the failed rows again, reusing saved images and recapturing rows that have no usable image. For a skipped low-detail capture, **Analyze Anyway** sends its retained image. **Inspect** opens a row, and picking any row closes the summary.
6. Click a row to inspect its image and suggested text. The list and detail panes scroll independently, and the **All**, **Ready**, **Needs Attention**, **Applied** and **Checked** filters narrow the list. Objects are included by default. The inclusion toggle controls Apply; the separate checkbox selects rows for the **…** menu. That menu shows eligible counts for **Include Checked**, **Exclude Checked**, **Analyze Checked With Notes**, **Analyze All Checked**, **Recapture & Analyze Checked** and **Remove Checked From This Review**. It also offers **Add Selected Scene Objects** and **Replace Row With Selected Children**, which swaps the inspected row for rows of the children you selected in the Hierarchy. Right-click a row for the same actions on that row alone. Space toggles the inspected row's checkbox, and double-click frames the object in the Scene view. Objects that already carry generated content show a **Standing Positions** card for generating or clearing their standing positions.
7. Select **Apply N**. Apply records one Undo group, preserves manually authored components and fields, records prefab overrides, and marks changed scenes dirty. The footer then summarizes the result, for example `Applied 3 objects, generated 4 standing points and skipped 2 conflicts. Save the scene to keep the changes.` Save the scenes when ready. The menu beside Apply offers **Release Applied Images**, **Remove Untouched Generated Content From Selected Objects** and **Show Analysis Library Version**. Undo and Redo refresh the applied state in the review.

When rows need attention or were skipped, a strip above the panes keeps their counts and reopens the summary. Search covers names, descriptions, notes, errors and sources. Drag the divider to resize the review panes. Once a review has rows, **Settings** > **Minimum AI Confidence (%)** with **Include Matching** includes completed suggestions at or above that confidence. The confidence is an uncalibrated estimate, so those suggestions still need review. **Reset Decisions** includes every unapplied suggestion again.

Each review freezes its character, quality and guidance. **Guidance Used** or **Images Only** shows those snapshots. Retries and added selections use them too. **Back To Setup** asks before discarding the review; applied scene objects remain in place.

The window and the API run in the Unity Editor on Windows x64 and macOS.

## Use it from code

`ConvaiSceneTagger` runs the same capture and analysis from your own Unity Editor code, for example to tag objects that a tool of yours has already chosen. It lives in `Convai.Editor.SceneTagging`; the request and result types live in `Convai.Runtime.SceneTagging`.

```csharp
using System.Linq;
using System.Threading.Tasks;
using Convai.Editor.SceneTagging;
using Convai.Runtime.SceneTagging;
using UnityEngine;

public static class SceneObjectTagger
{
    public static async Task TagAndApplyAsync(string characterId, params GameObject[] objects)
    {
        var request = new ConvaiSceneTagRequest
        {
            CharacterId = characterId,
            SceneDescription = "A small museum gallery",
            Focus = "What visitors can learn from each object",
        };
        for (int i = 0; i < objects.Length; i++)
            request.Targets.Add(new ConvaiSceneTagTarget("object-" + i, objects[i]));

        ConvaiSceneTagResult result = await ConvaiSceneTagger.TagAsync(request);
        if (!result.Succeeded)
        {
            Debug.LogError($"Tagging stopped ({result.Failure}): {result.Message}");
            return;
        }
        foreach (ConvaiSceneTagObjectResult item in result.Objects.Where(o => !o.IsTagged))
            Debug.LogWarning($"{item.Id} was not tagged ({item.Status}, {item.Failure}): {item.Message}");

        ConvaiSceneTagApplyResult applied = ConvaiSceneTagger.Apply(result.Objects);
        Debug.Log($"Applied {applied.AppliedCount} of {objects.Length} objects. Save the scene to keep them.");
    }
}
```

- Targets: each target has an ID that you own, unique within the request. It comes back unchanged on its result and is never sent to the Convai service. The anchor is the object that receives the metadata. By default the target is every active mesh renderer under the anchor. To tag several meshes that together form one object but do not share a parent, pass them explicitly: `new ConvaiSceneTagTarget("table", tableAnchor, tableRenderers)`. Targets never share meshes: a target stops at another target's anchor and at any object another target lists as an explicit renderer, including that object's children, and a request that gives two targets the same anchor or the same renderer is rejected as `InvalidRequest`. One target can have up to 4,096 renderers (`ConvaiSceneTagTarget.MaxRenderers`), the native camera planner's limit. Collection stops at child objects with their own `ConvaiWorldObject`; level of detail (LOD) groups use LOD0 only.
- Corrections: as with the window's **Analyze With Note**, `note` corrects one object's result, for example `"This is a reading lamp, not a microphone."`; the result reflects it unless the image clearly contradicts it. Notes can be up to 300 characters. Use `Focus` for guidance that applies to every object. Existing `ConvaiWorldObject` on an anchor is sent as the previous proposal, as in the window. If an object with a note comes back with that same name and description, the correction changed nothing: its result reports `AnalysisFailed` with `InvalidResponse`. Refine or clear the note and tag it again.
- Tagging changes nothing: `TagAsync` returns a result for each target, in request order, and leaves the scene untouched. The only exception is an invalid request, which returns `InvalidRequest` and no per-object results. Names and descriptions come back in full. Objects with identical meshes, materials and scale are captured once, and analyzed once unless their existing metadata or notes differ.
- Applying: `Apply` writes accepted results as `ConvaiWorldObject`, in one Undo step, with the same protections as the window. Hand-authored metadata, hand-edited generated components and logical groups built in the window are kept. Objects that moved or changed since capture are refused, so tag them again. Each result reports what happened. To apply your own wording, use `result.WithText(name, description)`. Text longer than the metadata limits (64 UTF-16 units for names, 320 for descriptions) is shortened to fit, as in the window. Apply marks scenes dirty but does not save them. `ConvaiSceneTagApplyOptions` turns spatial context, gaze and action targets on or off (all on by default). The API never generates standing positions.
- Scene description drafts: `DescribeViewAsync` does what the window's **Draft From Scene View** does: it describes what a camera, or the last active Scene view, shows. The description is capped at 800 characters, so after review it can be passed back as `SceneDescription`; nothing in the scene changes.
- Failures are values, not exceptions: `result.Failure` reports a run-level problem, and each object carries its own `Status`, plus a `Failure` when analysis failed. The methods throw only on misuse or cancellation: a null request, a call off the main thread or in Play Mode, or cancellation. `Apply` also throws on null items, on results that did not come from `TagAsync` in this Editor session, or on the same result twice. An object that is deleted, or whose scene closes, during capture does not throw; its result reports the `CaptureFailed` status and the run continues. So does an object that moves or changes while its request is in flight, because the response describes the old capture. `result.Succeeded` can be `true` while some objects failed, so check each object's `IsTagged`.

| Failure | Meaning | What to do |
| --- | --- | --- |
| `InvalidRequest` | Missing or malformed character ID, no targets or more than 300, a null target, empty or duplicate target IDs, a missing or shared anchor, an empty or destroyed renderer set, a renderer listed by two targets, text over its limit, an image the service refused, or (`DescribeViewAsync`) no camera and no open Scene view | Fix the request |
| `MissingApiKey` | No API key in **Edit** > **Project Settings** > **Convai SDK** | Save a key |
| `Unauthorized` | The key is invalid or cannot use this character | Check the key and the character's sharing |
| `UsageLimitReached` | The plan's usage limit is reached | Upgrade the plan or wait for the limit to reset |
| `RateLimited` | Still rate limited after three 20-second waits | Try again in a minute |
| `ServiceError`, `NetworkError` | Convai service error or timeout, or no usable response (the Convai service unreachable, or its response unreadable by the native client). `TagAsync` retries server (5xx) and no-response failures once in smaller groups without context cells; `DescribeViewAsync` reports them without retrying | Tag the failed objects again, or call `DescribeViewAsync` again; smaller requests usually succeed |
| `InvalidResponse` | The response did not match the object that was sent, or the response to a note repeated the previous name and description | Tag the object again, refining the note if it had one |
| `NativeCoreUnavailable` | Native libraries missing, damaged, or not supported on this operating system (OS) | Reimport the SDK from **My Assets** (Asset Store install) or reinstall the package (UPM install), then restart Unity |
| `CaptureFailed` | No usable image of the view (`DescribeViewAsync`). `TagAsync` reports capture problems per object as the `CaptureFailed` status instead, including an object deleted or its scene closed during capture | Pass another camera or open a Scene view; tag a failed object again |

`MissingApiKey`, `Unauthorized`, `UsageLimitReached` and `NativeCoreUnavailable` stop the run, because every later request would fail the same way. Objects that were never sent report `NotAnalyzed`. The window stops the same way and shows the reason on the rows it did not send.

Call the methods from the main thread in Edit Mode and `await` them. Never block on `Task.Result`, because capture waits for Editor frames. `TagAsync` reports progress through an optional `IProgress<ConvaiSceneTagProgress>`. Canceling, reloading scripts or entering Play Mode throws `OperationCanceledException`. A vision request already in flight finishes first. API runs are independent of the window, so canceling one leaves the other running.

The API does not include the window's review tools: retakes with an adjusted camera, name de-duplication, logical groups, the metadata cache and debug images. It uploads captured images and your guidance to the Convai service without asking, unlike the window's first-run prompt. If your tool runs it for other people, tell them what is uploaded and get their agreement in your own UI.

The API is Editor only on Windows and macOS, like the window. The request and result types are in the runtime assembly.

## Use it from an AI coding agent

AI coding agents connected through Unity CLI MCP, the Unity CLI's Model Context Protocol (MCP) server, can run the same pipeline with five Convai tools. Claude Code, Codex and other MCP clients can connect this way. The tools are:

1. `Convai.FindSceneTagCandidates` lists the objects the window would scan, ranked by relevance, with any World Object text they already have. It uploads nothing.
2. `Convai.DescribeSceneView` optionally drafts the scene description from the Scene view or a camera.
3. `Convai.TagSceneObjects` tags up to 300 objects, with the scene description, focus and per-object notes. It changes nothing in the scene. A large run takes longer than an agent's tool call, so it continues in the background: the call returns `Running` with a `runId`.
4. `Convai.GetSceneTagRun` waits for a run started by `Convai.TagSceneObjects` or `Convai.DescribeSceneView`, reads it or cancels it.
5. `Convai.ApplySceneTags` previews by default. With `dryRun=false` it writes the results, optionally with corrected text, through `ConvaiSceneTagger.Apply`, in one Undo step and with the same protections. It does not save the scene.

Tagging and drafting upload captured images and guidance to the Convai service without the window's first-run prompt, so the packaged skill runs them only when you ask it to tag or describe the scene. Runs last for the Editor session; a script reload or entering Play Mode ends them. The tools cover what the API covers, not the window's review tools. The skill's [Scene Auto Tagger](../AgentSkills/convai-unity-sdk/references/scene-tagging.md) reference has the order of calls, and the [Convai foundation tool reference](../AgentSkills/convai-unity-sdk/resources/foundation-tools.md) has the inputs and results.

## Review and retakes

| Control | What it does |
| --- | --- |
| **Analyze Saved Image** | Sends the saved image again. |
| **Analyze With Note** | Sends the saved image with correction guidance. Unresolved notes keep Apply disabled. |
| **Edit View** | Opens an isolated live preview. Drag to orbit, Shift-drag to pan, scroll to zoom. Camera movement sends no analysis request. |
| **Cancel** (**Edit View**) | Discards the unsaved camera adjustment. |
| **Reset View** | Restores the retained camera and lighting profile. |
| **Use View** | Reads back and retains the displayed view. It checks the row for batch analysis. The new image needs analysis before Apply. |
| **Use & Analyze** | Retains the view and starts analysis. |
| **Auto Recapture & Analyze** | Repeats automatic camera planning, capture and analysis. |
| **Retry N Failed** (completion summary) | Analyzes failed rows again. Rows with a usable image reuse it; the rest are recaptured first. |
| **Analyze Anyway** (completion summary) | Sends a skipped low-detail capture's saved image. |
| **…** > **Add Selected Scene Objects** | Adds or restores selected candidates and analyzes them without discarding the review. |
| **…** > **Replace Row With Selected Children** | Replaces the inspected row with rows for its children selected in the Hierarchy. The new rows need analysis before Apply. |
| **Remove From Review**, or **…** > **Remove Checked From This Review** | Removes rows without deleting scene objects. |

Review results survive closing and reopening the window in the same Editor session. Interactive previews are disposed when the window closes. Review text and images are not persisted across script reloads or entering Play Mode. The tooltip on the review summary strip notes this, and after a reload the window shows a **Previous Review Cleared** notice. Scene changes also invalidate active work; when the active scene changes, the window clears the review and returns to Setup. Cancellation stops queued requests and ignores late results; a native request already in progress must finish before its memory can be released or scripts reloaded.

A failed or canceled retake restores the previous usable image and proposal when there have been no newer manual edits or correction notes. Newer edits are preserved and the pending image remains blocked from Apply. Moving or changing an object during analysis invalidates its result; discover or add that object again.

Empty or unreadable automatic captures remain visible as failed review rows and are not uploaded. When a failed retake restores an older result, **View Failed Retake Image** shows the attempted capture. A failed correction request preserves the previous proposal; clear unresolved notes to use it again.

Refinement notes use at most 300 UTF-16 units, scene context 800 and description focus 400. Notes clear after a successful update. Applied suggestions and text awaiting analysis are locked.

New names use at most 64 UTF-16 units and descriptions 320. Normalization happens before review. Apply writes the approved text exactly and does not truncate existing manual runtime strings.

## Captures and analysis

Each object is captured in a temporary Preview Scene under isolated studio lighting, so it looks the same whatever the scene's lighting, and its scripts, scene lights and scene post-processing take no part. **Quality** set to **Fast** retains 768×768 images and **Accurate** retains 1024×1024 images; Accurate changes image detail, not the model, and **Concurrent Requests** (default 4, from 1 to 6) sets how many requests run at once. A rate-limited request is retried after up to three 20-second waits, a server or network failure is retried once in smaller groups, and other failures are reported on the row. Saved images share a 256 MiB budget, so when it is full, use **Release Applied Images** or remove reviewed rows to make room.

Built-in, Universal Render Pipeline (URP) 17.x and High Definition Render Pipeline (HDRP) 17.x are supported; the URP and HDRP capture adapters are off on 18.x and later.

## Runtime behavior

`ConvaiWorldObject` owns the approved name and description; edit them on its **World Object** component. Generated action targets reference that metadata. Optional gaze companions (`ConvaiGazeTarget`) refer to physical geometry. The character's current gaze target is reported to the Convai service only when the object is in its action config, which an action target provides. The `ConvaiAutoTagOwnership` component shows a read-only **Scene Auto Tagger Record** card: whether the generated text is unchanged since Apply, and how many components and standing positions it generated.

Exact analysis reuse, visual evidence comparison and logical grouping are separate operations. Verified groups can remain separate, use nearby clusters (10 m horizontal and 3 m vertical spans), or combine all verified members. Logical groups retain the physical members for gaze and navigation, and a new group's generated root sits at the center of its members. A request that names the group resolves to the member nearest the character, which is not always the one the player means, so keep objects separate when players need to tell them apart. Existing tour groups keep their existing behavior.

A group has one shared description. If included rows in the same group have different approved text, Apply preserves the scene and asks you to reconcile the text or keep the objects separate. Updating an existing group uses the newly approved proposal; manually edited group data remains protected.

While a character is in a conversation, it receives spatial facts about at most 24 tagged objects within 30 m, visible objects first and then the nearest, as silent [Dynamic context](dynamic-context.md) updates. A fact names the character it is measured from, as in `Chair: 3 m to Ava's left; visible to Ava; stationary`.

Every world object's name and description, action targets included, goes in the scene description. The connect request carries it whole, so every character the room creates receives it. Later changes are sent as updates, and the room refuses an update over 15 KiB, which leaves the room with the list it had. Apply warns when the action-target objects or characters list passes three quarters of that limit, and suggests turning off action targets for decorative objects.

Standing-position generation is off by default. It queries an existing NavMesh in 12 directions and retains at most two positions after clearance and visibility checks. It does not bake a NavMesh. Failed generation does not block metadata Apply. Manually edited points survive regeneration and cleanup. Runtime movement chooses a complete reachable path; Walk To and Lead Player walk onto exact standing points without their usual arrival offset, while gaze continues to target the physical object.

## Native libraries

Native files are Editor-only and are selected for the host Editor's operating system, whatever the player build target. Keep the analysis library and its matching HTTP helper beside each other. Restart Unity after replacing loaded libraries.

## Sample

The **Scene Auto Tagger** sample adds a sample scene generator. In an Asset Store install it is already at `Assets/Convai SDK For Unity/Samples/SceneTagger/`; in a UPM install, import it from the package's **Samples** tab in Package Manager. With an existing scene saved, run **Convai** > **Samples** > **Create Scene Auto Tagger Demo Scene**. It creates and saves a new additive fixture scene under a unique `Assets/SceneTaggerFixture` folder. It includes colored, dark, metallic, flat and duplicate objects plus manually authored metadata. Standing positions require an existing NavMesh. The sample does not configure a conversation or bake navigation automatically. The [Scene Auto Tagger sample](../Samples/SceneTagger/README.md) page walks through it.

## Common pitfalls

- The native libraries do not load on macOS: Gatekeeper can block a library from a browser-downloaded archive that carries the quarantine attribute. Remove the quarantine attribute from the downloaded files and restart Unity.
- `NativeCoreUnavailable` on a supported Editor: the native libraries are missing or damaged. Reimport the SDK from **My Assets** (Asset Store install) or reinstall the package (UPM install), then restart Unity.
- Your tool hangs on `Task.Result`: capture waits for Editor frames. Call the methods from the main thread and `await` them.
- The review is gone after a script reload or entering Play Mode: review text and images are not kept across either. Apply the rows you want before you reload scripts or enter Play Mode.

## See also

- [Dynamic context](dynamic-context.md): the updates that carry spatial facts to a character.
- [Actions authoring](actions-authoring.md): action targets and how characters act on tagged objects.
- [AI coding](ai-coding.md): connect an AI coding agent that runs the Convai tools listed above.
- The Scene Auto Tagger sample's `README.md`, in the sample's folder: the generated fixture scene.
