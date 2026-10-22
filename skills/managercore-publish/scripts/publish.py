#!/usr/bin/env python3
"""Publish an authorized artifact to ManagerCore; Python standard library only."""

from __future__ import annotations

import argparse
import hashlib
import http.client
import ipaddress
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
SKILL_ROOT = Path(__file__).resolve().parents[1]
SKILL_FILES = ("SKILL.md", "scripts/publish.py", "references/api.md")
DEFAULT_CONNECTION = SKILL_ROOT / "connection.json"
DELTA_ALGORITHM = "xdelta3-3.2.1-lzma"
DELTA_STATUSES = {"pending", "building", "ready", "skipped", "failed"}


class PublishError(Exception):
    pass


class TransportError(PublishError):
    pass


class ApiError(PublishError):
    def __init__(self, status: int):
        self.status = status
        meanings = {
            400: "invalid request", 401: "publisher connection is invalid",
            403: "publishing is not permitted", 404: "software or resource is inaccessible",
            409: "software/version conflict", 413: "package exceeds the server limit",
            415: "unsupported request type", 429: "request rate limit reached",
            507: "server storage is unavailable",
        }
        message = "unexpected redirect" if 300 <= status < 400 else meanings.get(status, "server request failed")
        super().__init__(f"HTTP {status}: {message}.")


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


def http_url(url: str) -> str:
    try:
        parsed = urlsplit(url.strip())
        port = parsed.port
        if parsed.scheme not in ("http", "https") or not parsed.hostname or any(c.isspace() for c in parsed.hostname):
            raise ValueError()
        if port is not None and not 1 <= port <= 65535:
            raise ValueError()
        host = parsed.hostname.lower()
        if ":" in host:
            host = "[" + host + "]"
        authority = host + (":" + str(port) if port and port != (443 if parsed.scheme == "https" else 80) else "")
        if parsed.username is not None:
            authority = parsed.netloc.rsplit("@", 1)[0] + "@" + authority
        path = urlsplit(urljoin(f"{parsed.scheme}://{authority}/", parsed.path or "/")).path
        path = quote(path, safe="/:%@!$&'()*+,;=-._~")
        query = quote(parsed.query, safe="=&?/:%@!$'()*+,;=-._~")
        fragment = quote(parsed.fragment, safe="=&?/:%@!$'()*+,;=-._~#")
        def escapes(value):
            return re.sub(r"%([0-9a-fA-F]{2})", lambda match: chr(int(match[1], 16)) if chr(int(match[1], 16)) in "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~" else "%" + match[1].upper(), value)
        # Uri.AbsoluteUri also removes dot segments revealed by decoding %2e.
        path = urlsplit(urljoin(f"{parsed.scheme}://{authority}/", escapes(path))).path
        return urlunsplit((parsed.scheme, authority, path, escapes(query), escapes(fragment)))
    except (ValueError, TypeError, AttributeError):
        raise PublishError("URL must be an absolute HTTP(S) address.") from None


def website_url(value: str) -> str:
    result = http_url(value)
    host = urlsplit(result).hostname
    try:
        unspecified = ipaddress.ip_address(host).is_unspecified
    except ValueError:
        unspecified = host == "0"
    if unspecified:
        raise PublishError("Use a reachable website host or IP and port, not the unspecified listening address 0.0.0.0 or ::.")
    return result


class Connection:
    def __init__(self, path: Path):
        try:
            value = json.loads(path.read_text(encoding="utf-8-sig"))
            self.server = http_url(value["server"])
            self._token = value["token"]
        except PublishError:
            raise
        except (OSError, ValueError, KeyError, TypeError, AttributeError):
            raise PublishError("Save connection.json beside SKILL.md with server and token, or select it with --connection.") from None
        if not isinstance(self._token, str) or not self._token or "\r" in self._token or "\n" in self._token:
            raise PublishError("Connection token is invalid.")

    def url(self, path: str) -> str:
        return http_url(urljoin(self.server, path))

    def connect(self, path: str, authenticated=True):
        parsed = urlsplit(self.url(path))
        kind = http.client.HTTPSConnection if parsed.scheme == "https" else http.client.HTTPConnection
        connection = kind(parsed.hostname, parsed.port, timeout=120)
        target = (parsed.path or "/") + ("?" + parsed.query if parsed.query else "")
        return connection, target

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
            raise TransportError("Connection failed or response was interrupted.") from None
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


def skill_version(value):
    if not isinstance(value, str) or not re.fullmatch(r"[0-9]{1,9}(?:\.[0-9]{1,9}){2}", value):
        raise PublishError("Skill version must contain three numeric components.")
    return tuple(int(part) for part in value.split("."))


def local_skill_version():
    """Read only the small metadata.version frontmatter shape; no YAML dependency."""
    try:
        lines = (SKILL_ROOT / "SKILL.md").read_text(encoding="utf-8-sig").splitlines()
    except FileNotFoundError:
        return None
    if not lines or lines[0] != "---":
        return None
    in_metadata = False
    version = None
    for line in lines[1:]:
        if line == "---":
            return version
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        if not line[0].isspace():
            in_metadata = line.rstrip() == "metadata:"
        elif in_metadata and line.startswith("  version:"):
            value = line[len("  version:"):].strip()
            if len(value) >= 2 and value[0] == value[-1] and value[0] in "\"'":
                value = value[1:-1]
            try:
                skill_version(value)
            except PublishError:
                return None
            if version is not None:
                return None
            version = value
    return None


def check_update(args):
    result = {"localVersion": None, "remoteVersion": None, "status": "update_check_failed",
              "needsUpdate": None, "downloadUrl": None, "reasons": []}
    try:
        result["localVersion"] = local_skill_version()
        if args.server:
            server = http_url(args.server)
        else:
            try:
                config = json.loads(args.connection.expanduser().resolve().read_text(encoding="utf-8-sig"))
                server = http_url(config["server"])
            except (OSError, ValueError, KeyError, TypeError, AttributeError):
                raise PublishError("Choose check-update --server URL or save a server in connection.json.") from None
        parsed = urlsplit(http_url(urljoin(server, "/api/v1/browser/skills")))
        kind = http.client.HTTPSConnection if parsed.scheme == "https" else http.client.HTTPConnection
        connection = kind(parsed.hostname, parsed.port, timeout=15)
        try:
            # The public manifest never carries the publisher's Bearer token.
            connection.request("GET", parsed.path + ("?" + parsed.query if parsed.query else ""), headers={"Accept": "application/json"})
            response = Connection.read_json(connection.getresponse())
        except (OSError, http.client.HTTPException):
            raise TransportError("The update manifest could not be reached or read; the local Skill version is unconfirmed.") from None
        finally:
            connection.close()
        matches = [item for item in items(response) if item.get("name") == "managercore-publish"]
        if len(matches) != 1:
            raise PublishError("The manifest must contain one managercore-publish entry.")
        remote = matches[0]
        remote_version = skill_version(remote.get("version"))
        hashes = remote.get("fileHashes")
        if not isinstance(hashes, dict) or any(not isinstance(hashes.get(name), str) or not re.fullmatch(r"[0-9a-fA-F]{64}", hashes[name]) for name in SKILL_FILES):
            raise PublishError("The manifest is missing valid SHA-256 values for the three Skill files.")
        archive_hash = remote.get("sha256")
        if not isinstance(archive_hash, str) or not re.fullmatch(r"[0-9a-fA-F]{64}", archive_hash):
            raise PublishError("The manifest ZIP SHA-256 is invalid.")
        if not isinstance(remote.get("downloadPath"), str) or not remote["downloadPath"]:
            raise PublishError("The manifest downloadPath is missing.")
        result.update(remoteVersion=remote["version"], downloadUrl=http_url(urljoin(server, remote["downloadPath"])),
                      sha256=archive_hash.lower(), fileHashes={name: hashes[name].lower() for name in SKILL_FILES})
        local_version = skill_version(result["localVersion"]) if result["localVersion"] is not None else None
        if local_version is not None and local_version > remote_version:
            result.update(status="local_newer", needsUpdate=False, reasons=["local_version_newer; keep the installed Skill without downgrading"])
            return result
        reasons = []
        if local_version is None:
            reasons.append("local_version_missing_or_invalid")
        elif local_version < remote_version:
            reasons.append("local_version_older")
        for name in SKILL_FILES:
            path = SKILL_ROOT / name
            if not path.is_file():
                reasons.append("local_file_missing: " + name)
            elif local_version == remote_version and hashlib.sha256(path.read_bytes()).hexdigest() != hashes[name].lower():
                reasons.append("local_file_hash_mismatch: " + name)
        result.update(status="update_available" if reasons else "up_to_date", needsUpdate=bool(reasons), reasons=reasons)
    except (PublishError, OSError, ValueError, UnicodeError) as error:
        message = str(error) if isinstance(error, PublishError) else "Local Skill or connection data could not be read; the update check is incomplete."
        result.update(status="update_check_failed", needsUpdate=None, reasons=[message])
    return result


def software_view(item):
    result = {key: item[key] for key in ("id", "name", "description", "softwareKey", "acceptsFeedback", "isListed", "createdUtc", "updatedUtc") if key in item}
    result["id"] = identifier(item.get("id"))
    if "websiteUrl" in item:
        result["websiteUrl"] = http_url(item["websiteUrl"]) if item["websiteUrl"] is not None else None
    return result


def owned_software(session, software):
    matches = [software_view(item) for item in items(session.json_request("GET", BASE)) if item.get("id") == software]
    if len(matches) != 1:
        raise PublishError("Software was not found in the publisher's software list.")
    return matches[0]


def update_website(session, software, url):
    current = owned_software(session, software)
    if "websiteUrl" in current and current["websiteUrl"] == url:
        return {"softwareId": software, "status": "already_set", "websiteUrl": url}
    recovered = False
    try:
        session.json_request("PUT", f"{BASE}/{software}/website", {"url": url})
    except PublishError as error:
        if isinstance(error, ApiError) and error.status < 500 and error.status not in (409, 429):
            raise
        recovered = True
    # A receipt or interrupted connection is insufficient: verify persisted metadata once.
    # PUT is idempotent, but do not silently repeat it after an uncertain result.
    confirmed = owned_software(session, software)
    if "websiteUrl" not in confirmed or confirmed["websiteUrl"] != url:
        raise PublishError("Website update could not be confirmed from the software list. No PUT was repeated; query owned software before retrying.")
    return {"softwareId": software, "status": "recovered" if recovered else "updated", "websiteUrl": url}


def release_view(session, item):
    release_id = identifier(item.get("id"))
    result = {key: item[key] for key in ("fileName", "publishedUtc") if key in item}
    kind = item.get("kind", "package")
    result.update(id=release_id, version=canonical_version(item.get("version")), kind=kind)
    if kind == "link":
        result.update(url=http_url(item.get("url")), downloadUrl=session.url(item.get("downloadUrl") or item.get("url")))
    elif kind == "package":
        size = item.get("size")
        sha = item.get("sha256")
        if type(size) is not int or not 0 < size <= MAX_PACKAGE or not isinstance(sha, str) or not re.fullmatch(r"[0-9a-fA-F]{64}", sha):
            raise PublishError("Server release size/SHA-256 is invalid.")
        download = item.get("downloadUrl")
        if not isinstance(download, str):
            raise PublishError("Server release download URL is missing.")
        result.update(size=size, sha256=sha.lower(), url=session.url(item["url"]) if item.get("url") else None, downloadUrl=session.url(download))
    else:
        raise PublishError("Server release kind must be package or link.")
    return result


def history(session, software):
    return [release_view(session, item) for item in items(session.json_request("GET", f"{BASE}/{software}/releases"))]


def delta_view(session, item):
    status = item.get("status")
    if status not in DELTA_STATUSES:
        raise PublishError("Server delta status is invalid.")
    result = {key: identifier(item.get(key)) for key in ("id", "softwareId", "fromReleaseId", "toReleaseId")}
    result.update(fromVersion=canonical_version(item.get("fromVersion")), toVersion=canonical_version(item.get("toVersion")),
                  status=status, algorithm=item.get("algorithm"), reason=item.get("reason"))
    if tuple(map(int, result["fromVersion"].split("."))) >= tuple(map(int, result["toVersion"].split("."))):
        raise PublishError("Server delta versions are not ordered.")
    for key in ("fromSha256", "toSha256"):
        value = item.get(key)
        if not isinstance(value, str) or not re.fullmatch(r"[0-9a-fA-F]{64}", value):
            raise PublishError("Server delta base/target SHA-256 is invalid.")
        result[key] = value.lower()
    to_size = item.get("toSize")
    if type(to_size) is not int or not 0 < to_size <= MAX_PACKAGE:
        raise PublishError("Server delta target size is invalid.")
    result.update(toSize=to_size, patchSize=item.get("patchSize"), patchSha256=item.get("patchSha256"), patchUrl=None)
    if status == "ready":
        patch_size, patch_hash, patch_url = item.get("patchSize"), item.get("patchSha256"), item.get("patchUrl")
        if result["algorithm"] != DELTA_ALGORITHM or type(patch_size) is not int or patch_size <= 0 or patch_size * 5 >= to_size * 3 or not isinstance(patch_hash, str) or not re.fullmatch(r"[0-9a-fA-F]{64}", patch_hash) or not isinstance(patch_url, str) or not patch_url:
            raise PublishError("Ready delta algorithm, size, SHA-256 or download URL is invalid.")
        result.update(patchSize=patch_size, patchSha256=patch_hash.lower(), patchUrl=session.url(patch_url))
    return result


def delta_history(session, software):
    result = [delta_view(session, item) for item in items(session.json_request("GET", f"{BASE}/{software}/deltas"))]
    if any(item["softwareId"] != software for item in result):
        raise PublishError("Server delta history belongs to a different software.")
    return result


def unsupported_deltas(software):
    return {"softwareId": software, "status": "unsupported", "items": [], "reason": "This server does not support delta generation; the complete package remains available."}


def queue_delta(session, software, from_version, to_version):
    if tuple(map(int, from_version.split("."))) >= tuple(map(int, to_version.split("."))):
        raise PublishError("Delta base version must be older than its target version.")
    recovered = False
    try:
        delta = delta_view(session, session.json_request("POST", f"{BASE}/{software}/deltas", {"fromVersion": from_version, "toVersion": to_version}))
    except (TransportError, ApiError) as error:
        if isinstance(error, ApiError):
            if error.status == 404:
                try:
                    delta_history(session, software)
                except ApiError as lookup_error:
                    if lookup_error.status == 404:
                        return unsupported_deltas(software)
                    raise
                raise PublishError("Delta software/version pair was not found or is inaccessible; no delta queue result was confirmed.") from None
            if error.status < 500 and error.status != 409:
                raise
        # A queue request is not a generation result. Query once; do not repeat POST or wait for the worker.
        matches = [item for item in delta_history(session, software) if item["fromVersion"] == from_version and item["toVersion"] == to_version]
        if len(matches) != 1:
            raise PublishError("Delta queue request could not be confirmed. No POST was repeated; query deltas before retrying.") from None
        delta, recovered = matches[0], True
    if delta["softwareId"] != software or delta["fromVersion"] != from_version or delta["toVersion"] != to_version:
        raise PublishError("Delta response does not match the requested software/version pair.")
    return {"softwareId": software, "status": delta["status"], "items": [delta], "requestRecovered": recovered}


def publish_delta_status(session, software, release, from_version=None):
    try:
        if from_version:
            result = queue_delta(session, software, from_version, release["version"])
            candidates = result["items"]
        else:
            candidates = [item for item in delta_history(session, software) if item["toReleaseId"] == release["id"]]
            result = {"softwareId": software, "status": "not_available", "items": candidates,
                      "reason": "No delta for this target is confirmed yet; the complete package is published."}
        for delta in candidates:
            if delta["toReleaseId"] != release["id"] or delta["toVersion"] != release["version"] or delta["toSha256"] != release["sha256"] or delta["toSize"] != release["size"]:
                raise PublishError("Delta target does not match the confirmed complete package.")
        if candidates:
            rank = {"ready": 0, "building": 1, "pending": 2, "failed": 3, "skipped": 4}
            selected = min(candidates, key=lambda item: rank[item["status"]])
            result.update(status=selected["status"], reason=selected.get("reason"))
        return result
    except ApiError as error:
        if error.status == 404:
            return unsupported_deltas(software)
        return {"softwareId": software, "status": "query_failed", "items": [], "reason": str(error)}
    except PublishError as error:
        return {"softwareId": software, "status": "query_failed", "items": [], "reason": str(error)}


def match_version(releases, version, expected):
    matches = [item for item in releases if item["version"] == version]
    if len(matches) > 1:
        raise PublishError("Server returned duplicate versions; no upload was attempted.")
    if not matches:
        return None
    found = matches[0]
    if found["kind"] != expected["kind"]:
        raise PublishError("This version already has a different release type (package/link). Existing versions cannot be overwritten.")
    if found["kind"] == "link" and found["url"] != expected["url"]:
        raise PublishError("This version already points to a different URL. Existing versions cannot be overwritten.")
    if found["kind"] == "package" and (found["size"] != expected["size"] or found["sha256"] != expected["sha256"]):
        raise PublishError("This software version already contains different bytes. Existing versions cannot be overwritten; do not invent another version.")
    return found


def recover_release(session, software, version, expected):
    for attempt in range(3):
        if attempt:
            time.sleep(attempt)
        try:
            found = match_version(history(session, software), version, expected)
            if found:
                return found
        except TransportError:
            continue
        except ApiError as error:
            if error.status < 500 and error.status != 429:
                raise
    raise PublishError("Publication could not be confirmed from history. No POST was repeated. Keep the original version/content and check history before retrying.")


def publish_link(session, args, software, version):
    expected = {"kind": "link", "url": website_url(args.url)}
    release = match_version(history(session, software), version, expected)
    outcome = "already_published"
    if release is None:
        outcome = "published"
        expected_id = None
        try:
            receipt = release_view(session, session.json_request("POST", f"{BASE}/{software}/links", {"version": version, "url": expected["url"]}))
            if match_version([receipt], version, expected) is None:
                raise PublishError("Link receipt does not match the requested version/URL; inspect history before retrying.")
            expected_id = receipt["id"]
        except (TransportError, ApiError) as error:
            if isinstance(error, ApiError) and error.status != 409 and error.status < 500:
                raise
            outcome = "recovered"
        release = recover_release(session, software, version, expected)
        if expected_id is not None and release["id"] != expected_id:
            raise PublishError("Link history ID differs from its publication receipt.")
    return {"outcome": outcome, "softwareId": software, "release": release}


def run(session, args):
    if args.command == "website":
        return update_website(session, identifier(args.software_id), None if args.clear else website_url(args.url))
    if args.command == "deltas":
        software = identifier(args.software_id)
        try:
            return {"softwareId": software, "items": delta_history(session, software)}
        except ApiError as error:
            if error.status == 404:
                return unsupported_deltas(software)
            raise
    if args.command == "build-delta":
        return queue_delta(session, identifier(args.software_id), canonical_version(args.from_version), canonical_version(args.to_version))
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
    if args.command == "link":
        return publish_link(session, args, software, version)
    requested_website = website_url(args.website_url) if args.website_url is not None else None
    delta_from = canonical_version(args.delta_from) if args.delta_from else None
    if delta_from and tuple(map(int, delta_from.split("."))) >= tuple(map(int, version.split("."))):
        raise PublishError("Delta base version must be older than its target version.")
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
        expected = {"kind": "package", "size": size, "sha256": sha}
        release = match_version(history(session, software), version, expected)
        outcome = "already_published"
        if release is None:
            outcome = "published"
            expected_id = None
            try:
                receipt = session.upload(software, version, stream, path.name, size, sha)
                expected_id = identifier(receipt.get("id"))
                if receipt.get("kind", "package") != "package" or canonical_version(receipt.get("version")) != version or receipt.get("size") != size or str(receipt.get("sha256", "")).lower() != sha:
                    raise PublishError("Upload receipt does not match local bytes. Do not repeat the POST; inspect release history.")
            except (TransportError, ApiError) as error:
                if isinstance(error, ApiError) and error.status != 409 and error.status < 500:
                    raise
                outcome = "recovered"
            release = recover_release(session, software, version, expected)
            if expected_id is not None and release["id"] != expected_id:
                raise PublishError("Release history ID differs from the upload receipt; publication was not accepted by this helper.")
    if args.verify_download:
        session.verify_download(release)
    result = {"outcome": outcome, "softwareId": software, "release": release, "downloadVerified": args.verify_download,
              "delta": publish_delta_status(session, software, release, delta_from)}
    if requested_website is not None:
        try:
            result["website"] = update_website(session, software, requested_website)
        except PublishError as error:
            result["website"] = {"softwareId": software, "status": "update_failed", "requestedUrl": requested_website, "reason": str(error)}
    return result


def main():
    parser = argparse.ArgumentParser(description="Publish packages or application links using your installed ManagerCore connection.")
    parser.add_argument("--connection", "--session", dest="connection", default=DEFAULT_CONNECTION, type=Path, help="Connection JSON; defaults to connection.json beside SKILL.md")
    commands = parser.add_subparsers(dest="command", required=True)
    update = commands.add_parser("check-update", help="Anonymously compare the installed Skill version/files with the server manifest")
    update.add_argument("--server", help="Manifest server for first installation; otherwise use connection.json's server")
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
    publish.add_argument("--delta-from", help="Explicitly queue a base-version to target delta after the complete package is confirmed")
    publish.add_argument("--website-url", help="Set the software's independent running website URL after confirming the complete package")
    website = commands.add_parser("website", help="Set or clear the software's running website URL without creating a release")
    website.add_argument("software_id")
    website_choice = website.add_mutually_exclusive_group(required=True)
    website_choice.add_argument("--url", help="Actual HTTP(S) website host or IP and port")
    website_choice.add_argument("--clear", action="store_true", help="Clear only the software website URL; keep its release history")
    deltas = commands.add_parser("deltas", help="Query delta generation states without waiting for background work")
    deltas.add_argument("software_id")
    build_delta = commands.add_parser("build-delta", help="Queue or retry a delta between two already published package versions")
    build_delta.add_argument("software_id")
    build_delta.add_argument("--from-version", required=True)
    build_delta.add_argument("--to-version", required=True)
    link = commands.add_parser("link", help="Publish an HTTP(S) application address")
    link.add_argument("--software-id", required=True)
    link.add_argument("--version", required=True)
    link.add_argument("--url", required=True)
    args = parser.parse_args()
    if args.command == "check-update":
        result = check_update(args)
        print(json.dumps(result, ensure_ascii=False, indent=2))
        return 1 if result["status"] == "update_check_failed" else 0
    session = None
    try:
        session = Connection(args.connection.expanduser().resolve())
        result = run(session, args)
        print(session.redact(json.dumps(result, ensure_ascii=False, indent=2)))
        return 0
    except (PublishError, OSError, ValueError, ssl.SSLError) as error:
        # Do not print arbitrary exception data, HTTP headers or response bodies.
        message = str(error) if isinstance(error, PublishError) else "Local file or TLS operation failed; check the selected artifact and connection file."
        print("Error: " + (session.redact(message) if session else message), file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
