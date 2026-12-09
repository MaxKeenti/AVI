# REST API

The SDK talks to the Convai service through a few typed REST clients, each with its own routes. This page says which client to call for which request, which host and credential it uses, and how to read characters from your own code. Read it when you call a REST client directly instead of going through the components.

## Clients

Each route has one owner client, and you call it directly; there is no umbrella REST client.

| Client | Assembly to reference | Use it for |
| --- | --- | --- |
| `ConvaiCharacterNarrativeClient` | `Convai.CharacterApi.Runtime` | Read-only character narrative reads at run time |
| `ConvaiCharacterApiClient` | `Convai.CharacterApi.Authoring` (opt-in) | The full Character API: character details, narrative sections and triggers, authoring |
| `ConvaiCoreApiClient` | `Convai.CoreApi` | The realtime `/connect` request; components call it for you |
| `ConvaiPlatformClient` | `Convai.PlatformApi` | API key validation, account usage, end users, memories and memory settings |

Every client sends through `IConvaiApiTransport` and takes an optional transport in its constructor, so you can pass your own for tests or proxies. Without one, the client creates the transport for the platform: `HttpClient` in the Editor and native players, `UnityWebRequest` in WebGL. `ConvaiPlatformClient` failures throw `ConvaiApiException`; its message names the status, the service's reason and the request trace ID, and never quotes the response body.

The default player references the read-only Character runtime module. Full Character authoring is opt-in through an explicit assembly definition (asmdef) reference to `Convai.CharacterApi.Authoring`, `Convai.CharacterApi.Contracts` and `Convai.Api.Transport`.

## Hosts and credentials

The **Environment** setting in **Edit** > **Project Settings** > **Convai SDK** picks the hosts:

| Environment | REST host (Platform routes) | Character API |
| --- | --- | --- |
| **Production** (default) | `https://api.convai.com/` | `https://api2.convai.com/` |
| **Preview** | `https://api-preview.convai.com/` | `https://api2-preview.convai.com/` |
| **Staging** | `https://api-stg.convai.com/` | `https://api2-stg.convai.com/` |
| **Custom** | **REST Base URL**, or Production when empty | **Character API Base URL**, or Production when empty |

**REST Base URL** and **Character API Base URL** are honored only when **Environment** is **Custom**, and neither falls back to the other.

The Character API accepts an API key or a personal access token. It does not accept short-lived auth tokens, so character and narrative reads use the project API key. The Core and Platform clients accept an API key or a short-lived auth token.

`ConvaiRestOptionsFactory` builds `ConvaiPlatformOptions` and `ConvaiCharacterApiOptions` from Project Settings, so your code uses the same environment and key as the components.

## Character API reads

`ConvaiCharacterApiOptions.WithReadContext(workspaceId, useDraft)` scopes reads to a **Character Workspace ID** and, for a bare character ID, asks for the draft. The client is not auto-referenced: the script needs an assembly definition (asmdef) that references `Convai.CharacterApi.Authoring`, `Convai.CharacterApi.Contracts` and `Convai.Api.Transport`. The types are in namespace `Convai.CharacterApi`.

```csharp
using System.Threading;
using System.Threading.Tasks;
using Convai.CharacterApi;

public static class CharacterReader
{
    public static async Task<string> ReadNameAsync(
        string apiKey, string workspaceId, string characterId, CancellationToken cancellationToken)
    {
        using var client = new ConvaiCharacterApiClient(
            ConvaiCharacterApiOptions.Production(apiKey)
                .WithReadContext(workspaceId, useDraft: true));

        var character = await client.Characters.GetAsync(characterId, cancellationToken);
        return character.CharacterName;
    }
}
```

At run time, a bare character ID reads what the service serves for it. Pass an explicit `<UUID>-draft`, `<UUID>-latest` or `<UUID>-1.0` reference to choose a revision; the SDK sends it unchanged. Separate reads are not an atomic snapshot, so use explicit revision selectors when you need several reads to agree.

The authoring client covers the Character API's public, stable operations only.

## End-user, memory and memory-setting calls

`ConvaiPlatformClient` sends these as `POST` requests with JSON bodies to the REST host of the selected environment. Each request carries one credential header: `CONVAI-API-KEY` for an API key, or `API-AUTH-TOKEN` when the options' credential is an auth token.

| `ConvaiPlatformClient` calls | Routes |
| --- | --- |
| `GetEndUserAsync`, `ListEndUsersAsync`, `UpdateEndUserMetadataAsync`, `DeleteEndUserAsync` | `user/end-users/get`, `list`, `update`, `delete` |
| `AddMemoriesAsync`, `ListMemoriesAsync`, `GetMemoryAsync`, `DeleteMemoryAsync`, `DeleteAllMemoriesAsync` | `memory/add`, `list`, `get`, `delete`, `delete-all` |
| `GetMemorySettingsAsync`, `UpdateMemorySettingsAsync` | `character/get`, `character/update` |
| `ValidateApiKeyAsync`, `GetUsageAsync` | `user/referral-source-status`, `user/user-api-usage` |

`UpdateMemorySettingsAsync` keeps every setting you do not pass. Memory-setting reads and writes use the same character record, so a read that follows a write never returns a stale value. Deactivating an end user does not delete their memories; deleting memories is a separate, irreversible call. See [Long-term memory](long-term-memory.md) for the example.

## Common pitfalls

- `ConvaiApiException` with `BadRequest` before anything is sent: **Environment** is **Custom** and **REST Base URL** is not an absolute URL. Enter a full URL such as `https://host/`.
- A multipart operation on `ConvaiCharacterApiClient` throws before it is sent: the authoring client does not send multipart uploads.
- A pinned reference fails where Live works: when the Character API refuses a bare character ID with 403, the read is tried once on the REST host, but pinned or otherwise qualified references are never retried. Check the plan and the reference.

## See also

- [Long-term memory](long-term-memory.md): end users, memories and the character memory settings.
- [Character versioning](character-versioning.md): Live and pinned references, and which requests use them.
- [Project settings](project-settings.md): the **Environment** and custom host fields.
