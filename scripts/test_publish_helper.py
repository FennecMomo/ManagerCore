"""Exercise the shipped publishing CLI against an isolated local HTTP server.

Run: python -B scripts/test_publish_helper.py
No real ManagerCore service, global Skill installation, or external tools are used.
"""
from __future__ import annotations

from collections import Counter
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import re
import shutil
import socket
import subprocess
import sys
import tempfile
import threading
import unittest
from urllib.parse import unquote, urlsplit


ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "skills" / "managercore-publish"
SOFTWARE = "11111111-1111-4111-8111-111111111111"
BASE_RELEASE = "22222222-2222-4222-8222-222222222222"
TARGET_RELEASE = "33333333-3333-4333-8333-333333333333"
DELTA = "44444444-4444-4444-8444-444444444444"
API = "/api/v1/agent/publish/software"
RELEASES = f"{API}/{SOFTWARE}/releases"
DELTAS = f"{API}/{SOFTWARE}/deltas"
WEBSITE = f"{API}/{SOFTWARE}/website"
TOKEN = "isolated-test-token"
PAYLOAD = b"MZ-isolated-package-content\n" * 4096
HASH = hashlib.sha256(PAYLOAD).hexdigest()
FILES = ("SKILL.md", "scripts/publish.py", "references/api.md")


def target_release():
    return {"id": TARGET_RELEASE, "softwareId": SOFTWARE, "version": "2.0.0", "kind": "package", "fileName": "artifact.zip", "size": len(PAYLOAD), "sha256": HASH, "url": "/mock/package", "downloadUrl": "/mock/package"}


def base_release():
    return {**target_release(), "id": BASE_RELEASE, "version": "1.0.0", "sha256": "b" * 64}


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def send_json(self, value, status=200):
        raw = json.dumps(value).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def interrupted(self):
        self.close_connection = True
        self.connection.shutdown(socket.SHUT_RDWR)

    def delta(self):
        state = self.server.state
        result = {"id": DELTA, "softwareId": SOFTWARE, "fromReleaseId": BASE_RELEASE, "toReleaseId": TARGET_RELEASE,
                  "fromVersion": "1.0.0", "toVersion": "2.0.0", "algorithm": "xdelta3-3.2.1-lzma",
                  "fromSha256": "b" * 64, "toSha256": HASH, "toSize": len(PAYLOAD), "status": state["delta_status"],
                  "patchSize": 0, "patchSha256": None, "patchUrl": None, "reason": state.get("reason")}
        if state["delta_status"] == "ready":
            result.update(patchSize=len(PAYLOAD) // 10, patchSha256="c" * 64, patchUrl="/mock/patch.xdelta")
        result.update(state.get("delta_overrides", {}))
        return result

    def do_GET(self):
        path = urlsplit(self.path).path
        state = self.server.state
        state["calls"][("GET", path)] += 1
        if path == "/api/v1/browser/skills":
            state["manifest_authenticated"] = self.headers.get("Authorization") is not None
            self.send_json({"items": [{"name": "managercore-publish", "version": "1.2.1", "serverVersion": "99.0.0", "downloadPath": "/skill.zip", "sha256": "d" * 64,
                                       "fileHashes": {name: hashlib.sha256((SOURCE / name).read_bytes()).hexdigest() for name in FILES}}]})
            return
        if path == "/mock/package":
            state["download_authenticated"] = self.headers.get("Authorization") is not None
            self.send_response(200)
            self.send_header("Content-Length", str(len(PAYLOAD)))
            self.end_headers()
            self.wfile.write(PAYLOAD)
            return
        if self.headers.get("Authorization") != "Bearer " + TOKEN:
            self.send_json({}, 401)
            return
        if path == API:
            if state.get("website_get_fail_after_put") and state["calls"][("PUT", WEBSITE)]:
                self.send_json({}, 503)
                return
            software = {"id": SOFTWARE, "name": "Isolated app", "description": "", "softwareKey": "test.app"}
            if not state.get("omit_website"):
                software["websiteUrl"] = state["website_url"]
            self.send_json({"items": [software]})
        elif path == RELEASES:
            self.send_json({"items": [base_release()] + ([target_release()] if state["target_exists"] else []) + ([state["link"]] if state.get("link") else [])})
        elif path == DELTAS:
            if state["delta_get_code"] != 200:
                self.send_json({}, state["delta_get_code"])
            else:
                self.send_json({"items": [self.delta()] if state["has_delta"] else []})
        else:
            self.send_json({}, 404)

    def do_POST(self):
        path = urlsplit(self.path).path
        state = self.server.state
        state["calls"][("POST", path)] += 1
        raw = self.rfile.read(int(self.headers.get("Content-Length", "0")))
        if self.headers.get("Authorization") != "Bearer " + TOKEN:
            self.send_json({}, 401)
            return
        if path == RELEASES:
            boundary = self.headers["Content-Type"].split("boundary=", 1)[1]
            parts = raw.split(("--" + boundary).encode())
            version = parts[1].split(b"\r\n\r\n", 1)[1][:-2].decode()
            package = parts[2].split(b"\r\n\r\n", 1)[1][:-2]
            if version != "2.0.0" or package != PAYLOAD:
                self.send_json({}, 400)
                return
            if state["target_exists"]:
                self.send_json({}, 409)
                return
            state["target_exists"] = True
            state["has_delta"] = state["auto_delta"]
            if state["interrupt_package"]:
                self.interrupted()
            else:
                self.send_json(target_release(), 201)
        elif path == DELTAS:
            if state["delta_post_code"] not in (200, 202):
                self.send_json({}, state["delta_post_code"])
                return
            request = json.loads(raw)
            state["queue_request"] = request
            if request != {"fromVersion": "1.0.0", "toVersion": "2.0.0"}:
                self.send_json({}, 400)
                return
            state["has_delta"] = True
            if state["delta_status"] != "ready":
                state["delta_status"] = "pending"
            if state["interrupt_delta"]:
                self.interrupted()
            else:
                self.send_json(self.delta(), 200 if state["delta_status"] == "ready" else 202)
        elif path == f"{API}/{SOFTWARE}/links":
            request = json.loads(raw)
            state["link"] = {"id": "55555555-5555-4555-8555-555555555555", "kind": "link", "version": request["version"], "url": request["url"], "downloadUrl": request["url"]}
            state["website_url"] = request["url"]
            self.send_json(state["link"], 201)
        else:
            self.send_json({}, 404)


    def do_PUT(self):
        path = urlsplit(self.path).path
        state = self.server.state
        state["calls"][("PUT", path)] += 1
        raw = self.rfile.read(int(self.headers.get("Content-Length", "0")))
        if self.headers.get("Authorization") != "Bearer " + TOKEN:
            self.send_json({}, 401)
            return
        if path != WEBSITE:
            self.send_json({}, 404)
            return
        state["website_request"] = json.loads(raw)
        code = state["website_put_code"]
        if (200 <= code < 300 or state.get("website_apply_on_error")) and not state.get("website_ignore_update"):
            state["website_url"] = state["website_request"]["url"]
        if state["interrupt_website"]:
            self.interrupted()
        else:
            self.send_json({"websiteUrl": state["website_url"]}, code)


class PublishHelperTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        (ROOT / ".local").mkdir(exist_ok=True)
        cls.temporary = tempfile.TemporaryDirectory(prefix="publish-helper-tests-", dir=ROOT / ".local")
        cls.root = Path(cls.temporary.name)
        cls.installed = cls.root / "installed" / "managercore-publish"
        for name in FILES:
            destination = cls.installed / name
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(SOURCE / name, destination)
        cls.working = cls.root / "unrelated-working-directory"
        cls.working.mkdir()
        cls.package = cls.working / "artifact.zip"
        cls.package.write_bytes(PAYLOAD)
        cls.http = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        cls.thread = threading.Thread(target=cls.http.serve_forever, daemon=True)
        cls.thread.start()
        cls.server = f"http://127.0.0.1:{cls.http.server_port}"
        cls.connection = cls.installed / "connection.json"
        cls.connection.write_text(json.dumps({"server": cls.server, "token": TOKEN}), encoding="utf-8")

    @classmethod
    def tearDownClass(cls):
        cls.http.shutdown()
        cls.http.server_close()
        cls.thread.join()
        cls.temporary.cleanup()

    def setUp(self):
        self.state = {"calls": Counter(), "target_exists": False, "has_delta": False, "auto_delta": True, "delta_status": "pending",
                      "delta_get_code": 200, "delta_post_code": 202, "interrupt_package": False, "interrupt_delta": False,
                      "website_url": None, "website_put_code": 200, "interrupt_website": False}
        self.http.state = self.state

    def cli(self, *arguments, code=0):
        result = subprocess.run([sys.executable, "-B", str(self.installed / "scripts" / "publish.py"), *arguments], cwd=self.working,
                                capture_output=True, text=True, encoding="utf-8", timeout=15)
        self.assertNotIn(TOKEN, result.stdout + result.stderr)
        self.assertEqual(result.returncode, code, result.stderr)
        return json.loads(result.stdout) if code == 0 else result.stderr

    def publish(self, *extra, code=0):
        return self.cli("publish", "--software-id", SOFTWARE, "--version", "02.000.0.0", "--package", str(self.package), *extra, code=code)

    def test_full_publish_reports_pending_without_waiting_or_extra_queue_post(self):
        result = self.publish("--verify-download")
        self.assertEqual(result["outcome"], "published")
        self.assertEqual(result["delta"]["status"], "pending")
        self.assertTrue(result["downloadVerified"])
        self.assertFalse(self.state["download_authenticated"])
        self.assertEqual(self.state["calls"][("GET", DELTAS)], 1)
        self.assertEqual(self.state["calls"][("POST", DELTAS)], 0)

    def test_existing_full_package_can_queue_an_explicit_delta(self):
        self.state["target_exists"] = True
        result = self.publish("--delta-from", "01.0.0.0")
        self.assertEqual(result["outcome"], "already_published")
        self.assertEqual(result["delta"]["status"], "pending")
        self.assertEqual(self.state["queue_request"], {"fromVersion": "1.0.0", "toVersion": "2.0.0"})
        self.assertEqual(self.state["calls"][("POST", RELEASES)], 0)

    def test_ready_delta_list_and_repeat_build_report_available_data(self):
        self.state.update(target_exists=True, has_delta=True, delta_status="ready")
        listed = self.cli("deltas", SOFTWARE)
        self.assertEqual(listed["items"][0]["patchUrl"], self.server + "/mock/patch.xdelta")
        result = self.cli("build-delta", SOFTWARE, "--from-version", "1.0.0", "--to-version", "2.0.0")
        self.assertEqual(result["status"], "ready")
        self.assertEqual(self.state["calls"][("POST", DELTAS)], 1)

    def test_failed_delta_is_explicitly_retryable(self):
        self.state.update(target_exists=True, has_delta=True, delta_status="failed", reason="previous worker failure")
        self.assertEqual(self.cli("deltas", SOFTWARE)["items"][0]["status"], "failed")
        result = self.cli("build-delta", SOFTWARE, "--from-version", "1.0.0", "--to-version", "2.0.0")
        self.assertEqual(result["status"], "pending")
        self.assertEqual(self.state["calls"][("POST", DELTAS)], 1)

    def test_skipped_and_failed_states_do_not_claim_delta_success(self):
        for status in ("skipped", "failed", "building"):
            with self.subTest(status=status):
                self.state.update(target_exists=True, has_delta=True, delta_status=status, reason="not ready")
                result = self.publish()
                self.assertEqual(result["outcome"], "already_published")
                self.assertEqual(result["delta"]["status"], status)
                self.assertEqual(result["delta"]["reason"], "not ready")
                self.assertIsNone(result["delta"]["items"][0]["patchUrl"])

    def test_older_server_delta_404_preserves_successful_full_publication(self):
        self.state["delta_get_code"] = 404
        result = self.publish()
        self.assertEqual(result["outcome"], "published")
        self.assertEqual(result["delta"]["status"], "unsupported")
        self.assertEqual(self.state["calls"][("POST", RELEASES)], 1)

    def test_explicit_queue_404_is_reported_as_unsupported(self):
        self.state.update(delta_post_code=404, delta_get_code=404)
        result = self.publish("--delta-from", "1.0.0")
        self.assertEqual(result["outcome"], "published")
        self.assertEqual(result["delta"]["status"], "unsupported")
        self.assertEqual(self.state["calls"][("GET", DELTAS)], 1)

    def test_missing_delta_pair_preserves_full_success_without_claiming_unsupported(self):
        self.state["delta_post_code"] = 404
        result = self.publish("--delta-from", "0.9.0")
        self.assertEqual(result["outcome"], "published")
        self.assertEqual(result["delta"]["status"], "query_failed")
        self.assertIn("pair was not found", result["delta"]["reason"])
        self.assertEqual(self.state["calls"][("POST", RELEASES)], 1)
        self.assertEqual(self.state["calls"][("POST", DELTAS)], 1)
        self.assertEqual(self.state["calls"][("GET", DELTAS)], 1)

    def test_standalone_missing_delta_pair_fails_without_claiming_unsupported(self):
        self.state["delta_post_code"] = 404
        result = self.cli("build-delta", SOFTWARE, "--from-version", "0.9.0", "--to-version", "2.0.0", code=1)
        self.assertIn("pair was not found", result)
        self.assertNotIn("unsupported", result)
        self.assertEqual(self.state["calls"][("POST", DELTAS)], 1)
        self.assertEqual(self.state["calls"][("GET", DELTAS)], 1)

    def test_bad_target_delta_is_not_reported_ready_after_full_success(self):
        self.state.update(delta_status="ready", delta_overrides={"toSha256": "a" * 64})
        result = self.publish()
        self.assertEqual(result["outcome"], "published")
        self.assertEqual(result["delta"]["status"], "query_failed")
        self.assertIn("confirmed complete package", result["delta"]["reason"])

    def test_ready_patch_at_sixty_percent_is_rejected(self):
        self.state.update(target_exists=True, has_delta=True, delta_status="ready", delta_overrides={"patchSize": len(PAYLOAD)})
        self.assertIn("Ready delta", self.cli("deltas", SOFTWARE, code=1))

    def test_delta_transport_interruption_recovers_once_without_reposting(self):
        self.state.update(target_exists=True, interrupt_delta=True)
        result = self.cli("build-delta", SOFTWARE, "--from-version", "1.0.0", "--to-version", "2.0.0")
        self.assertTrue(result["requestRecovered"])
        self.assertEqual(result["status"], "pending")
        self.assertEqual(self.state["calls"][("POST", DELTAS)], 1)
        self.assertEqual(self.state["calls"][("GET", DELTAS)], 1)

    def test_unconfirmed_queue_is_not_reposted_or_claimed_success(self):
        self.state.update(target_exists=True, delta_post_code=503, has_delta=False)
        result = self.cli("build-delta", SOFTWARE, "--from-version", "1.0.0", "--to-version", "2.0.0", code=1)
        self.assertIn("could not be confirmed", result)
        self.assertEqual(self.state["calls"][("POST", DELTAS)], 1)
        self.assertEqual(self.state["calls"][("GET", DELTAS)], 1)

    def test_full_upload_recovery_precedes_delta_status_lookup(self):
        self.state["interrupt_package"] = True
        result = self.publish()
        self.assertEqual(result["outcome"], "recovered")
        self.assertEqual(result["delta"]["status"], "pending")
        self.assertEqual(self.state["calls"][("POST", RELEASES)], 1)

    def test_invalid_delta_base_stops_before_upload(self):
        self.assertIn("must be older", self.publish("--delta-from", "2.0.0", code=1))
        self.assertEqual(self.state["calls"][("POST", RELEASES)], 0)

    def test_empty_delta_history_is_explicitly_unavailable(self):
        self.state["auto_delta"] = False
        result = self.publish()
        self.assertEqual(result["delta"]["status"], "not_available")
        self.assertIn("complete package is published", result["delta"]["reason"])

    def test_list_and_link_keep_existing_behavior_without_delta_queries(self):
        self.assertEqual(self.cli("list")["items"][0]["id"], SOFTWARE)
        result = self.cli("link", "--software-id", SOFTWARE, "--version", "3.0.0", "--url", "http://intranet:8080/")
        self.assertEqual(result["release"]["kind"], "link")
        self.assertEqual(self.state["calls"][("GET", DELTAS)], 0)

    def test_website_updates_lan_address_and_verifies_owned_software_metadata(self):
        result = self.cli("website", SOFTWARE, "--url", "http://192.168.1.50:8080")
        self.assertEqual(result["status"], "updated")
        self.assertEqual(result["websiteUrl"], "http://192.168.1.50:8080/")
        self.assertEqual(self.state["website_request"], {"url": "http://192.168.1.50:8080/"})
        self.assertEqual(self.state["calls"][("GET", API)], 2)
        self.assertEqual(self.state["calls"][("PUT", WEBSITE)], 1)
        self.assertEqual(self.cli("list")["items"][0]["websiteUrl"], result["websiteUrl"])
        self.assertEqual(self.state["calls"][("POST", RELEASES)], 0)

    def test_website_normalizes_domain_and_reuses_same_metadata_without_put(self):
        self.state["website_url"] = "http://intranet/app/"
        result = self.cli("website", SOFTWARE, "--url", "http://INTRANET:80/old/../app/")
        self.assertEqual(result["status"], "already_set")
        self.assertEqual(result["websiteUrl"], "http://intranet/app/")
        self.assertEqual(self.state["calls"][("PUT", WEBSITE)], 0)

    def test_website_clear_changes_only_metadata_and_is_idempotent(self):
        self.state.update(target_exists=True, website_url="https://intranet/")
        result = self.cli("website", SOFTWARE, "--clear")
        self.assertEqual(result["status"], "updated")
        self.assertIsNone(result["websiteUrl"])
        self.assertEqual(self.state["website_request"], {"url": None})
        self.assertTrue(self.state["target_exists"])
        self.assertEqual(self.cli("website", SOFTWARE, "--clear")["status"], "already_set")
        self.assertEqual(self.state["calls"][("PUT", WEBSITE)], 1)
        self.assertEqual(self.state["calls"][("POST", RELEASES)], 0)

    def test_website_clear_cannot_be_combined_with_url(self):
        result = self.cli("website", SOFTWARE, "--url", "http://intranet/", "--clear", code=2)
        self.assertIn("not allowed with argument", result)
        self.assertEqual(self.state["calls"][("PUT", WEBSITE)], 0)

    def test_website_interrupted_put_is_recovered_by_one_get_without_repeating_put(self):
        self.state["interrupt_website"] = True
        result = self.cli("website", SOFTWARE, "--url", "http://intranet:8080/")
        self.assertEqual(result["status"], "recovered")
        self.assertEqual(result["websiteUrl"], "http://intranet:8080/")
        self.assertEqual(self.state["calls"][("PUT", WEBSITE)], 1)
        self.assertEqual(self.state["calls"][("GET", API)], 2)

    def test_website_server_error_can_only_recover_if_persisted_value_matches(self):
        self.state.update(website_put_code=503, website_apply_on_error=True)
        self.assertEqual(self.cli("website", SOFTWARE, "--url", "https://intranet/")["status"], "recovered")
        self.assertEqual(self.state["calls"][("PUT", WEBSITE)], 1)

    def test_website_unconfirmed_put_fails_without_false_success(self):
        self.state.update(interrupt_website=True, website_ignore_update=True)
        result = self.cli("website", SOFTWARE, "--url", "http://intranet/", code=1)
        self.assertIn("could not be confirmed", result)
        self.assertEqual(self.state["calls"][("PUT", WEBSITE)], 1)

    def test_website_success_receipt_without_persisted_value_is_not_accepted(self):
        self.state["website_ignore_update"] = True
        result = self.cli("website", SOFTWARE, "--url", "http://intranet/", code=1)
        self.assertIn("could not be confirmed", result)
        self.assertEqual(self.state["calls"][("GET", API)], 2)

    def test_website_missing_metadata_field_is_not_mistaken_for_cleared_state(self):
        self.state.update(omit_website=True, website_put_code=404)
        result = self.cli("website", SOFTWARE, "--clear", code=1)
        self.assertIn("HTTP 404", result)
        self.assertEqual(self.state["calls"][("PUT", WEBSITE)], 1)

    def test_website_failure_after_full_publication_preserves_full_result(self):
        self.state["website_put_code"] = 401
        result = self.publish("--website-url", "http://192.168.1.50:8080/")
        self.assertEqual(result["outcome"], "published")
        self.assertEqual(result["release"]["sha256"], HASH)
        self.assertEqual(result["website"]["status"], "update_failed")
        self.assertIn("HTTP 401", result["website"]["reason"])
        self.assertEqual(result["delta"]["status"], "pending")

    def test_existing_full_package_can_add_website_without_upload_or_new_version(self):
        self.state["target_exists"] = True
        result = self.publish("--website-url", "http://192.168.1.50:8080")
        self.assertEqual(result["outcome"], "already_published")
        self.assertEqual(result["release"]["version"], "2.0.0")
        self.assertEqual(result["website"]["status"], "updated")
        self.assertEqual(self.state["calls"][("POST", RELEASES)], 0)
        self.assertEqual(self.state["calls"][("PUT", WEBSITE)], 1)

    def test_new_full_package_can_publish_and_recover_website_separately(self):
        self.state["interrupt_website"] = True
        result = self.publish("--website-url", "https://intranet/")
        self.assertEqual(result["outcome"], "published")
        self.assertEqual(result["website"]["status"], "recovered")
        self.assertEqual(self.state["calls"][("POST", RELEASES)], 1)
        self.assertEqual(self.state["calls"][("PUT", WEBSITE)], 1)

    def test_website_verification_failure_does_not_erase_confirmed_full_publication(self):
        self.state["website_get_fail_after_put"] = True
        result = self.publish("--website-url", "https://intranet/")
        self.assertEqual(result["outcome"], "published")
        self.assertEqual(result["website"]["status"], "update_failed")
        self.assertIn("HTTP 503", result["website"]["reason"])
        self.assertEqual(self.state["calls"][("PUT", WEBSITE)], 1)

    def test_website_rejects_listening_addresses_without_uploading_or_guessing_a_host(self):
        for url in ("http://0.0.0.0:8080", "http://[::]:8080", "http://[0:0:0:0:0:0:0:0]/"):
            with self.subTest(url=url):
                self.assertIn("listening address", self.cli("website", SOFTWARE, "--url", url, code=1))
        self.assertIn("listening address", self.publish("--website-url", "http://0.0.0.0:8080", code=1))
        self.assertEqual(self.state["calls"][("PUT", WEBSITE)], 0)
        self.assertEqual(self.state["calls"][("POST", RELEASES)], 0)

    def test_existing_link_reuse_preserves_separately_managed_current_website(self):
        self.state.update(website_url="https://new-intranet/", link={"id": "55555555-5555-4555-8555-555555555555", "kind": "link", "version": "3.0.0", "url": "http://intranet/", "downloadUrl": "http://intranet/"})
        result = self.cli("link", "--software-id", SOFTWARE, "--version", "3.0.0", "--url", "http://intranet/")
        self.assertEqual(result["outcome"], "already_published")
        self.assertEqual(self.state["website_url"], "https://new-intranet/")
        self.assertEqual(self.state["calls"][("PUT", WEBSITE)], 0)
        self.assertEqual(self.state["calls"][("POST", f"{API}/{SOFTWARE}/links")], 0)

    def test_skill_check_update_uses_1_2_1_metadata_and_preserves_connection(self):
        original = self.connection.read_bytes()
        result = self.cli("check-update")
        self.assertEqual(result["localVersion"], "1.2.1")
        self.assertEqual(result["status"], "up_to_date")
        self.assertFalse(self.state["manifest_authenticated"])
        self.assertEqual(self.connection.read_bytes(), original)


if __name__ == "__main__":
    unittest.main(verbosity=2)
