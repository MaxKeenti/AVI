# Transcripts

The SDK keeps one canonical history of what the player and the characters say in a room, and a separate stream of live captions that follow each character's voice. The shipped transcript UI and your own views read both from `ConvaiManager.Transcripts`. Read it when you show chat history or subtitles, or drive gameplay from finished lines.

## Quick start

1. Open **Edit** > **Project Settings** > **Convai SDK** and check that **Runtime Defaults** > **Transcript System** is on (the default).
2. For a chat panel, drag `Prefabs/TranscriptUI/TranscriptUI_Chat.prefab` (or `TranscriptUI_Chat_WorldSpace.prefab`) from the SDK root into the scene.
3. For one character's captions, select the character and choose **Add Component** > **Convai** > **Convai Transcript Display**.
4. Assign a TextMesh Pro label to its **Transcript Text** field and leave **Mode** on **Captions**.
5. Enter Play Mode and talk to the character. The chat panel lists each turn, and the label shows the character's reply one sentence at a time as it is spoken.

## Components and menus

| Component | Type | Where | What it does |
| --- | --- | --- | --- |
| Chat transcript UI | `ChatTranscriptUI` | `Prefabs/TranscriptUI/TranscriptUI_Chat.prefab` | Reference chat panel built on the history; inserts rows in room order. |
| Convai Transcript Display | `ConvaiTranscriptDisplay` | **Add Component** > **Convai** > **Convai Transcript Display** | Shows one character's latest entry (**History**) or current caption (**Captions**) in a TextMesh Pro label. **Clear After (s)** hides a caption after its last update. |
| Transcript Events | `ConvaiTranscriptEventRelay` | **Add Component** > **Convai** > **Events** > **Transcript Events** | UnityEvents for entries. Wire gameplay to **Entry Finalized**, which fires once per entry; filter with **Speaker Filter** and **Character ID Filter**. |
| Transcript System | `ConvaiSettings` | **Edit** > **Project Settings** > **Convai SDK** > **Runtime Defaults** | Starting value of the transcript toggle that shows or hides the shipped transcript views. |

## Use it from code

| Member | Use |
| --- | --- |
| `ConvaiManager.Transcripts` (`TryGetTranscripts` while starting up) | The transcript facade. |
| `Subscribe` | Chat history: replays the current history, then delivers `TranscriptChangeBatch` values. |
| `SubscribeFinalized` | Each entry once, when it becomes final. Live only unless `Replay = true`. |
| `SubscribeCaptions`, `CurrentCaptions` | Live captions, at most one cue per speaker. |
| `CurrentTimeline`, `TryGetEntry`, `GetEntries(TranscriptQuery)`, `Export` | Read the history, page it by speaker, or export it. |
| `Health`, `ClearHistory` | Count what the bounded history holds, or clear it. |
| `IsPresentationEnabled`, `PresentationEnabledChanged` | Follow the transcript toggle in a custom view. |
| `ConvaiCharacter.OnSpokenLine` | One character's lines, one per sentence as it speaks them. |

A history renderer follows three rules: on `Reset` clear every row; on `Removed` remove the row; for every other change upsert the row keyed by `Entry.Id` and assign `Entry.Text`, which is the complete current text, never a delta to append.

```csharp
IDisposable chat = manager.Transcripts.Subscribe(batch =>
{
    foreach (TranscriptChange change in batch.Changes)
    {
        switch (change.Kind)
        {
            case TranscriptChangeKind.Reset: ClearChatRows(); break;
            case TranscriptChangeKind.Removed: RemoveChatRow(change.EntryId); break;
            default: UpsertChatRow(change.Entry.Id, change.Entry.Text, change.Entry.IsFinal); break;
        }
    }
});

IDisposable captions = manager.Transcripts.SubscribeCaptions(caption =>
{
    if (caption.State == TranscriptCaptionState.Cleared)
        RemoveSubtitle(caption.Speaker, caption.TurnId);
    else
        ShowSubtitle(caption.Speaker, caption.TurnId, caption.Text, caption.IsFinal);
});
```

Subscribe, clear and dispose on Unity's main thread; reads work from any thread. A callback that throws is logged and does not stop the other subscribers.

### Entries

- Each entry is `Added`, `Updated` while open, `Finalized` once, and `Corrected` if its text changes afterward. `IsFinal` means the entry closed normally; it does not mean the audio finished.
- A typed message is an entry from the moment it is sent, with its submission ID in `Entry.Correlation.SubmissionId`. `Outcome` `Aborted` with `AbortReason` `send_failed` means it never left the device; `Flags` `DeliveryUnknown` means no echo arrived within 30 s.
- A reply that calls tools stays one entry, with one `Entry.Segments` item per model round. In a group conversation, `Entry.Correlation.ConversationLineId` names the conversation line a character reply speaks.
- History is bounded: at most 500 final entries and 1,000,000 characters, the oldest final entries leaving as `Removed`. One entry's text stops at 32,768 characters with `Flags` `Truncated`, and at most 64 entries are open at once.
- Transcript Events' `TranscriptEntryRelayData.Order` is the entry's room-wide position. Insert rows by it, because a voice entry gets its text only when recognition returns.

### Captions

- `CurrentCaptions` holds at most one cue per speaker. A caption is `Active` while the speaker talks, then `Completed` or `Interrupted`; how long a finished caption stays on screen is up to your view.
- `SubscribeCaptions` options `Replay`, `IncludeOpen` and `IncludeFinal` all default to true. Remove a `Cleared` cue at once, after you match its speaker and `TurnId`, so a late cue cannot remove a newer reply.
- Where a caption has a history entry, its `TurnId` matches that entry's `Id`. `Timing` is `ServerProgress` when lines followed the voice and `SpeechActivity` otherwise.

## Which event to use

| You want | Use |
| --- | --- |
| Chat history, replay or a multiplayer log | `ConvaiManager.Transcripts.Subscribe` |
| A reaction once per finished line | `SubscribeFinalized`, or **Entry Finalized** on Transcript Events |
| Subtitles | `SubscribeCaptions`, or Convai Transcript Display with **Mode** set to **Captions** |
| Captions that follow the voice word by word | `CharacterTranscriptReceived` on `ConvaiManager.Events.Raw`, reading `SpokenProgress` where `SourceKind` is `BotOutput` |
| How much of a reply the player heard | `TranscriptEntry.SpokenExtent` and `SpokenText`, settled when the reply ends |
| One character's own lines | `ConvaiCharacter.OnSpokenLine` |
| What other players in the room said | `RemotePlayerTranscriptReceived` on `ConvaiManager.Events.Raw` |

`ConvaiManager.Events` raises no transcript text. The raw `CharacterTranscriptReceived` event is the history's input, not a UI source: do not rebuild history or captions from it, and use it only for word progress. Another player's speech never reaches `ConvaiManager.Transcripts`. [Working with events](working-with-events.md) has worked recipes for each row.

For word-by-word captions, `SpokenProgress.SpokenText` is what the player has heard so far, `RemainingText` what is still to come, and `Status` is `InProgress` or `Completed`. `OutputSegmentId` stays the same across the updates of one sentence, and `WillBeSpoken` is `false` for text the character shows but does not say. The last word does not always get an update, and a cut-short sentence gets no final one, so close captions when the reply ends (`OnCharacterTurnCompleted`).

## Service limits

The SDK works around these limits of the Convai service. They are observed behavior and can change; the SDK handles both cases.

| Limit | What the SDK does |
| --- | --- |
| Only realtime voice models echo a typed message with its submission ID | Matches other echoes to the typed message by its text, for up to 10 s; `Entry.Correlation.Quality` is then `Inferred` |
| The final text of a voice turn carries no utterance ID or timestamp | Attaches it to the open speech of the same speaker |
| A reply with character speech off gets no completion from the service | Completes it when its text ends, with `IsSynthesized` set |
| The service never sends the whole spoken text of a sentence, only word progress on voices that report word timings | Builds history from the text the character generated, and captions from that text and word progress |
| Text carries no sequence number | Orders text by arrival |

## Common pitfalls

- Chat rows duplicate or lose corrections: the view appends text or combines several transcript surfaces. Use one subscription per UI concern and assign `Entry.Text`.
- Live rows appear out of order: a voice entry gets its text only when recognition returns. Insert rows by `TranscriptEntryRelayData.Order`, as `ChatTranscriptUI` does.
- A custom view keeps showing text after the player hid transcripts: history and Transcript Events keep running while presentation is off. Follow `IsPresentationEnabled`.
- A caption never appears for a reply: replies with character speech off have a history entry but no caption.
- Rich text tags show up in the UI: transcript text is plain text. Set `TMP_Text.richText = false`.
- Transcript text appears in logs: entries, captions and other players' speech can contain what people said. Do not log them, and leave `captureTranscripts` off when you trace.

## Working with an AI coding agent

| Tool | What it does |
| --- | --- |
| `Convai.ConfigureTranscripts` | Adds Transcript Events, the chat UI or the world-space chat UI, with a dry run first. |
| `Convai.DiagnoseTranscripts` | Reports whether transcripts are ready, with the transcript views and relays it found; entry text only when asked. |
| `Convai.TraceRuntimeEvents` | Records runtime events in Editor memory; transcript text only with `captureTranscripts=true`. |

## See also

- [Working with events](working-with-events.md): recipes for captions, finished lines and reply completion.
- [API entrypoints](api-entrypoints.md): the recommended API for each task.
- [Group conversation](group-conversation.md): grouping entries by conversation line.
- [Project settings](project-settings.md): the Transcript System default.
