#!/usr/bin/env python3
"""Local Convai auth-token server demo using only the Python standard library."""

from __future__ import annotations

import argparse
import json
import os
import ssl
import sys
from dataclasses import dataclass
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import Callable, Mapping
from urllib.error import HTTPError, URLError
from urllib.parse import urlsplit
from urllib.request import Request, urlopen


DEFAULT_CONVAI_CONNECT_URL = "https://api.convai.com/user/connect"
DEFAULT_HOST = "127.0.0.1"
DEFAULT_PORT = 8787
TOKEN_PATH = "/v1/convai/token"
HEALTH_PATH = "/health"
MAX_REQUEST_BYTES = 4 * 1024
MAX_UPSTREAM_RESPONSE_BYTES = 64 * 1024


@dataclass(frozen=True)
class ServerConfig:
    """Secrets and policy owned by the local server process."""

    convai_api_key: str
    convai_connect_url: str = DEFAULT_CONVAI_CONNECT_URL
    allowed_origin: str = "*"
    upstream_timeout_seconds: float = 15.0


class TokenMintError(RuntimeError):
    """A safe, non-secret error that may be returned to the Unity client."""

    def __init__(self, public_code: str, status: int = 502) -> None:
        super().__init__(public_code)
        self.public_code = public_code
        self.status = status


def create_tls_context() -> ssl.SSLContext:
    """Create a verifying TLS context, including a safe python.org-macOS fallback."""

    configured_bundle = os.environ.get("CONVAI_CA_BUNDLE", "").strip()
    if configured_bundle:
        if not os.path.isfile(configured_bundle):
            raise TokenMintError("invalid_ca_bundle")
        return ssl.create_default_context(cafile=configured_bundle)

    default_paths = ssl.get_default_verify_paths()
    if default_paths.cafile or default_paths.capath:
        return ssl.create_default_context()

    # Python distributions from python.org may not be connected to a CA bundle until
    # Install Certificates.command is run. macOS still provides this system bundle.
    macos_system_bundle = "/etc/ssl/cert.pem"
    if os.path.isfile(macos_system_bundle):
        return ssl.create_default_context(cafile=macos_system_bundle)

    return ssl.create_default_context()


def mint_convai_token(config: ServerConfig) -> Mapping[str, str]:
    """Exchange the server-side API key for a short-lived Convai auth token."""

    request = Request(
        config.convai_connect_url,
        data=b"{}",
        headers={
            "Content-Type": "application/json",
            "CONVAI-API-KEY": config.convai_api_key,
        },
        method="POST",
    )

    try:
        tls_context = create_tls_context()
        with urlopen(
            request,
            timeout=config.upstream_timeout_seconds,
            context=tls_context,
        ) as response:
            raw_response = response.read(MAX_UPSTREAM_RESPONSE_BYTES + 1)
    except HTTPError as error:
        error.close()
        raise TokenMintError("convai_token_unavailable") from error
    except URLError as error:
        if isinstance(error.reason, ssl.SSLCertVerificationError):
            raise TokenMintError("convai_tls_verification_failed") from error
        raise TokenMintError("convai_token_unavailable") from error
    except (TimeoutError, ssl.SSLError, OSError, ValueError) as error:
        raise TokenMintError("convai_token_unavailable") from error

    if len(raw_response) > MAX_UPSTREAM_RESPONSE_BYTES:
        raise TokenMintError("invalid_convai_token_response")

    try:
        payload = json.loads(raw_response.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as error:
        raise TokenMintError("invalid_convai_token_response") from error

    if not isinstance(payload, dict):
        raise TokenMintError("invalid_convai_token_response")

    token = payload.get("apiAuthToken")
    if not isinstance(token, str) or not token.strip():
        raise TokenMintError("invalid_convai_token_response")

    result = {"apiAuthToken": token.strip()}
    expiration_time = payload.get("expirationTime")
    if expiration_time is not None:
        if not isinstance(expiration_time, str) or not expiration_time.strip():
            raise TokenMintError("invalid_convai_token_response")
        result["expirationTime"] = expiration_time.strip()

    return result


TokenMinter = Callable[[ServerConfig], Mapping[str, str]]


class AuthTokenDemoServer(ThreadingHTTPServer):
    """Threaded HTTP server carrying immutable demo configuration."""

    daemon_threads = True
    allow_reuse_address = True

    def __init__(
        self,
        server_address: tuple[str, int],
        config: ServerConfig,
        token_minter: TokenMinter = mint_convai_token,
    ) -> None:
        super().__init__(server_address, AuthTokenRequestHandler)
        self.config = config
        self.token_minter = token_minter


class AuthTokenRequestHandler(BaseHTTPRequestHandler):
    """Expose health and token routes without logging credential values."""

    server_version = "ConvaiLocalAuthDemo"
    sys_version = ""
    protocol_version = "HTTP/1.1"

    def do_GET(self) -> None:  # noqa: N802 - BaseHTTPRequestHandler API
        if self._path() != HEALTH_PATH:
            self._send_json(404, {"error": "not_found"})
            return

        if not self._origin_is_allowed():
            self._send_json(403, {"error": "origin_not_allowed"})
            return

        self._send_json(200, {"status": "ok"})

    def do_OPTIONS(self) -> None:  # noqa: N802 - BaseHTTPRequestHandler API
        if self._path() != TOKEN_PATH:
            self._send_json(404, {"error": "not_found"})
            return

        if not self._origin_is_allowed():
            self._send_json(403, {"error": "origin_not_allowed"})
            return

        self.send_response(204)
        self._send_common_headers(0)
        self.send_header("Access-Control-Allow-Methods", "POST, OPTIONS")
        self.send_header("Access-Control-Allow-Headers", "Content-Type")
        self.send_header("Access-Control-Max-Age", "600")
        self.end_headers()

    def do_POST(self) -> None:  # noqa: N802 - BaseHTTPRequestHandler API
        if self._path() != TOKEN_PATH:
            self._send_json(404, {"error": "not_found"})
            return

        if not self._origin_is_allowed():
            self._send_json(403, {"error": "origin_not_allowed"})
            return

        if not self._consume_json_object_body():
            return

        try:
            result = self.server.token_minter(self.server.config)
        except TokenMintError as error:
            self._send_json(error.status, {"error": error.public_code})
            return
        except Exception:
            # Do not expose upstream exceptions, response bodies, or secrets.
            self._send_json(502, {"error": "convai_token_unavailable"})
            return

        self._send_json(200, dict(result))

    def _consume_json_object_body(self) -> bool:
        raw_length = self.headers.get("Content-Length", "0")
        try:
            length = int(raw_length)
        except ValueError:
            self._send_json(400, {"error": "invalid_content_length"})
            return False

        if length < 0:
            self._send_json(400, {"error": "invalid_content_length"})
            return False
        if length > MAX_REQUEST_BYTES:
            self.close_connection = True
            self._send_json(413, {"error": "request_too_large"})
            return False

        raw_body = self.rfile.read(length) if length else b"{}"
        try:
            payload = json.loads(raw_body.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError):
            self._send_json(400, {"error": "invalid_json"})
            return False

        if not isinstance(payload, dict):
            self._send_json(400, {"error": "json_object_required"})
            return False

        return True

    def _origin_is_allowed(self) -> bool:
        origin = self.headers.get("Origin")
        allowed_origin = self.server.config.allowed_origin
        return origin is None or allowed_origin == "*" or origin == allowed_origin

    def _send_json(self, status: int, payload: Mapping[str, str]) -> None:
        body = json.dumps(payload, separators=(",", ":")).encode("utf-8")
        self.send_response(status)
        self._send_common_headers(len(body))
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.end_headers()
        try:
            self.wfile.write(body)
        except (BrokenPipeError, ConnectionResetError):
            pass

    def _send_common_headers(self, content_length: int) -> None:
        self.send_header("Content-Length", str(content_length))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")

        origin = self.headers.get("Origin")
        allowed_origin = self.server.config.allowed_origin
        if allowed_origin == "*":
            self.send_header("Access-Control-Allow-Origin", "*")
        elif origin == allowed_origin:
            self.send_header("Access-Control-Allow-Origin", allowed_origin)
            self.send_header("Vary", "Origin")

    def _path(self) -> str:
        return urlsplit(self.path).path

    def log_request(self, code: object = "-", size: object = "-") -> None:
        # Log only the method, sanitized path, and status. Never log headers or query values.
        sys.stdout.write(f"{self.command} {self._path()} -> {code}\n")
        sys.stdout.flush()

    def log_message(self, format: str, *args: object) -> None:
        # BaseHTTPRequestHandler's default request-line log can include query values.
        return


def load_config() -> ServerConfig:
    api_key = os.environ.get("CONVAI_API_KEY", "").strip()
    if not api_key:
        raise ValueError("Set CONVAI_API_KEY before starting the server.")

    allowed_origin = os.environ.get("AUTH_DEMO_ALLOWED_ORIGIN", "*").strip() or "*"
    connect_url = (
        os.environ.get("CONVAI_CONNECT_URL", DEFAULT_CONVAI_CONNECT_URL).strip()
        or DEFAULT_CONVAI_CONNECT_URL
    )

    raw_timeout = os.environ.get("CONVAI_UPSTREAM_TIMEOUT_SECONDS", "15")
    try:
        timeout = float(raw_timeout)
    except ValueError as error:
        raise ValueError("CONVAI_UPSTREAM_TIMEOUT_SECONDS must be a number.") from error
    if timeout <= 0:
        raise ValueError("CONVAI_UPSTREAM_TIMEOUT_SECONDS must be greater than zero.")

    return ServerConfig(
        convai_api_key=api_key,
        convai_connect_url=connect_url,
        allowed_origin=allowed_origin,
        upstream_timeout_seconds=timeout,
    )


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--host",
        default=os.environ.get("AUTH_DEMO_HOST", DEFAULT_HOST),
        help=f"Bind host (default: {DEFAULT_HOST}).",
    )
    parser.add_argument(
        "--port",
        type=int,
        default=int(os.environ.get("AUTH_DEMO_PORT", str(DEFAULT_PORT))),
        help=f"Bind port (default: {DEFAULT_PORT}).",
    )
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    try:
        config = load_config()
    except ValueError as error:
        print(f"Configuration error: {error}", file=sys.stderr)
        return 2

    server = AuthTokenDemoServer((args.host, args.port), config)
    actual_host, actual_port = server.server_address[:2]
    print(f"Convai auth-token demo listening on http://{actual_host}:{actual_port}")
    print(f"POST {TOKEN_PATH} or GET {HEALTH_PATH}; press Ctrl+C to stop.")
    print("Unity client authorization: not implemented; keep this demo bound to localhost.")
    if args.host not in {"127.0.0.1", "::1", "localhost"}:
        print(
            "Warning: this development server is not production-hardened and is bound beyond localhost.",
            file=sys.stderr,
        )

    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\nStopping server.")
    finally:
        server.server_close()

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
