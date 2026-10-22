#!/usr/bin/env python3
"""Publish an authorized artifact to ManagerCore; Python standard library only."""

from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import http.client
import json
import os
from pathlib import Path
import re
import secrets
import ssl
import sys
import time
from urllib.parse import quote, urljoin, urlsplit, urlunsplit
import uuid

MAX_PACKAGE = 1024 * 1024 * 1024
MAX_JSON = 4 * 1024 * 1024
CHUNK = 256 * 1024
BASE = "/api/v1/agent/publish/software"
EXTENSIONS = {".exe", ".msi", ".msix", ".msixbundle", ".zip", ".7z"}


class PublishError(Exception):
    pass


class TransportError(PublishError):
    pass


class ApiError(PublishError):
    def __init__(self, status: int):
        self.status = status
        meanings = {
            400: "invalid request", 401: "publishing session expired or invalid",
            403: "publishing is not permitted", 404: "software or resource is inaccessible",
            409: "software/version conflict", 413: "package exceeds the server limit",
            415: "unsupported request type", 429: "request rate limit reached",
            507: "server storage is unavailable",
        }
        message = "redirect rejected" if 300 <= status < 400 else meanings.get(status, "server request failed")
        super().__init__(f"HTTP {status}: {message}. Response bodies and credentials are not logged.")


def canonical_version(value: str) -> str:
    if not isinstance(value, str) or not re.fullmatch(r"[0-9]{1,9}(?:\.[0-9]{1,9}){2,3}", value):
        raise PublishError("Version must contain three or four numeric components, each at most 9 digits.")
    parts = [int(x) for x in value.split(".")]
    if len(parts) == 4 and parts[-1] == 0:
        parts.pop()
    return ".".join(str(x) for x in parts)


def identifier(value: str) -> str:
    try:
        result = uuid.UUID(value)
    except (ValueError, TypeError, AttributeError):
        raise PublishError("Software/release ID must be a UUID.") from None
    if result.int == 0:
        raise PublishError("An empty software/release ID is invalid.")
    return str(result)


def origin(url: str) -> tuple[str, str, int]:
    try:
        parsed = urlsplit(url)
        port = parsed.port
        if (parsed.scheme not in ("http", "https") or not parsed.hostname or parsed.username is not None
                or parsed.password is not None or any(c.isspace() or ord(c) < 32 for c in url)):
            raise ValueError()
        if port is not None and not 1 <= port <= 65535:
            raise ValueError()
        return parsed.scheme, parsed.hostname.lower(), port or (443 if parsed.scheme == "https" else 80)
    except (ValueError, TypeError, AttributeError):
        raise PublishError("Server/download URL must be a valid HTTP(S) URL without credentials.") from None


class Session:
    def __init__(self, path: Path):
        try:
            if path.stat().st_size > 64 * 1024:
                raise PublishError("Session file is too large.")
            if os.name != "nt" and path.stat().st_mode & 0o077:
                raise PublishError("Session file must be private (chmod 600).")
            value = json.loads(path.read_text(encoding="utf-8-sig"))
            self.server = value["server"]
            self._token = value["token"]
            expires = value["expiresUtc"]
            self._expires = dt.datetime.fromisoformat(expires.replace("Z", "+00:00"))
            if self._expires.tzinfo is None:
                raise ValueError()
        except PublishError:
            raise
        except (OSError, ValueError, KeyError, TypeError, AttributeError):
            raise PublishError("Cannot load the session JSON; expected server, token and timezone-qualified expiresUtc.") from None
        self._origin = origin(self.server)
        parsed = urlsplit(self.server)
        if parsed.path not in ("", "/") or parsed.query or parsed.fragment:
            raise PublishError("Session server must be an origin, without a path, query or fragment.")
        if not isinstance(self._token, str) or not self._token or len(self._token) > 8192:
            raise PublishError("Session token is invalid.")
        if not self._token.isascii() or any(c.isspace() or ord(c) < 33 or ord(c) == 127 for c in self._token):
            raise PublishError("Session token is invalid.")
        self.server = urlunsplit((parsed.scheme, parsed.netloc, "", "", ""))
        self.ensure_valid()

    def ensure_valid(self):
        if dt.datetime.now(dt.timezone.utc) >= self._expires:
            raise PublishError("Publishing session has expired. Obtain a new session from the ManagerCore webpage.")

    def url(self, path: str) -> str:
        result = urljoin(self.server + "/", path)
        if origin(result) != self._origin:
            raise PublishError("Cross-origin URL rejected; the session server cannot be changed.")
        parsed = urlsplit(result)
        if parsed.query or parsed.fragment:
            raise PublishError("Download/API URLs with query credentials or fragments are not accepted.")
        return result

    def connect(self, path: str, authenticated=True):
        if authenticated:
            self.ensure_valid()
        parsed = urlsplit(self.url(path))
        kind = http.client.HTTPSConnection if parsed.scheme == "https" else http.client.HTTPConnection
        # http.client does not follow redirects or use environment proxy settings.
        connection = kind(parsed.hostname, parsed.port, timeout=120)
        return connection, parsed.path or "/"

    def headers(self):
        return {"Authorization": "Bearer " + self._token, "Accept": "application/json"}

    def redact(self, value: str) -> str:
        return value.replace(self._token, "[redacted]")

    def json_request(self, method: str, path: str, payload=None):
        connection, target = self.connect(path)
        body = None if payload is None else json.dumps(payload, ensure_ascii=False).encode("utf-8")
        headers = self.headers()
        if body is not None:
            headers["Content-Type"] = "application/json"
        try:
            connection.request(method, target, body=body, headers=headers)
            return self.read_json(connection.getresponse())
        except (OSError, http.client.HTTPException):
            raise TransportError("Connection failed or response was interrupted; credentials are not logged.") from None
        finally:
            connection.close()

    @staticmethod
    def read_json(response):
        if not 200 <= response.status < 300:
            raise ApiError(response.status)
        raw = response.read(MAX_JSON + 1)
        if len(raw) > MAX_JSON:
            raise PublishError("Server JSON response exceeds the helper limit.")
        try:
            value = json.loads(raw)
            if not isinstance(value, dict):
                raise ValueError()
        except (ValueError, UnicodeError):
            raise PublishError("Server returned an invalid JSON object.") from None
        return value

    def upload(self, software: str, version: str, stream, file_name: str, size: int, expected_hash: str):
        connection, target = self.connect(f"{BASE}/{software}/releases")
        boundary = "managercore-" + secrets.token_hex(16)
        fallback = "package" + Path(file_name).suffix.lower()
        prefix = (
            f"--{boundary}\r\nContent-Disposition: form-data; name=\"version\"\r\n\r\n{version}\r\n"
            f"--{boundary}\r\nContent-Disposition: form-data; name=\"package\"; filename=\"{fallback}\"; "
            f"filename*=UTF-8''{quote(file_name, safe='')}\r\nContent-Type: application/octet-stream\r\n\r\n"
        ).encode("ascii")
        footer = f"\r\n--{boundary}--\r\n".encode("ascii")
        stream.seek(0)
        digest = hashlib.sha256()
        remaining = size
        try:
            connection.putrequest("POST", target)
            for name, value in self.headers().items():
                connection.putheader(name, value)
            connection.putheader("Content-Type", "multipart/form-data; boundary=" + boundary)
            connection.putheader("Content-Length", str(len(prefix) + size + len(footer)))
            connection.endheaders()
            connection.send(prefix)
            while remaining:
                chunk = stream.read(min(CHUNK, remaining))
                if not chunk:
                    raise PublishError("Local package changed or became truncated; upload was interrupted before its closing boundary.")
                connection.send(chunk)
                digest.update(chunk)
                remaining -= len(chunk)
            if stream.read(1) or digest.hexdigest() != expected_hash or os.fstat(stream.fileno()).st_size != size:
                raise PublishError("Local package changed; upload was interrupted before its closing boundary. Do not reuse this version with different bytes.")
            connection.send(footer)
            return self.read_json(connection.getresponse())
        except (OSError, http.client.HTTPException):
            raise TransportError("Upload connection failed; publication may have completed. Checking release history is required.") from None
        finally:
            connection.close()

    def verify_download(self, release):
        connection, target = self.connect(release["downloadUrl"], authenticated=False)
        try:
            # Public download deliberately carries no Bearer token.
            connection.request("GET", target, headers={"Accept": "application/octet-stream"})
            response = connection.getresponse()
            if response.status != 200:
                raise ApiError(response.status)
            digest = hashlib.sha256()
            total = 0
            while True:
                chunk = response.read(CHUNK)
                if not chunk:
                    break
                total += len(chunk)
                if total > release["size"]:
                    raise PublishError("Downloaded package is larger than its verified release metadata.")
                digest.update(chunk)
            if total != release["size"] or digest.hexdigest() != release["sha256"]:
                raise PublishError("Downloaded package size/SHA-256 does not match the published release.")
        except (OSError, http.client.HTTPException):
            raise TransportError("Download verification was interrupted; the release exists but full download verification is incomplete.") from None
        finally:
            connection.close()


def items(response):
    result = response.get("items")
    if not isinstance(result, list) or any(not isinstance(item, dict) for item in result):
        raise PublishError("Server list response is invalid.")
    return result


def software_view(item):
    result = {key: item[key] for key in ("id", "name", "description", "softwareKey", "acceptsFeedback", "isListed", "createdUtc", "updatedUtc") if key in item}
    result["id"] = identifier(item.get("id"))
    return result


def release_view(session, item):
    release_id = identifier(item.get("id"))
    size = item.get("size")
    sha = item.get("sha256")
    if type(size) is not int or not 0 < size <= MAX_PACKAGE or not isinstance(sha, str) or not re.fullmatch(r"[0-9a-fA-F]{64}", sha):
        raise PublishError("Server release size/SHA-256 is invalid.")
    path = f"/api/v1/distribution/releases/{release_id}/download"
    download = item.get("downloadUrl")
    if not isinstance(download, str) or urlsplit(session.url(download)).path != path:
        raise PublishError("Server release download URL does not match its release ID.")
    result = {key: item[key] for key in ("fileName", "publishedUtc") if key in item}
    result.update(id=release_id, version=canonical_version(item.get("version")), size=size, sha256=sha.lower(), downloadUrl=session.url(download))
    return result


def history(session, software):
    return [release_view(session, item) for item in items(session.json_request("GET", f"{BASE}/{software}/releases"))]


def match_version(releases, version, size, sha):
    matches = [item for item in releases if item["version"] == version]
    if len(matches) > 1:
        raise PublishError("Server returned duplicate versions; no upload was attempted.")
    if not matches:
        return None
    found = matches[0]
    if found["size"] != size or found["sha256"] != sha:
        raise PublishError("This software version already contains different bytes. Existing versions cannot be overwritten; do not invent another version.")
    return found


def recover_release(session, software, version, size, sha):
    for attempt in range(3):
        if attempt:
            time.sleep(attempt)
        try:
            found = match_version(history(session, software), version, size, sha)
            if found:
                return found
        except TransportError:
            continue
        except ApiError as error:
            if error.status < 500 and error.status != 429:
                raise
    raise PublishError("Publication could not be confirmed from history. No POST was repeated. Keep the original version/package and check history with a valid session before retrying.")


def run(session, args):
    if args.command == "list":
        if args.software_id:
            return {"items": history(session, identifier(args.software_id))}
        return {"items": [software_view(item) for item in items(session.json_request("GET", BASE))]}
    if args.command == "create":
        key = args.software_key.strip().lower()
        if not re.fullmatch(r"[a-z0-9][a-z0-9._-]{2,99}", key):
            raise PublishError("softwareKey must be a stable 3-100 character identifier using letters, digits, dot, underscore or hyphen.")
        if not args.name.strip() or len(args.name.strip()) > 100 or len(args.description) > 2000:
            raise PublishError("Software name must be 1-100 characters; description is at most 2000 characters.")
        existing = [item for item in items(session.json_request("GET", BASE)) if item.get("softwareKey") == key]
        if existing:
            if len(existing) != 1:
                raise PublishError("Server returned duplicate software keys.")
            return {"outcome": "reused", "software": software_view(existing[0])}
        try:
            created = session.json_request("POST", BASE, {"softwareKey": key, "name": args.name.strip(), "description": args.description})
            if created.get("softwareKey") != key:
                raise PublishError("Created software key does not match the requested key.")
            return {"outcome": "created_or_reused", "software": software_view(created)}
        except (TransportError, ApiError) as error:
            if isinstance(error, ApiError) and error.status != 409 and error.status < 500:
                raise
            for attempt in range(3):
                if attempt:
                    time.sleep(attempt)
                try:
                    matches = [item for item in items(session.json_request("GET", BASE)) if item.get("softwareKey") == key]
                    if len(matches) == 1:
                        return {"outcome": "recovered", "software": software_view(matches[0])}
                except TransportError:
                    continue
            raise PublishError("Software creation could not be confirmed. No POST was repeated; inspect the stable key before retrying.") from None

    software = identifier(args.software_id)
    version = canonical_version(args.version)
    path = Path(args.package).expanduser().resolve(strict=True)
    if not path.is_file() or path.suffix.lower() not in EXTENSIONS:
        raise PublishError("Package must be an existing EXE/MSI/MSIX/MSIXBundle/ZIP/7Z file.")
    if len(path.name) > 180 or any(ord(c) < 32 or ord(c) == 127 or c in '<>:"/\\|?*' for c in path.name):
        raise PublishError("Package filename is invalid or longer than 180 characters.")
    with path.open("rb") as stream:
        size = os.fstat(stream.fileno()).st_size
        if not 0 < size <= MAX_PACKAGE:
            raise PublishError("Package must be nonempty and at most 1 GiB.")
        digest = hashlib.sha256()
        for chunk in iter(lambda: stream.read(CHUNK), b""):
            digest.update(chunk)
        sha = digest.hexdigest()
        if stream.tell() != size or os.fstat(stream.fileno()).st_size != size:
            raise PublishError("Package changed while hashing; no upload was attempted.")
        release = match_version(history(session, software), version, size, sha)
        outcome = "already_published"
        if release is None:
            outcome = "published"
            expected_id = None
            try:
                receipt = session.upload(software, version, stream, path.name, size, sha)
                expected_id = identifier(receipt.get("id"))
                if canonical_version(receipt.get("version")) != version or receipt.get("size") != size or str(receipt.get("sha256", "")).lower() != sha:
                    raise PublishError("Upload receipt does not match local bytes. Do not repeat the POST; inspect release history.")
            except (TransportError, ApiError) as error:
                if isinstance(error, ApiError) and error.status != 409 and error.status < 500:
                    raise
                outcome = "recovered"
            release = recover_release(session, software, version, size, sha)
            if expected_id is not None and release["id"] != expected_id:
                raise PublishError("Release history ID differs from the upload receipt; publication was not accepted by this helper.")
    if args.verify_download:
        session.verify_download(release)
    return {"outcome": outcome, "softwareId": software, "release": release, "downloadVerified": args.verify_download}


def main():
    parser = argparse.ArgumentParser(description="Publish an authorized local artifact to ManagerCore; no credentials are printed.")
    parser.add_argument("--session", required=True, type=Path, help="Private JSON file containing server, token and expiresUtc")
    commands = parser.add_subparsers(dest="command", required=True)
    listing = commands.add_parser("list", help="List owned software, or releases for one software")
    listing.add_argument("--software-id")
    create = commands.add_parser("create", help="Create/reuse software using a stable owner-scoped key")
    create.add_argument("--software-key", required=True)
    create.add_argument("--name", required=True)
    create.add_argument("--description", default="")
    publish = commands.add_parser("publish", help="Publish one prebuilt package; never overwrite a version")
    publish.add_argument("--software-id", required=True)
    publish.add_argument("--version", required=True)
    publish.add_argument("--package", required=True)
    publish.add_argument("--verify-download", action="store_true")
    args = parser.parse_args()
    session = None
    try:
        session = Session(args.session.expanduser().resolve(strict=True))
        result = run(session, args)
        print(session.redact(json.dumps(result, ensure_ascii=False, indent=2)))
        return 0
    except (PublishError, OSError, ValueError, ssl.SSLError) as error:
        # Do not print arbitrary exception data, HTTP headers or response bodies.
        message = str(error) if isinstance(error, PublishError) else "Local file or TLS operation failed; check the selected artifact and session file."
        print("Error: " + (session.redact(message) if session else message), file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
