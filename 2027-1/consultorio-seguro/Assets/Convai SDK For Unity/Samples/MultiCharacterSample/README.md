# Multi-character sample

Several Convai characters share one room. Look at a character to address them; the SDK moves the
conversation, and the chat transcript follows whoever is answering.

The scene needs no multi-character setup of its own. A room holds every active Convai Character in
the loaded scenes, and `ConvaiManager` decides who is being addressed. See
[Multi-character conversation](../../Documentation/multi-character-conversation.md) for the rule and the settings that tune it.

## Before entering Play Mode

Both sample scenes use the Universal Render Pipeline (URP). Open them in a Unity 6 URP project;
a project without URP reports missing camera, light and volume scripts.

1. Configure the API key and the Convai service environment in **Edit** > **Project Settings** > **Convai SDK**.
2. On each `ConvaiCharacter`, replace the example Character ID with a character owned by the same
   Convai account and environment as the configured API key.
3. The account needs multi-character access. If it does not have it, the room refuses to connect
   and the Console says so explicitly. There is nothing to check in advance.
4. Choose **Window** > **TextMeshPro** > **Import TMP Essential Resources** before opening either scene.
   These resources supply the sample UI's default font and material, even if Unity does not show a prompt.

The scene does not override the Convai service URL; it uses the endpoint selected in Project
Settings.

## Controls

- Move: **WASD**.
- Look: **Mouse**.
- Release the mouse: **Escape**.
- Capture the mouse again: click outside the UI.
- Address a character: look at them.
- Chat controls remain clickable while the mouse is released.
- On a touch device, the two on-screen joysticks move and look. They add to the keyboard and mouse
  rather than replacing them, so dragging one with the mouse works in the Editor too.

The readout also names the state when the addressed character cannot hear yet. `Preparing` is the
brief window after the room connects and before the service has announced that character, and
anything said in it reaches nobody. Gate your own chat field or microphone on
`ConvaiManager.ConversationAvailability` the same way.

While the game runs, select **Convai Manager** in the Hierarchy and open the **Live** section: it names who is being
addressed, whether the player can talk to them, the verdict behind the last targeting decision, and
one row per character in the room.

Looking away does not end the conversation. The last character addressed keeps it until another is
clearly addressed. Addressing somebody else ends the previous character's reply: the
service permits one speaker at a time.

## Changing the roster while playing

A character that appears in the scene while this room is connected joins it without a reconnect.
No call is needed: enable a character GameObject during play and it is in the conversation.

Disabling one does not take it out of the room. It keeps its seat and stops being addressable,
so enabling it again is instant. A character leaves when the project says so: destroyed, dropped
from ownership, or taken out of **Characters Joining The Room**.

This works because this sample connects with three characters, which opens a room with a roster. A
room that connected with a single character carries no roster and cannot grow. A character
added then waits for the next connection, and the Console says so. Have every character you want
active in the scene before the room connects; one that is present but disabled does not count.

To change the roster from code, use `ConvaiManager.SetCharactersToConnect`; a change applies live.
`ConvaiManager.Events.OnRoomRosterChanged` reports every edit: joined, left, or refused with the reason.

## Group conversation scene

`Scenes/GroupConversationSample.unity` is a separate scene where three workshop characters talk among
themselves and the player overhears them and joins with push-to-talk. It holds a Group Conversation
component with a scene brief, topics and aliases, 3D audio on each character, a simulator and a debug
overlay.

It opens offline. `ConvaiGroupConversationSimulator` stands in for the Convai service in Play Mode, and the
Room Manager's **Connect On Start** is off, so nothing connects. The
simulator plays canned text and events only: no voices, no lip sync, and no check of the microphone, the
Convai service or the device.

- Move and look: **WASD** and the **Mouse**
- Talk: hold **T**
- Show or hide the debug overlay: **F9**

To use the service, configure the characters with distinct Character IDs from your account, disable the
simulator and turn on **Connect On Start**. Group conversation is a preview mode that must be enabled for
the account or the service environment, so contact Convai for access. The scene's Convai Actions components are empty, so each
character uses its dashboard actions; give each one at least one action before testing live. See
[Group conversation](../../Documentation/group-conversation.md) for setup and limits.
