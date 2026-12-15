# Runtime debug panels

Sample-only helpers for inspecting live SDK state. These live under `SamplesShared/` and are not part of the core SDK runtime.

## Recommended setup

Drag `Sample Debug Hub.prefab` into a sample scene. It provides a left-side launcher with accordion drawers for:

| Button | Panel | Shows |
| --- | --- | --- |
| Emotion | `EmotionStateDebugPanel` | emotion label from the Convai service, scale, resolved face output |
| Context | `DynamicContextDebugPanel` | dynamic-context state, events, attention, raw (advanced) updates, delivery state, acknowledgements |
| Vision | `VisionContextDebugPanel` | vision status/trigger controls for dynamic vision context |
| Body | `BodyLanguageDebugPanel` | body-language snapshot: dialogue state, rig, posture, breath, gestures, motion meter, trace |

Only one drawer is open at a time. Click the active button again to collapse it. **F4** turns the body-language layer on and off for A/B comparison, whether or not its drawer is open.

## Standalone prefabs

You can drag individual panels into a scene if you do not want the hub:

| Prefab | Shows |
| --- | --- |
| `Emotion State Debug Panel.prefab` | emotion pipeline debug overlay |
| `Dynamic Context Debug Panel.prefab` | dynamic-context controls overlay |

In single-character sample scenes, keep **Auto Resolve** enabled on each panel. In multi-character scenes, assign the target `ConvaiCharacter` and related controller or manager explicitly.

## Notes

- The LipSync sample scene ships `DynamicVisionContextSceneTool` (under `SamplesShared/Scripts/UI/Vision/`), a minimal immediate mode GUI (IMGUI) overlay for vision checks, instead of the hub. In other scenes, prefer the hub's **Vision** drawer; keep **Show Overlay** off when both are present.
- All debug UI scripts are in `SamplesShared/Scripts/UI/` and are safe to remove with the samples package.
