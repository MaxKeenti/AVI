# Auth token server example

This development-only Python server keeps the Convai API key in a Python process, exchanges it through `POST https://api.convai.com/user/connect`, and exposes `POST /v1/convai/token` for the Unity SDK. It uses only the Python standard library.

The API key is never accepted from Unity, included in a response, or written to a log.

This demo intentionally performs no client authentication. It binds to `127.0.0.1` by default and must remain a localhost development tool; anyone who can reach its token route can mint a Convai auth token.

## Run it

Python 3.9 or newer is recommended.

This folder is `Documentation/examples/auth-token-server` under the SDK root. In an Asset Store install, open a terminal in your Unity project folder and go to it:

```bash
cd "Assets/Convai SDK For Unity/Documentation/examples/auth-token-server"
```

In a Unity Package Manager (UPM) install it is `Packages/com.convai.convai-sdk-for-unity/Documentation/examples/auth-token-server` for an embedded package; a registry, Git or tarball install keeps it in the package cache under `Library/PackageCache/`.

Copy it to a folder outside your Unity project, so the key file stays out of the project and an SDK update does not replace it. In the copy, create a `.env` file containing `CONVAI_API_KEY=<your Convai API key>`, and keep it out of source control. Load it into the process and start the server:

```bash
cd path/to/auth-token-server
set -a
source .env
set +a
python3 server.py
```

`CONVAI_API_KEY` must be the original Convai API key. Do not copy the obfuscated, Base64-looking key value from `ConvaiSettings.asset`; that stored representation is not a usable API key, and the Convai service rejects it as an invalid API key with HTTP 401.

The default URL is `http://127.0.0.1:8787`. Confirm that the server is running without minting a token:

```bash
curl http://127.0.0.1:8787/health
```

Request a token directly:

```bash
curl --request POST http://127.0.0.1:8787/v1/convai/token \
  --header "Content-Type: application/json" \
  --data '{}'
```

The successful response contract is:

```json
{
  "apiAuthToken": "short-lived-convai-token",
  "expirationTime": "2026-08-10T13:00:00Z"
}
```

`expirationTime` is forwarded only when the Convai service supplies it. Responses use `Cache-Control: no-store`.

## Connect Unity

Unity needs no code for this demo. Point the SDK's auth-token endpoint at the server:

1. Open **Edit** > **Project Settings** > **Convai SDK** > **Credentials** and select **Auth Token**.
2. Set **Token Endpoint URL** to `http://127.0.0.1:8787/v1/convai/token`. Plain HTTP is accepted only for loopback addresses; any other host must use HTTPS.
3. Set **HTTP Method** to **Post**. The demo server answers `GET` on this path with `404`.
4. Keep **Token Response Field** as `apiAuthToken` and leave **Request Headers** empty.
5. Start the Python server, enter Play Mode, and connect normally through `ConvaiManager` or a character.

The SDK requests a fresh token for every new room connection, so it does not reuse an expired Convai token. Saving an endpoint also turns off the Editor-only API-key fallback. A provider registered through `ConvaiAuthTokenProviderRegistry` takes precedence over the endpoint.

To pass a token you fetched yourself, see [Caller already has the Convai auth token](../../server-authentication.md#caller-already-has-the-convai-auth-token).

## Production boundary

The demo has no client credential, login hook, or authorization stub. Do not expose it on a local network or the public internet. For production, implement the token route in your existing authenticated server and follow [Server authentication](../../server-authentication.md); do not introduce a shared static key into a Unity player.

Production requirements include:

- Store `CONVAI_API_KEY` in a server-side secret manager.
- Serve the Unity endpoint over HTTPS.
- Allow only the deployed WebGL origin and the required cross-origin resource sharing (CORS) headers.
- Never log the Convai API key or returned Convai auth tokens.
- Never return the API key or upstream error body to Unity.
- Apply per-account, per-device and per-Internet Protocol (IP) address abuse controls as appropriate.
- Use a production Web Server Gateway Interface (WSGI) or Asynchronous Server Gateway Interface (ASGI) server, or your existing server, instead of this standard-library demo server.

## Test it

The tests use a fake Convai upstream and never need a real API key:

```bash
python3 -m unittest -v test_server.py
```

## Troubleshooting

| Symptom | Check |
| --- | --- |
| Unity reports `Auth token endpoint returned HTTP 501` | The URL is usually a static HTTP server that does not implement `POST`. Confirm `/health` returns `Server: ConvaiLocalAuthDemo` and use port `8787`, not the WebGL/static-content port. |
| Unity reports `Auth token endpoint returned HTTP 404` | Set **HTTP Method** to **Post** and check that the path is `/v1/convai/token`. |
| Unity reports that the endpoint must use HTTPS | Use `127.0.0.1` or `localhost` in **Token Endpoint URL**; plain HTTP is rejected for any other host. |
| Python returns `convai_token_unavailable` and the Convai service rejects the API key with HTTP 401 | Put the original, unobfuscated Convai API key in the server's `CONVAI_API_KEY` environment variable. |
| Unity receives `HTTP 502` while the same key works with curl | Python's Transport Layer Security (TLS) trust store may be missing. The demo automatically uses `/etc/ssl/cert.pem` on macOS. For a custom trust store, set `CONVAI_CA_BUNDLE` to the path of a Privacy-Enhanced Mail (PEM) encoded certificate authority (CA) bundle and restart `server.py`. Never disable certificate verification. |
| Unity reports that the provider returned an expired token | Confirm the server calls `/user/connect` on every request and is not caching a previous `apiAuthToken`. This demo never caches it. |
| Editor works but a player does not | Confirm **Token Endpoint URL** is saved in **Edit** > **Project Settings** > **Convai SDK**; the API-key exchange fallback is Editor-only. |
| WebGL cannot reach the route | Use HTTPS outside localhost and set `AUTH_DEMO_ALLOWED_ORIGIN` to the page's exact origin. |
