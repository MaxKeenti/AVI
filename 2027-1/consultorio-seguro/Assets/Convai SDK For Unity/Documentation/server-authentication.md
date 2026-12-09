# Server authentication

Use this guide when your game already has a login system and you want authenticated players to connect to the Convai service without shipping the Convai account API key in the Unity player.

## The three credentials are different

| Credential | Purpose | Where it may exist |
| --- | --- | --- |
| Game login access token | Proves the player's identity to your game server | Login provider, Unity memory, your game server |
| Convai API key | Authorizes your server to mint Convai auth tokens | Your server secret store only |
| Convai auth token (`apiAuthToken`) | Authorizes one short-lived Unity-to-Convai connection | Your server response and Unity memory |

Do not send a Firebase, Auth0, PlayFab, Steam, custom JSON Web Token (JWT), session cookie, or other game-login credential directly to the Convai service. Unity sends that credential to your server. Your server validates it and returns a Convai `apiAuthToken`.

```mermaid
sequenceDiagram
    participant Player as Unity player
    participant Login as Game login system
    participant Server as Your game server
    participant TokenAPI as api.convai.com
    participant Realtime as Convai realtime service

    Player->>Login: Sign in
    Login-->>Player: Game access token
    Player->>Server: POST /v1/convai/token<br/>Authorization: Bearer game-access-token
    Server->>Server: Validate session, entitlement, and rate limit
    Server->>TokenAPI: POST /user/connect<br/>CONVAI-API-KEY: server-secret
    TokenAPI-->>Server: apiAuthToken
    Server-->>Player: apiAuthToken only
    Player->>Realtime: Connect<br/>API-AUTH-TOKEN: apiAuthToken
```

## Choose the integration path

### Existing player login system

Register an `IConvaiAuthTokenProvider` from Unity code. This is the recommended path for authenticated players because the provider can read the current player's rotating login access token and add it to the request dynamically.

Project Settings headers are static. Do not paste a player token, refresh token, server secret, or Convai API key into the **Request Headers** list.

### Caller already has the Convai auth token

If your login or networking layer already fetched a Convai `apiAuthToken`, set it on the connect options instead of registering a provider:

```csharp
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Components;
using Convai.Runtime.Room;

public async Task ConnectPlayerToConvaiAsync(ConvaiRoomManager room, CancellationToken cancellationToken)
{
    ConvaiLoginResult login = await MyGameApi.Instance.LoginAsync(cancellationToken);

    var options = new RoomSessionConnectOptions
    {
        TurnTaking = room.EffectiveTurnTakingOptions,
        EndUserId = login.AccountId,
        EndUserName = login.DisplayName
    };
    options.SetAuthToken(login.ConvaiAuthToken);

    await ConvaiManager.ActiveManager.ConnectAsync(options, cancellationToken);
}
```

Select **Auth Token** in **Edit** > **Project Settings** > **Convai SDK**. This path does not require an auth-token endpoint or registered `IConvaiAuthTokenProvider`; the caller must obtain the token before connecting.

Disable **Connect On Start** on `ConvaiRoomManager` when this code owns the initial connection. This is especially important in the Editor, where a saved API key may enable the Editor-only fallback provider before your login flow finishes.

Connect options replace the room's turn-taking settings, so pass the room's own (`EffectiveTurnTakingOptions`) unless you mean to change them for this connect.

A connect with a token needs a non-empty token, end-user ID and name. The ID and name can come from the options, as above, or from the end-user providers; the player's display name also counts as the name. The SDK sends the ID as `end_user_id` and the name as `end_user_metadata.name`. Use a stable, non-secret account ID. Do not use an email address, login bearer token, or refresh token as the end-user ID.

The supplied Convai token is held only for that connection attempt. `ConnectAsync` takes it off your options object immediately. It is not serialized, cached for reconnect, or used by a later `ConnectAsync` call. Fetch a fresh token and call `SetAuthToken` again for every new connection or reconnect.

### Public token endpoint without player login

If your token endpoint intentionally accepts unauthenticated requests, configure it directly under **Edit** > **Project Settings** > **Convai SDK** > **Credentials**:

1. Select **Auth Token**.
2. Enter the HTTPS endpoint URL in **Token Endpoint URL**. Plain HTTP is accepted only for loopback addresses during local development.
3. Set **HTTP Method** to **Post** or **Get** to match the server.
4. Keep **Token Response Field** as `apiAuthToken`, unless your JSON uses another field.
5. Add to **Request Headers** only non-secret static headers that are safe to include in a player build.

Public endpoints must still enforce authorization policy, rate limits, abuse controls, and allowed origins. A custom provider is usually safer when the game has player accounts.

### Local Editor testing

When Auth Token mode is selected, an API key is saved, and no endpoint or provider is configured, the Editor can exchange the saved key directly for a token. This fallback is Editor-only and is not included in player builds.

## Runnable local Python demo

The `server.py` script in the [Auth token server example](examples/auth-token-server/README.md) is a Python 3.9+ standard-library server. It reads `CONVAI_API_KEY` from its environment, calls the Convai service's `/user/connect` endpoint, and exposes `POST http://127.0.0.1:8787/v1/convai/token`. Unity connects to it through the Project Settings endpoint described above, with **HTTP Method** set to **Post**; no Unity code is needed.

Follow the [Auth token server example](examples/auth-token-server/README.md) to configure, run, and test the complete flow.

This runnable demo intentionally has no client authentication and binds to localhost. It is not the production implementation of the authenticated game-server contract described below and must not be exposed to other machines.

## Server endpoint contract

The Unity provider calls an endpoint owned by your game, for example:

```http
POST /v1/convai/token HTTP/1.1
Authorization: Bearer <game-login-access-token>
Content-Type: application/json

{}
```

After validating the game login, your server calls the Convai service:

```http
POST https://api.convai.com/user/connect HTTP/1.1
CONVAI-API-KEY: <server-side-convai-api-key>
Content-Type: application/json

{}
```

Return only the short-lived token to Unity:

```json
{
  "apiAuthToken": "short-lived-convai-token"
}
```

You may also forward the service's ISO-8601 `expirationTime`:

```json
{
  "apiAuthToken": "short-lived-convai-token",
  "expirationTime": "2026-08-07T13:00:00Z"
}
```

Recommended game-server responses:

| Status | Meaning |
| --- | --- |
| `200` | Login is valid and a Convai token was returned |
| `401` | Game login is missing, invalid, or expired |
| `403` | Player is authenticated but is not allowed to use the feature |
| `429` | Player or device exceeded the token-mint rate limit |
| `502` | Your server could not mint a token from the Convai service |

Do not forward sensitive upstream response bodies to the player.

## Example game-server route

This Node.js 18+/Express example assumes `verifyGameSession` validates the login provider's token and adds the trusted account identity to `req.user`.

```js
app.post("/v1/convai/token", verifyGameSession, async (req, res) => {
  // Apply per-account/device rate limits and entitlement checks here.
  if (!req.user.canUseConvai) {
    return res.status(403).json({ error: "not_allowed" });
  }

  const upstream = await fetch("https://api.convai.com/user/connect", {
    method: "POST",
    headers: {
      "Content-Type": "application/json",
      "CONVAI-API-KEY": process.env.CONVAI_API_KEY,
    },
    body: "{}",
  });

  if (!upstream.ok) {
    // Log only the status and an internal request ID. Never log either credential.
    return res.status(502).json({ error: "convai_token_unavailable" });
  }

  const payload = await upstream.json();
  if (typeof payload.apiAuthToken !== "string" || !payload.apiAuthToken.trim()) {
    return res.status(502).json({ error: "invalid_convai_token_response" });
  }

  res.set("Cache-Control", "no-store");
  return res.json({
    apiAuthToken: payload.apiAuthToken,
    expirationTime: payload.expirationTime,
  });
});
```

Store `CONVAI_API_KEY` in your hosting platform's secret manager or protected environment configuration. Never place it in JavaScript delivered to a browser, a Unity asset, Remote Config, source control, or a response sent to the player.

## Unity integration with the player's login token

Register the provider before the first connection. A scene bootstrap component's `Awake` method is early enough. If your login SDK initializes asynchronously, register the provider immediately and let `GetValidAccessTokenAsync` wait for login initialization when Convai requests a token.

If the game already has an HTTP/API layer, the integration can be as small as:

```csharp
private void Awake()
{
    ConvaiAuthTokenProviderRegistry.Register(
        new DelegateAuthTokenProvider(async cancellationToken =>
        {
            string gameAccessToken = await MyLoginSystem.Instance
                .GetValidAccessTokenAsync(cancellationToken);

            // This method calls your server with the game access token and returns
            // the apiAuthToken field from your server's response.
            return await MyGameApi.Instance.FetchConvaiAuthTokenAsync(
                gameAccessToken,
                cancellationToken);
        }));
}
```

The delegate must return the Convai `apiAuthToken`. It must not return `gameAccessToken`.

The following complete provider example shows the underlying request when the project does not already have an API wrapper:

```csharp
using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Configuration;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

public sealed class ConvaiServerAuthBootstrap : MonoBehaviour
{
    [SerializeField] private string tokenEndpoint =
        "https://game.example.com/v1/convai/token";

    private IConvaiAuthTokenProvider _provider;

    private void Awake()
    {
        _provider = new GameServerConvaiTokenProvider(
            tokenEndpoint,
            cancellationToken =>
                MyLoginSystem.Instance.GetValidAccessTokenAsync(cancellationToken));

        ConvaiAuthTokenProviderRegistry.Register(_provider);
    }

    private void OnDestroy()
    {
        ConvaiAuthTokenProviderRegistry.Unregister(_provider);
    }
}

public sealed class GameServerConvaiTokenProvider : IConvaiAuthTokenProvider
{
    private readonly string _endpoint;
    private readonly Func<CancellationToken, Task<string>> _getLoginAccessTokenAsync;

    public GameServerConvaiTokenProvider(
        string endpoint,
        Func<CancellationToken, Task<string>> getLoginAccessTokenAsync)
    {
        _endpoint = endpoint;
        _getLoginAccessTokenAsync = getLoginAccessTokenAsync;
    }

    public async Task<AuthTokenResult> GetTokenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string loginAccessToken =
            await _getLoginAccessTokenAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(loginAccessToken))
            return AuthTokenResult.Failed("The player is not signed in.");

        using var request = new UnityWebRequest(
            _endpoint,
            UnityWebRequest.kHttpVerbPOST);
        request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes("{}"));
        request.downloadHandler = new DownloadHandlerBuffer();
        request.SetRequestHeader("Content-Type", "application/json");
        request.SetRequestHeader("Authorization", $"Bearer {loginAccessToken}");
        request.timeout = 30;

        UnityWebRequestAsyncOperation operation = request.SendWebRequest();
        while (!operation.isDone)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
        }

        if (request.responseCode < 200 || request.responseCode >= 300)
        {
            return AuthTokenResult.Failed(
                $"The game server rejected the Convai token request (HTTP {request.responseCode}).");
        }

        try
        {
            JObject payload = JObject.Parse(request.downloadHandler.text);
            string convaiToken = payload.Value<string>("apiAuthToken")?.Trim();
            return string.IsNullOrEmpty(convaiToken)
                ? AuthTokenResult.Failed("The game server returned an empty Convai token.")
                : AuthTokenResult.Succeeded(convaiToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return AuthTokenResult.Failed(
                $"The game server returned an invalid token response ({exception.GetType().Name}).");
        }
    }
}
```

Replace `MyLoginSystem.Instance.GetValidAccessTokenAsync` with the equivalent operation from your login system. It should return a usable access token, refreshing the game-login session first when necessary.

Keep the bootstrap object alive for as long as reconnects are allowed, for example on the game's persistent services object. If it is scene-scoped, register the provider again before connecting in the next scene.

The SDK invokes the provider for each new `ConnectAsync` call. The Convai SDK does not cache the token across connections or automatically retry authentication failures. If the player's game login expires, refresh or repeat login and then connect again.

## Setting the Convai end-user identity

Authentication and Convai end-user identity are separate. After validating the player, use your stable game account ID as the Convai `end_user_id`; do not use the login access token itself.

A connect with a supplied token can pass the ID and display name on its options, as shown above. Provider-based integrations can set the ID independently:

```csharp
manager.SetEndUserIdentityProvider(
    new MyEndUserIdentityProvider(MyLoginSystem.Instance.AccountId));
```

Use the same stable ID for the same player across devices when your account system supports it. Never use an email address, bearer token, refresh token, or other secret as the ID.

## WebGL requirements

For WebGL builds, your game-server endpoint must also meet these requirements:

- Use HTTPS.
- Allow the deployed game's exact origin through cross-origin resource sharing (CORS).
- Allow the `Authorization` and `Content-Type` request headers.
- Respond to CORS preflight requests.
- Avoid wildcard origins when credentials or cookies are involved.

Prefer a bearer access token in the custom provider. If your login system uses cookies, configure `Secure`, `HttpOnly`, and appropriate `SameSite` behavior, add cross-site request forgery (CSRF) protection, and verify how the browser sends credentials from Unity WebGL.

## Security checklist

- Select **Auth Token** before producing a player build.
- Keep the Convai API key only in a server-side secret store.
- Validate the game token's signature, issuer, audience, expiration, and revocation state.
- Derive account identity from the validated token, not from a player-supplied account ID.
- Check the player's entitlement before minting a Convai token.
- Rate-limit by account, device, and IP address as appropriate.
- Use HTTPS in every environment that handles real credentials.
- Return `Cache-Control: no-store` from the token endpoint.
- Never log API keys, login tokens, Convai auth tokens, or complete authorization headers.
- Do not persist Convai auth tokens to `PlayerPrefs`, files, analytics, crash reports, or source control.
- Test that the Convai API key is absent from the final player build.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| `Auth Token mode requires a registered IConvaiAuthTokenProvider or a configured endpoint URL.` | Register the provider in `Awake` before the first connection, or configure an endpoint. |
| `Explicit auth-token connections require Auth Token mode in Convai Project Settings.` | Select **Auth Token** in **Edit** > **Project Settings** > **Convai SDK** before connecting with `RoomSessionConnectOptions.SetAuthToken`. |
| Game server returns `401` | Refresh the player's login access token and verify its issuer, audience, and expiration. |
| Game server returns `403` | Check account entitlement and server authorization policy. |
| Convai connect returns `401` | Confirm the server returns `apiAuthToken`, not the game-login token or Convai API key. The SDK sends it through `API-AUTH-TOKEN`. |
| Works in the Editor but not in a player build | The Editor-only API-key fallback is active. Register the runtime provider or configure the game-server endpoint. |
| WebGL request is blocked before reaching the server | Fix HTTPS, CORS origin, allowed headers, and preflight handling. |
| Reconnect fails after login expiry | Refresh the game-login session, then start a new Convai connection. |

Do not add temporary token logging while troubleshooting. Log request IDs, HTTP status codes, provider state, and redacted failure categories instead.
