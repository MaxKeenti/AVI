# Narrative design

Narrative design connects a character's Narrative Design graph, authored on the Convai dashboard, to your scene. The character moves through sections as the story advances, your scene reacts to each section change, and gameplay fires triggers and fills template keys without hard-coded dialogue trees. Read it when a character follows a story and the scene must react to it or drive it.

Before you start, set the API key in **Edit** > **Project Settings** > **Convai SDK** and give the Convai Character a valid **Character ID**.

## Quick start

1. On the character's GameObject, choose **Add Component** > **Convai** > **Narrative Design Manager**.
2. In its **Character** section, assign the Convai Character.
3. In **Sync Status**, choose **Refresh** to load the character's sections from the Convai service.
4. For each section, bind **On Section Start** and **On Section End** to what the scene should do.
5. Where gameplay should fire a trigger, add **Add Component** > **Convai** > **Narrative Design Trigger**, pick the trigger and set its **Mode**.
6. Enter Play Mode. Section events fire as the character moves through the story, and triggers fire on their activation.

## Components and menus

| Component | Type | Where | What it does |
| --- | --- | --- | --- |
| Narrative Design Manager | `ConvaiNarrativeDesignManager` | **Add Component** > **Convai** > **Narrative Design Manager** | Syncs the character's sections, keeps their UnityEvents, raises them on section changes, and sends its **Template Keys** |
| Narrative Design Trigger | `ConvaiNarrativeDesignTrigger` | **Add Component** > **Convai** > **Narrative Design Trigger** | Sends a saved trigger on **Collision**, **Proximity**, **Time Based** or **Manual** activation |

## Use it from code

Every character exposes its narrative through `ConvaiCharacter.NarrativeDesign` (`IConvaiNarrativeDesign`).

| Member | What it does |
| --- | --- |
| `SetTemplateKey(key, value)`, `SetTemplateKeys(keys)` | Fills template keys; held until the character is ready, then sent |
| `InvokeTrigger(name)` | Sends a saved trigger by name; up to 16 are held until the character is ready |
| `InvokeEvent(text)` | Tells the character that something happened in the story |
| `InvokeSpeech(text)` | Makes the character say exact scripted speech |
| `FetchSectionsAsync()`, `FetchTriggersAsync()` | Reads the character's sections and triggers as `NarrativeFetchResult<T>` |
| `CurrentSectionId`, `OnSectionChanged` | The current section, and an event with the previous and new section IDs |
| `ConvaiNarrativeDesignManager.SendTemplateKeysUpdate()` | Sends the manager's Inspector keys again |
| `ConvaiNarrativeDesignTrigger.InvokeTrigger()`, `ResetTrigger()` | Fires the component's trigger, or lets a **Trigger Once** trigger fire again |

The calls that send return `false` for empty input or when the connected room refuses them.

```csharp
using System.Collections.Generic;
using Convai.Domain.Abstractions;
using Convai.Runtime.Components;
using UnityEngine;

public sealed class GateStory : MonoBehaviour
{
    [SerializeField] private ConvaiCharacter character;

    public void OnGateReached()
    {
        character.NarrativeDesign.SetTemplateKey("PlayerName", "Alex");
        character.NarrativeDesign.InvokeTrigger("open_gate");
    }

    public async void LogSections()
    {
        NarrativeFetchResult<List<NarrativeSectionInfo>> result =
            await character.NarrativeDesign.FetchSectionsAsync();
        if (!result.Success) { Debug.LogWarning(result.Error); return; }
        foreach (NarrativeSectionInfo section in result.Data)
            Debug.Log($"{section.SectionId}: {section.SectionName}");
    }
}
```

## Which API

| You want to tell the character | Use | What the Convai service does |
| --- | --- | --- |
| A story event the Narrative Design graph should react to | `character.NarrativeDesign.InvokeEvent(text)` | The text arrives as an `[An Event has occurred]` turn under the Trigger respond mode. When the character has Narrative Design, objectives can read it as `{trigger_message}`. Refused in a group conversation. |
| World or game state it should know about | `character.DynamicContext.AddEvent(text, reaction)` | The text joins the character's context and `reaction` decides whether it replies. The graph does not see it. |

The Trigger respond mode is set per room; see [Choose a respond mode](dynamic-context.md#choose-a-respond-mode).

## Runtime behavior

- **Refresh** updates section names and keeps the UnityEvents you configured.
- A section deleted on the Convai service stays in the manager as an orphaned entry, so its callbacks are not lost.
- Section events fire only for section changes of the manager's own character.
- The manager sends its **Template Keys** on Start and after `SetCharacter`. The character holds them until it is ready and sends them again after a reconnect. **Send To Server** sends edits made in Play Mode.
- In a multi-character room, keys and triggers wait until their character is the conversation target.

## Working with an AI coding agent

| Tool | What it does |
| --- | --- |
| `Convai.ConfigureNarrative` | Sets up sections, template keys and triggers in the scene for one character |
| `Convai.DiagnoseNarrative` | Reports the Narrative Design findings for one character's managers and triggers |

Both tools work on the scene only: `Convai.ConfigureNarrative` upserts sections, template keys and triggers, and neither tool fetches from or changes anything on the Convai service. To load sections from the service, choose **Refresh** on the manager.

## Common pitfalls

- The sections or triggers do not match the dashboard: the character has a pinned version selected, and narrative reads use that version. After you change the version selection, choose **Refresh** again; sections with the same IDs keep their event bindings.
- A section shows as orphaned: it was deleted on the Convai service. Remove it, or move its callbacks to a current section.
- `InvokeEvent` returns `false` in a group conversation: group conversations refuse story events.
- More than 16 triggers fire before the character is ready: the oldest are dropped, with one warning.
- Template keys do nothing: their names must match the template variables set up for the character on the Convai dashboard.

## See also

- [Dynamic context](dynamic-context.md): world state and events that the graph does not see
- [Character versioning](character-versioning.md): which version narrative reads use
- [API entrypoints](api-entrypoints.md): the other runtime entry points
- [Multi-character conversation](multi-character-conversation.md): conversation targets in a room with several characters
