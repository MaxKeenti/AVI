# Convai SDK for Unity

Build real-time conversational characters with voice and text interaction, transcripts, Actions, dynamic context, vision, emotion, lip sync, and narrative features.

## Start here

The SDK is published on the Unity Asset Store, which installs it under `Assets/Convai SDK For Unity/`, and as the UPM package `com.convai.convai-sdk-for-unity`. [Setup](Documentation/setup.md#install-the-sdk) covers both installs. After an Asset Store import, confirm the required packages listed there are installed.

1. Read [Setup](Documentation/setup.md).
2. Run **GameObject** > **Convai** > **Add Required Components**.
3. Configure credentials in **Edit** > **Project Settings** > **Convai SDK**. The generated `Assets/Resources/ConvaiSettings.asset` must remain outside version control.
4. Add `ConvaiPlayer` to the player and `ConvaiCharacter` to each conversational character.
5. Validate the scene with **GameObject** > **Convai** > **Validate Scene Setup** before entering Play Mode.

API Key mode remains the development default. Before shipping, set **Auth Mode** to **Auth Token** in the **Credentials** section to resolve short-lived credentials from your server and keep the account API key out of the player build. See [Server authentication](Documentation/server-authentication.md) to integrate Firebase, Auth0, PlayFab, Steam, a custom login service, or another player identity system, and [Auth Mode](Documentation/project-settings.md#auth-mode) for the settings reference.

The documentation is in the `Documentation` folder of the SDK: `Assets/Convai SDK For Unity/Documentation/` after an Asset Store import, or `Packages/com.convai.convai-sdk-for-unity/Documentation/` after a UPM install. Use [Convai SDK for Unity documentation](Documentation/README.md) for the complete documentation map, [API entrypoints](Documentation/api-entrypoints.md) to choose a public API, and [Platforms](Documentation/platforms.md) before shipping.

## Unity compatibility

Unity 6000.0.80f1 and newer are supported, including the 6.0 through 6.6 release streams. Earlier 6000.0 patches are not supported. For a UPM install, Package Manager refuses to install on them; after an Asset Store import, check the Editor version yourself. The SDK selects the appropriate object-ID and object-search APIs automatically for Unity 6.0 to 6.3 and for Unity 6.4 and newer. From Unity 6.6, Convai tools accept only the object IDs they return; a 32-bit instance ID does not resolve, because Unity 6.6 cannot map one back to an object.
