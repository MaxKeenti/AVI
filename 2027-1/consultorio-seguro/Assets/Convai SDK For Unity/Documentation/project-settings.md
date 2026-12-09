# Project settings

This page describes each section of the Convai SDK page in Project Settings and the `ConvaiSettings` asset it edits. Use it when you configure credentials, runtime defaults or diagnostics for a project. [Source reference](source-reference.md) maps types to their source files.

Open **Edit** > **Project Settings** > **Convai SDK**, or **Convai** > **Settings**, which opens the same page. It edits `Assets/Resources/ConvaiSettings.asset` and holds four sections: **Credentials**, **Runtime Defaults**, **Diagnostics** and **Connection & Scripting Defines**. Setup Health, the SDK version and help links are in [Convai Home](convai-home.md). Room and character settings are not here: they live on the `ConvaiRoomManager` and `ConvaiCharacter` components in the scene.

## Credentials

### Auth Mode

- **API Key** is the default. The saved account key is used directly by the player.
- **Auth Token** resolves a short-lived credential from your server at the beginning of every room connection. The account API key is stripped from player builds and restored to the Editor asset after the build.

Auth Token mode does not delete the saved API key. Editor-only tools still use it for character lists, validation, Narrative Design authoring, and other dashboard operations; the build leaves it out of the player.

### API Key

Required for the default runtime credential flow. If this is missing or invalid, room/session connections fail.

Use **Validate & Save** to check the key against the Convai service before persisting; the API Key row shows the cached validation state for the current key and environment. Validation status survives Editor restarts for up to 24 hours. After that, or after an SDK version change, the Editor re-checks the saved key in the background the next time the Credentials section, Setup Health in Convai Home or a Room Manager Inspector shows it. If the Convai service cannot be reached, the API Key row reads **Check this**: configured but not yet validated and the check retries every 5 minutes. The settings asset stores the key obfuscated (XOR+Base64). This deters casual reading of the asset or version control, but it is not encryption. Use Auth Token mode for shipping builds that must not contain the account key.

### Token Endpoint URL

In Auth Token mode, configure an HTTPS endpoint owned by your game server in **Token Endpoint URL**. HTTP is accepted only for loopback URLs such as `http://127.0.0.1` during local development. Set **HTTP Method** to **Get** or **Post**, set **Token Response Field** (default `apiAuthToken`), and add to **Request Headers** only static headers that are safe to ship. A successful response can include an optional ISO-8601 `expirationTime`:

```json
{
  "apiAuthToken": "short-lived-token",
  "expirationTime": "2026-06-11T13:00:00Z"
}
```

Your server, never the Unity player, should hold the account API key and mint the short-lived token. The SDK fetches once per `ConnectAsync` call and does not cache across connections, refresh on a timer, or automatically retry authentication failures. `expirationTime` is retained as informational metadata; the SDK does not reject a freshly resolved token using the player's local clock and instead lets the Convai service validate it.

A provider registered with `ConvaiAuthTokenProviderRegistry` takes precedence over **Token Endpoint URL**. With neither configured and an API key saved, the Editor exchanges that key for a token so Play Mode works; this fallback is never part of a player build, so configure an endpoint or register a provider before you build.

For player login (Firebase, Auth0, PlayFab, Steam or your own account service), provider registration and the Editor-only fallback, see [Server authentication](server-authentication.md). A player's login token authenticates to your game server; it is not a Convai auth token and must not be sent to Convai.

### Environment

Service environment preset. Each preset sets all three hosts together:

| Environment | REST | Character API | Realtime |
|---|---|---|---|
| **Production** (default) | `api.convai.com` | `api2.convai.com` | `live.convai.com` |
| **Preview** | `api-preview.convai.com` | `api2-preview.convai.com` | `realtime-api-preview.convai.com` |
| **Staging** | `api-stg.convai.com` | `api2-stg.convai.com` | `realtime-api-stg.convai.com` |

Preview runs release candidates against production data, so production API keys and characters work there. Staging is a separate stack with its own data.

**Custom** unlocks the **Realtime Server URL**, **REST Base URL** and **Character API Base URL** fields for local, dev slot, enterprise, or support-directed setups. These fields are honored only when the environment is **Custom**.

## Runtime Defaults

These are the starting values in Play Mode and in builds. A settings menu in your game, or a script, can change them while it runs.

- **Transcript System**: project default for the built-in transcript routing/presentation path
- **Notification System**: project default for built-in player-facing notification requests
- **Player Display Name**: default local player display name used by built-in transcript flows and sample UI
- **Microphone**: project-wide default input device picked by name; **System Default** follows the operating system's device order (use a fixed device only for kiosk or lab setups)
- **Background Policy**: controls Convai audio, shipped transcript presentation, and lip sync when Unity loses focus or enters the background; see [Session lifecycle](session-lifecycle.md)

## Diagnostics

These controls feed the built-in Unity Console sink. For custom loggers, sinks, and log context, see [Logging](logging.md).

### Presets

- **Verbose**: Trace level, stack traces on Warning and Error, overrides cleared
- **Default**: Info level, SDK defaults, overrides cleared
- **Errors Only**: Error level, overrides cleared

### Global Log Level

Controls Unity Console verbosity. Recommended: **Info** while integrating, **Debug** only when actively diagnosing an issue.

In a release build (a non-development player), `Debug` and `Trace` messages are compiled out unless
`CONVAI_DEBUG_LOGGING` is defined, but `Info` messages still reach the Unity Console. Each one costs time, and on
mobile that shows up on busy frames such as connecting. For a release build, set the level to **Warning** (or apply
the **Errors Only** preset) before building, or lower it from code at startup:

```csharp
using Convai.Domain.Logging;
using Convai.Runtime.Configuration;
using UnityEngine;

static class ReleaseConvaiLogging
{
#if !UNITY_EDITOR && !DEVELOPMENT_BUILD
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Apply() => ConvaiSettings.Instance.SetGlobalLogLevel(LogLevel.Warning);
#endif
}
```

`Warning` still keeps warnings and errors, such as failed connections and refused calls.

### Stack Trace Levels

Selects the severities whose Console output includes a stack trace (default **Error**). Adding **Warning** or lower helps while debugging and is noisy during normal use. An exception is emitted once, with its original stack when its severity is selected.

### Colored Console Output

Controls whether the built-in Unity Console logger emits Unity Console color tags.

### Category Overrides

Use when you need one subsystem to be noisier than the rest. Each category can inherit the global level or pin its own.

## Connection & Scripting Defines

### Connection Timeout

Project default timeout for connection-related operations. Adjust only for support-directed or custom transport scenarios.

### Scripting Define Symbols

Toggles the Convai scripting define symbols for the active build target group (each change triggers a script recompile):

- `CONVAI_DEBUG_LOGGING`

Setup Health in Convai Home warns when a define's state drifts between build target groups and can sync it everywhere.

## See also

- [Convai Home](convai-home.md): Setup Health, account, AI coding, long-term memory and help.
- [Server authentication](server-authentication.md): Auth Token mode with your own server and player login.
- [Logging](logging.md): custom loggers, sinks and log context.
- [Platforms](platforms.md): platform permissions and native libraries.
