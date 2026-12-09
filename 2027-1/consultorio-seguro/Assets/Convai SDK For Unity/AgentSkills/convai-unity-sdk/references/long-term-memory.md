# Long-term memory and the end user

Long-term memory lets a character remember a player across sessions. Memories are stored per character and per end user, and the end user is whatever `end_user_id` the game sends when it connects. Answer three questions, in order.

## 1. Who is the player? (the end-user ID)

- By default the SDK sends a device ID (a saved random ID in the Editor and where the device has none). Fine for a demo; every person on that device shares one memory.
- A game with sign-in should send its own stable account ID: `ConvaiManager.SetEndUserIdentityProvider(...)` with an `IEndUserIdentityProvider`, set before connecting.
- To name one connect only: `RoomSessionConnectOptions.EndUserId` (and `EndUserName`).
- Use the same ID for the same human on every session and device. Never use a placeholder such as `-1`: everyone who sends it shares one memory.
- `ConvaiPlayer.PlayerId` is a local scene label, not the end-user ID.

## 2. Does the character remember? (the character's settings)

- Read them with `Convai.GetCharacterMemorySettings`. Change them with `Convai.SetCharacterMemorySettings` only when the user asked to change memory: the settings live on the Convai service and a change applies to every app that uses the character.
- `memoryEnabled` turns memory on or off.
- `endUserIdRequirement`: `required` (the service default) refuses a connect without an end-user ID while memory is on; `optional` serves it but remembers nothing from it.
- A character on a pinned version (Specific version mode) takes memory on/off from that version's saved settings, so changing it doesn't affect that version. The end-user ID requirement applies right away.
- In the Editor the same settings are on the ConvaiCharacter Inspector under **Memory**.

## 3. Is it working? (Play Mode)

`Convai.DiagnoseConversation` reports `runtime.longTermMemoryStatus` and `runtime.hasEndUserId`. In code, read `ConvaiManager.CurrentLongTermMemoryStatus`:

- `active`: memory is on and an end user is known. The service doesn't check here whether the plan includes memory.
- `skipped_no_end_user`: memory is on but no end-user ID was sent, so nothing is remembered (the requirement is `optional`).
- `not_reported`: memory is off, not connected, or a multi-character or group room (those don't report a status; memory still runs per character).

Connect failures in `runtime.lastSessionErrorCode`:

- `connection.connect_end_user_id_required`: memory is on with `required`, and no ID was sent. Send one, or set the requirement to `optional`.
- `connection.connect_ltm_end_user_limit_reached`: the plan's limit on end users with memory is reached; new end users can't be added.
- `connection.connect_ltm_not_configured`: the plan has no memory allowance. Raise it with Convai, or turn memory off.

New memories are written in the background after each reply, so they can take a few seconds to appear.

## Managing memories

The Long-Term Memory page of Convai Home (**Convai > Home**) lists end users and, for one character and end user, their memories: add, delete selected, delete all. In Play Mode, the ConvaiManager Inspector's Live section has **See What They Remember**, which opens that section on the character being talked to and the current end user; the ConvaiCharacter Inspector's Memory section has **Manage Memories…** for its character.

- **Deactivate end user** does not erase memories: they stay stored and can no longer be listed, and a later connect with the same ID starts with none.
- **Forget end user** asks the service to delete that user's memories with every character the account owns. Deletion runs in the background, so the end user stays active until the checks show nothing left; then deactivate.

Full reference: `Documentation/long-term-memory.md`.

## Don't

- Don't read, print or summarise memory text or end-user IDs unless the user explicitly asks; the tools report presence only.
- Don't change memory settings, delete memories or deactivate end users unasked.
