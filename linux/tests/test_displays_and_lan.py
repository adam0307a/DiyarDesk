from __future__ import annotations

import hashlib
import hmac
import io
import json
import secrets
import time
import urllib.error
import urllib.request
import zipfile
from pathlib import Path

from deskland_linux.config import SettingsStore
from deskland_linux.importer import import_theme_file
from deskland_linux.lan_sync import MAX_FAILED_ATTEMPTS, LanPairingServer


def _handshake_v3(base: str, secret: str) -> tuple[str, bytes]:
    with urllib.request.urlopen(f"{base}/pair/challenge") as resp:
        chal = json.loads(resp.read().decode("utf-8"))
    assert chal["v"] == 3
    nonce = chal["nonce"]
    client_nonce = secrets.token_hex(16)
    secret_key = f"diyardesk-lan-v3:{secret}".encode("utf-8")
    proof = hmac.new(secret_key, f"{nonce}:{client_nonce}".encode("utf-8"), hashlib.sha256).hexdigest()
    auth_body = json.dumps({"nonce": nonce, "clientNonce": client_nonce, "proof": proof}).encode("utf-8")
    req = urllib.request.Request(
        f"{base}/pair/auth",
        data=auth_body,
        method="POST",
        headers={"Content-Type": "application/json"},
    )
    with urllib.request.urlopen(req) as resp:
        auth_resp = json.loads(resp.read().decode("utf-8"))
    assert auth_resp["v"] == 3
    session_key = hmac.new(secret_key, f"session:{nonce}:{client_nonce}".encode("utf-8"), hashlib.sha256).digest()
    return auth_resp["sessionId"], session_key


def _signed_headers(
    method: str, path: str, session_id: str, session_key: bytes, body: bytes = b"", req_nonce: str | None = None
) -> dict[str, str]:
    ts = str(int(time.time()))
    rn = req_nonce or secrets.token_hex(16)
    body_hash = hashlib.sha256(body).hexdigest()
    canonical = f"{method}\n{path}\n{ts}\n{rn}\n{body_hash}".encode("utf-8")
    sig = hmac.new(session_key, canonical, hashlib.sha256).hexdigest()
    return {
        "X-Diyar-Session": session_id,
        "X-Diyar-Ts": ts,
        "X-Diyar-ReqNonce": rn,
        "X-Diyar-Sig": sig,
    }


def test_settings_display_mode_roundtrip(tmp_path: Path) -> None:
    store = SettingsStore(tmp_path)
    store.load()
    assert store.display_mode == "primary"

    store.display_mode = "all"
    store.save()
    reloaded = SettingsStore(tmp_path)
    reloaded.load()
    assert reloaded.display_mode == "all"

    reloaded.display_mode = "independent"
    reloaded.save()
    reloaded = SettingsStore(tmp_path)
    reloaded.load()
    assert reloaded.display_mode == "independent"


def test_lan_pairing_server_auth_transfer_and_lockout(tmp_path: Path) -> None:
    custom_dir = tmp_path / "custom"
    src_html = tmp_path / "aurora-custom.html"
    src_html.write_text("<!doctype html><html><title>LAN Test</title><body>hi</body></html>", encoding="utf-8")
    imported = import_theme_file(src_html, custom_dir=custom_dir)

    srv = LanPairingServer(
        custom_dir=custom_dir,
        state_provider=lambda: {"theme": imported["id"], "params": {"speed": 1.25}},
        bind_host="127.0.0.1",
    )
    info = srv.start()
    try:
        assert info["active"] is True
        assert info["protocol"] == 3
        assert len(info["secret"]) == 32 and int(info["secret"], 16) >= 0
        assert f"&secret={info['secret']}" in info["uri"]
        base = f"http://127.0.0.1:{info['port']}"

        # 0. Unexpected query strings return 400; legacy X-Diyar-Pin header returns 403
        for qs_url in (
            f"{base}/pair/info?pin={info['secret']}",
            f"{base}/pair/challenge?foo=bar",
        ):
            try:
                urllib.request.urlopen(urllib.request.Request(qs_url))
            except urllib.error.HTTPError as err:
                assert err.code == 400
            else:
                raise AssertionError("Expected 400 for unexpected query string")

        try:
            urllib.request.urlopen(
                urllib.request.Request(f"{base}/pair/info", headers={"X-Diyar-Pin": info["secret"]})
            )
        except urllib.error.HTTPError as err:
            assert err.code == 403
        else:
            raise AssertionError("Expected 403 for legacy plaintext PIN header")

        # 1. Challenge-response v3 handshake + signed /pair/info
        session_id, session_key = _handshake_v3(base, info["secret"])
        replay_nonce = secrets.token_hex(16)
        req = urllib.request.Request(
            f"{base}/pair/info",
            headers=_signed_headers("GET", "/pair/info", session_id, session_key, req_nonce=replay_nonce),
        )
        with urllib.request.urlopen(req) as resp:
            payload = json.loads(resp.read().decode("utf-8"))
        assert payload["activeTheme"] == imported["id"]
        assert payload["params"]["speed"] == 1.25
        assert payload["customThemes"][0]["id"] == imported["id"]

        # 1b. Reusing the exact same X-Diyar-ReqNonce is blocked (replay protection)
        replay_req = urllib.request.Request(
            f"{base}/pair/info",
            headers=_signed_headers("GET", "/pair/info", session_id, session_key, req_nonce=replay_nonce),
        )
        try:
            urllib.request.urlopen(replay_req)
        except urllib.error.HTTPError as err:
            assert err.code == 403
        else:
            raise AssertionError("Expected 403 for replayed X-Diyar-ReqNonce")

        # 1c. Expired nonces are pruned without wiping still-valid nonces
        now_unix = int(time.time())
        expired_nonce = "a" * 32
        valid_nonce = "b" * 32
        with srv._lock:
            srv._sessions[session_id]["seen_nonces"][expired_nonce] = now_unix - 1
            srv._sessions[session_id]["seen_nonces"][valid_nonce] = now_unix + 60
        prune_req = urllib.request.Request(
            f"{base}/pair/info",
            headers=_signed_headers("GET", "/pair/info", session_id, session_key),
        )
        with urllib.request.urlopen(prune_req) as resp:
            assert resp.status == 200
        with srv._lock:
            seen_after = srv._sessions[session_id]["seen_nonces"]
            assert expired_nonce not in seen_after
            assert valid_nonce in seen_after

        # 2. Signed request downloads .deskland archive of custom theme
        dl_path = f"/pair/theme/{imported['id']}.deskland"
        dl_req = urllib.request.Request(
            f"{base}{dl_path}",
            headers=_signed_headers("GET", dl_path, session_id, session_key),
        )
        with urllib.request.urlopen(dl_req) as resp:
            raw_zip = resp.read()
        with zipfile.ZipFile(io.BytesIO(raw_zip), "r") as zf:
            assert "index.html" in zf.namelist()

        # 3. Wrong secrets trigger 403 and lock out only the offending IP (410), not other LAN peers
        with srv._lock:
            already_failed = srv._failed_attempts_by_ip.get("127.0.0.1", 0)
        remaining_to_lockout = MAX_FAILED_ATTEMPTS - already_failed
        for _ in range(remaining_to_lockout):
            try:
                _handshake_v3(base, "0" * 32)
            except urllib.error.HTTPError as err:
                assert err.code == 403
            else:
                raise AssertionError("Expected 403 for invalid pairing proof")

        try:
            urllib.request.urlopen(f"{base}/pair/challenge")
        except urllib.error.HTTPError as err:
            assert err.code == 410
        else:
            raise AssertionError("Expected 410 lockout for offending IP after too many failed attempts")

        assert srv.active is True
        other_code, other_nonce = srv._issue_challenge("10.0.0.99")
        assert other_code == 200 and other_nonce is not None
    finally:
        srv.stop()
