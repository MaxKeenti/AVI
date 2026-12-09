# Long-term memory

Long-term memory lets a character remember a player across sessions. Memories are kept per character and per end user, and the end user is whatever `end_user_id` the game sends when it connects. Three things decide whether it works: who the player is, whether the character remembers, and whether memory is active. Read it when you want characters to remember players between sessions.

## Identify the player

Send the same `end_user_id` for the same person every time, on every device where you can. Pick one path:

| Your game | Use |
| --- | --- |
| No sign-in | Nothing. The SDK sends the device's ID, or a random ID it saves on first use. In the Editor every Play Mode session uses one saved ID per project. |
| Players sign in | `ConvaiManager.SetEndUserIdentityProvider(...)` with an `IEndUserIdentityProvider` that returns your account ID. Use `SetEndUserMetadataProvider(...)` for metadata such as `name`. |
| One connect for a known player | `RoomSessionConnectOptions.EndUserId` and `EndUserName`, passed to `ConvaiManager.ConnectAsync(options)`. To join an existing multi-character room, also set `JoinExistingMultiCharacterRoom` with its `RoomSessionId` or `SharedSessionKey`. Add `SetAuthToken(token)` on the same options when your server already issued a Convai token. |

Precedence: a value on the connect options wins over the providers, and a provider wins over the device ID. The SDK resolves this once per connect, and every retry of that connect sends the same identity.

The ID is not a secret and not proof of identity: anyone with your API key can connect as any end user. Never use a value shared by everyone (such as `-1`): every player sent with it shares one memory.

## Turn memory on for a character

Two settings on the character decide it. They apply to every app that uses the character, so change them deliberately on a shared character.

- **Long-Term Memory** turns memory on or off.
- **End-User ID** decides what happens to a connect that sends no ID while memory is on. **Required** (the default) refuses it with `connection.connect_end_user_id_required`; **Optional** serves it, but nothing from it is remembered.

Set both in the Convai Character Inspector under **Memory**, or from script with `ConvaiPlatformClient.UpdateMemorySettingsAsync`:

```csharp
using System.Threading.Tasks;
using Convai.PlatformApi;
using Convai.Runtime.Configuration;

public static class CharacterMemorySetup
{
    public static async Task<MemorySettings> TurnOnAsync(string characterId)
    {
        // Uses the API key and environment saved in Project Settings.
        using var client = new ConvaiPlatformClient(ConvaiRestOptionsFactory.CreatePlatformOptions());
        return await client.UpdateMemorySettingsAsync(
            characterId, enabled: true, endUserIdRequirement: EndUserIdRequirement.Optional);
    }
}
```

The client is in `Convai.PlatformApi`, which is not auto-referenced: the script needs an assembly definition (asmdef) that references `Convai.PlatformApi`, `Convai.Api.Transport` and `Convai.Runtime`. The same client lists and manages end users and memories; see [REST API](rest-api.md).

`UpdateMemorySettingsAsync` keeps every setting you do not pass. A character that connects through a pinned version (**Character Version** set to a specific release) takes memory on or off from that version's saved settings, so the switch does not change it; the **End-User ID** setting applies to every version at once.

## Check that memory works

After a connect, `ConvaiManager.CurrentLongTermMemoryStatus` says what the service reported:

| Status | Meaning |
| --- | --- |
| `Active` | Memory is on and the connection has an end user. The service does not check here whether your plan includes memory. |
| `SkippedNoEndUser` | Memory is on, but no end-user ID was sent, so nothing is remembered. The SDK logs this once. |
| `NotReported` | Memory is off for the character, or the room has several characters (memory still runs per character there). |

`ConvaiManager.CurrentEndUserId` is the ID the service confirmed. A connect can also fail with one of these codes:

| Code | Meaning |
| --- | --- |
| `connection.connect_end_user_id_required` | Memory is on with **End-User ID** set to **Required**, and no ID was sent. |
| `connection.connect_ltm_end_user_limit_reached` | The plan's limit of end users with memory is reached; this new end user cannot be added. |
| `connection.connect_ltm_not_configured` | The plan has no memory allowance. |

## See what a character remembers

To see what a character remembers, open **Convai** > **Home** and choose **Long-Term Memory**, or click **See What They Remember** in the Convai Manager Inspector during Play Mode. Memories are written in the background after each reply, so they can take a few seconds to appear. Deactivating an end user does not delete their memories: they stay stored but cannot be listed, and a later connect with the same ID starts with none. To remove them, delete them with each character first; **Forget End User** asks for that with every character you own.

## What the SDK sends

The name sent as `end_user_metadata.name` is chosen in this order: `EndUserName` on the connect, then a `name` already in the metadata, then `ConvaiPlayer.PlayerName`. The player's display name only fills a gap; it never replaces a name the metadata brings.

Each connect reads the ID, the metadata and the player's name once, when it starts, and keeps a copy. Retries and the rejoin-to-create fallback send that copy on both native and WebGL, so changing a provider, renaming the player or editing the dictionary you passed in affects the next connect, not the one in progress. The connect is refused as a configuration error, before anything is sent, when:

- the end-user ID is longer than 512 characters, or the name longer than 255 (what the service can store)
- the metadata `name` is not text
- a metadata value cannot be written as JSON (a Unity object or a self-referencing value, for example)
- two metadata keys are the same once surrounding spaces are trimmed

Blank IDs, blank keys and an empty dictionary are left out of the request.

## Player ID, end-user ID and speaker ID

Three identifiers describe the person playing, and each has a different owner:

| Identifier | Where it comes from | What uses it | Sent to Convai |
| --- | --- | --- | --- |
| `ConvaiPlayer.PlayerId` | the Convai Player component | local transcript attribution | no |
| `end_user_id` | the end-user identity provider or the connect options | end-user management, analytics and memory | yes |
| transcript `speaker_id` | the Convai service | `SpeakerInfo` on transcript events; `IConvaiRoomController.ResolvedSpeakerId` when the service reports it | it comes from Convai |

`PlayerId` is stable: renaming the player in the Inspector, through `ConvaiPlayer.Configure(name)` or with a runtime display name keeps it, so a player's transcript entries stay together across a rename. An empty **Player ID** is set once from **Player Name** the first time the component is loaded or used. A scene saved with an empty ID therefore keeps the ID it already had (its name at that point) and stops following later renames. Set a different ID with `ConvaiPlayer.Configure(name, playerId)`.

Do not use `PlayerId` as the `end_user_id`, or the reverse, unless your game deliberately gives them the same value: one is a local scene label and the other is the identity Convai stores.

## Working with an AI coding agent

| Convai tool | What it does |
| --- | --- |
| `Convai.GetCharacterMemorySettings` | Reads whether a character remembers and whether connects must send an end-user ID |
| `Convai.SetCharacterMemorySettings` | Changes those settings on the Convai service, for every app that uses the character |

## See also

- [REST API](rest-api.md): the end-user, memory and memory-setting calls.
- [Convai Home](convai-home.md): the Long-Term Memory page for end users and memories.
- [Character versioning](character-versioning.md): how a pinned version decides memory on or off.
- [Server authentication](server-authentication.md): pass your own player identity through your game server.
