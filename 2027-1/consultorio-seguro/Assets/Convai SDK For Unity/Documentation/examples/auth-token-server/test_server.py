"""Tests for the local Convai auth-token server demo."""

from __future__ import annotations

import json
import threading
import unittest
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.request import Request, urlopen

import server


class _FakeUpstreamResponse:
    def __init__(self, payload: dict[str, str]) -> None:
        self._body = json.dumps(payload).encode("utf-8")

    def __enter__(self) -> "_FakeUpstreamResponse":
        return self

    def __exit__(self, *args: object) -> None:
        return None

    def read(self, limit: int) -> bytes:
        return self._body[:limit]


class AuthTokenDemoServerTests(unittest.TestCase):
    def setUp(self) -> None:
        self.mint_count = 0
        self.config = server.ServerConfig(convai_api_key="server-only-secret")
        self._start_server(self.config)

    def tearDown(self) -> None:
        self.httpd.shutdown()
        self.httpd.server_close()
        self.thread.join(timeout=2)

    def _start_server(self, config: server.ServerConfig) -> None:
        def fake_minter(_: server.ServerConfig) -> dict[str, str]:
            self.mint_count += 1
            return {
                "apiAuthToken": "short-lived-token",
                "expirationTime": "2026-08-10T13:00:00Z",
            }

        self.httpd = server.AuthTokenDemoServer(("127.0.0.1", 0), config, fake_minter)
        self.thread = threading.Thread(target=self.httpd.serve_forever, daemon=True)
        self.thread.start()
        self.base_url = f"http://127.0.0.1:{self.httpd.server_port}"

    def test_health_does_not_mint_a_token(self) -> None:
        with urlopen(f"{self.base_url}{server.HEALTH_PATH}") as response:
            payload = json.loads(response.read())

        self.assertEqual({"status": "ok"}, payload)
        self.assertEqual(0, self.mint_count)
        self.assertEqual("no-store", response.headers["Cache-Control"])

    def test_post_returns_only_the_token_contract(self) -> None:
        request = Request(
            f"{self.base_url}{server.TOKEN_PATH}",
            data=b"{}",
            headers={"Content-Type": "application/json"},
            method="POST",
        )
        with urlopen(request) as response:
            payload = json.loads(response.read())

        self.assertEqual("short-lived-token", payload["apiAuthToken"])
        self.assertEqual("2026-08-10T13:00:00Z", payload["expirationTime"])
        self.assertNotIn("server-only-secret", json.dumps(payload))
        self.assertEqual(1, self.mint_count)
        self.assertEqual("no-store", response.headers["Cache-Control"])

    def test_cors_preflight_supports_unity_webgl_headers(self) -> None:
        request = Request(
            f"{self.base_url}{server.TOKEN_PATH}",
            headers={
                "Origin": "http://localhost:8000",
                "Access-Control-Request-Method": "POST",
                "Access-Control-Request-Headers": "content-type",
            },
            method="OPTIONS",
        )
        with urlopen(request) as response:
            response.read()

        self.assertEqual(204, response.status)
        self.assertEqual("*", response.headers["Access-Control-Allow-Origin"])
        self.assertEqual("Content-Type", response.headers["Access-Control-Allow-Headers"])

    def test_invalid_json_is_rejected_before_minting(self) -> None:
        request = Request(
            f"{self.base_url}{server.TOKEN_PATH}",
            data=b"not-json",
            method="POST",
        )
        with self.assertRaises(HTTPError) as context:
            urlopen(request)
        self.assertEqual(400, context.exception.code)
        context.exception.close()
        self.assertEqual(0, self.mint_count)


class MintConvaiTokenTests(unittest.TestCase):
    def test_mint_uses_server_api_key_and_filters_response(self) -> None:
        config = server.ServerConfig(convai_api_key="server-secret")
        upstream = _FakeUpstreamResponse(
            {
                "apiAuthToken": " minted-token ",
                "expirationTime": "2026-08-10T13:00:00Z",
                "ignored": "do-not-forward",
            }
        )

        with patch.object(server, "urlopen", return_value=upstream) as mocked_urlopen:
            result = server.mint_convai_token(config)

        request = mocked_urlopen.call_args.args[0]
        self.assertIsInstance(mocked_urlopen.call_args.kwargs["context"], server.ssl.SSLContext)
        headers = {name.lower(): value for name, value in request.header_items()}
        self.assertEqual("server-secret", headers["convai-api-key"])
        self.assertEqual("POST", request.get_method())
        self.assertEqual(b"{}", request.data)
        self.assertEqual(
            {
                "apiAuthToken": "minted-token",
                "expirationTime": "2026-08-10T13:00:00Z",
            },
            result,
        )


if __name__ == "__main__":
    unittest.main()
