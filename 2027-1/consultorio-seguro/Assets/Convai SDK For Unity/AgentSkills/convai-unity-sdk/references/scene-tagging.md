# Scene Auto Tagger

The Scene Auto Tagger has Convai Vision name and describe scene props, then applies the text as World Objects (`ConvaiWorldObject`) with optional action and gaze targets, so characters know what is around them. Tagging and drafting upload captured images to Convai: run them only when the user asked to tag or describe the scene. Otherwise suggest the **Convai → Scene Auto Tagger** window.

Needs Edit Mode with the target scene open and active, a Convai API key saved in **Project Settings > Convai SDK**, and a Convai character: the only `ConvaiCharacter` in the scene, its instance ID, or its Character ID.

1. `Convai.FindSceneTagCandidates` lists the objects the window would scan, ranked by relevance. It uploads nothing; pass `objectInstanceIds` to check specific objects instead.
2. Optionally draft `sceneDescription` with `Convai.DescribeSceneView`.
3. Call `Convai.TagSceneObjects` with the chosen instance IDs (up to 300), `sceneDescription`, `focus`, and a `note` for each object that needs a correction. It changes nothing in the scene. When the result says `Running`, call `Convai.GetSceneTagRun` with its `runId` until it completes.
4. Show the user the proposed names and descriptions. Fix a wrong one by tagging it again with a note, or by passing corrected text to apply.
5. Preview `Convai.ApplySceneTags`, then apply with `dryRun=false` when the user asked to tag the scene. It is one Undo step, keeps hand-authored World Objects, and leaves the scene unsaved.
6. Run `Convai.ValidateSetup`. Save the scenes you changed unless the user restricts saves.

Inputs, results and error codes are in the Scene Auto Tagger section of the [tool contract](../resources/foundation-tools.md). Full reference: `Documentation/scene-auto-tagger.md`.
