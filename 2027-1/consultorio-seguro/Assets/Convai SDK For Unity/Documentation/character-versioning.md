# Character versioning

This page covers how a Convai Character selects a released character version, which requests use that selection, and its limitations. Read it when you pin a character to a release.

In **Convai Character** > **Identity**, use the **Character Version** dropdown:

- **Live** (default): uses the character's current version. Before the releases load, the bare character ID is used, which also works for characters with no released versions.
- A released version, such as `1.0` or `1.2.3`, pins that exact release. The newest release is labeled `(Latest release)`, but selecting it pins that release; it does not follow future releases.

Live is always the first choice. Releases load automatically for the configured environment and project API key, in the order the Convai service returns them. Use **Refresh** after publishing a release or to retry a failed fetch.

There is no manual version field and no Draft or `-latest` alias option. Unity does not create or promote releases, and it never falls back from a pinned release to Live.

An empty list is normal for legacy or unreleased characters. Live remains usable. A refresh, empty response, or error never rewrites the saved selection. A saved pin missing from the current list stays visible as an unavailable entry; choose **Live** or another release explicitly. Changing character ID, credentials, or environment invalidates the list and ignores stale responses.

Loading errors distinguish invalid references (400), missing or invalid keys (401), access or entitlement restrictions (403), and characters not visible to the credential (404). A public character is still subject to the service's credential and workspace visibility rules.

## Migrating an earlier version-picker setup

Earlier saved Specific selections contain only a version label. Click **Refresh** and reselect those releases once to save their exact reference. Until then the Inspector shows an actionable warning and requests fail locally; Unity does not make up a reference or silently unpin the selection.

## Read the selection from code

The saved `CharacterId` remains the bare character ID for dashboard links, events, participant matching, and audio routing. `CharacterReference` exposes the validated request reference in code; `SelectedCharacterReference` exposes the saved selection. Neither is a visible Inspector field.

The multi-character versioning warning appears only when the scene contains more than one Convai Character, including inactive characters.

## Supported requests and limitations

- A single-character connection uses the selected version, including its retries. Changing the selection starts a new conversation context instead of resuming the previous one.
- **Fetch** (beside **Character Name**), character-owned Narrative reads, and narrative Inspector sync use the selected version unchanged. Live is not rewritten to draft for Inspector reads.
- Character reads use the selected version. Pinned reads never fall back. Memory, animation, and mutation APIs do not use the selected version.
- Live characters can be used in multi-character rooms, including characters added during play. A pinned release is refused before a multi-character room connects.
- Changing selection during a narrative fetch discards stale results. Sync narrative sections after changing selection; matching section IDs keep their existing event bindings.

Custom `IConvaiCharacterAgent` implementations send the bare character ID unless they also implement `ICharacterVersionSource`. Bare-ID custom authoring clients can still explicitly request draft reads; that behavior does not override character-owned Live selections.

## See also

- [Multi-character conversation](multi-character-conversation.md): rooms with more than one character.
- [Long-term memory](long-term-memory.md): how a pinned version decides whether memory is on.
- [REST API](rest-api.md): Character API reads and explicit revision selectors.
