# DiyarDesk Threat Model

This document defines DiyarDesk's trust boundaries, local attack surfaces, implemented mitigations, and residual risks across Windows, Linux, macOS, and Android Tablet hosts.

---

## 1. Architecture & Offline Scope

DiyarDesk operates **100% locally** with zero cloud accounts, zero telemetry, zero store/licensing endpoints, and zero auto-updater calls:

```text
  Built-in Themes (Trusted)         Untrusted / Community Theme (.zip / .html / .glsl)
            │                                            │
            ▼                                            ▼
  Native Rust + OpenGL 3.3 Core              Isolated WebView2 / WebKit Sandbox
  (AppState owned by render thread)          (<theme-id>.custom.local, strict CSP)
            │                                            │
            └───────────────► Capability Gate ◄────────┘
                              (ThemeCapabilities)
                                     │
                                     ▼
                           OS Host (Windows / Linux / Android)
                           ├── Named Pipe IPC (Current-User SID ACL, 64 KB cap)
                           └── LAN Sync v3 (Active LAN bind, 128-bit secret + HMAC-SHA256)
```

---

## 2. Trust Boundaries

| Trust Level | Principals & Assets | Allowed Capabilities |
| --- | --- | --- |
| **Trusted** | DiyarDesk host binary, `diyardesk_gl.dll`, current OS user, built-in themes (`app.local` / compiled Rust GL themes) | Full wallpaper rendering, settings persistence, media/icon/window bridges (scoped per theme, e.g., `moveIcons` limited to `solar-system` on primary/span screens) |
| **Semi-Trusted** | User-imported community themes (`.zip`, `.deskland`, `.html`, `.glsl`, media), LAN-paired Android companion devices on RFC1918 Wi-Fi | Sandboxed rendering in dedicated origin; LAN Sync v3 authenticated theme/settings handoff after 128-bit secret challenge-response |
| **Untrusted** | Unverified theme archives from the web, other local OS user accounts / lower-privilege processes, unauthenticated or hostile LAN peers | Blocked at archive validation, WebView origin/CSP boundary, Named Pipe SID ACL, and LAN Sync v3 HMAC verification |

---

## 3. Attack Surfaces & Mitigations

### Surface A — Custom Theme → WebView2 → Host Bridge → OS APIs
- **Risk:** A malicious imported HTML/JS theme attempts to access another custom theme's storage, exfiltrate data over the network, or invoke privileged host bridges (`mediaCmd`, `moveIcons`, `textFocus`, `uiRects`).
- **Controls:**
  1. **Per-Theme Origin Isolation (`host/WallpaperForm.cs`, `host/WebViewSupport.cs`):** Each imported theme is mapped exclusively to `https://<theme-id>.custom.local` pointing only to its own theme directory via `PrepareWallpaperNavigationUrl`. Root `custom.local` is not mounted in the wallpaper WebView2, preventing cross-theme localStorage/DOM access.
  2. **External Network & Host Object Containment (`WebViewSecurity.Harden`):** `AreHostObjectsAllowed = false`, `AreDefaultScriptDialogsEnabled = false`, `WebResourceRequested` + `NavigationStarting` + `FrameNavigationStarting` + `NewWindowRequested` block non-local origins; injected CSP enforces `object-src 'none'`, `form-action 'none'`, and `'self'`-scoped origins.
  3. **Capability-Gated Host Bridge (`ThemeCapabilities` in `host/WallpaperForm.cs`):** `OnWallJsonMessage` checks `ThemeCapabilities` against verified `a.Source` origins (and custom GL theme status). Custom themes receive `ThemeCapabilities.ForCustom()`, blocking `uiRect`/`uiRects`, `setAudioPlay`, `saveVirtualIcons`, `saveVirtualBarCollapsed`, `textFocus`, `mediaSubscribe`, `mediaCmd`, and `moveIcons` with `[THEME]` audit logging.

### Surface B — Custom Theme Archive Importer (`.zip` / `.deskland`)
- **Risk:** Path traversal (Zip Slip), symlink escape, decompression bombs, or executable payloads inside imported archives.
- **Controls (`host/Themes.cs`, `linux/deskland_linux/importer.py`, `android/.../CustomThemeImporter.kt`):**
  - Rejects `..` segments, absolute paths, drive prefixes, and symbolic links/reparse points.
  - Enforces a strict extension allowlist (web/shader/media/font/asset files only — executables/scripts like `.exe`, `.bat`, `.ps1`, `.sh`, `.dll` are rejected).
  - Caps archive size at **150 MB** (`MaxArchiveBytes`) and **2,000 files** (`MaxArchiveFiles`) with byte-counted extraction.

### Surface C — Local Named Pipe IPC (`DiyarDesk_IPC`)
- **Risk:** Another local user account or sandboxed process sends oversized payloads or unauthorized `--ctl` commands to `DiyarDesk.exe`.
- **Controls (`host/IpcControl.cs`):**
  - Explicit **fail-closed** `PipeSecurity` ACL granting `PipeAccessRights.FullControl` solely to the current Windows user SID (`WindowsIdentity.GetCurrent().User`); if the SID/ACL cannot be constructed, the IPC server refuses to start.
  - Bounded overlapped read with a **5-second per-client timeout** and **4 concurrent client slots** prevents slow-client local DoS, while capping incoming requests at **64 KB** (`MaxRequestBytes`) and both server and client responses at **256 KB** (`MaxResponseBytes`).

### Surface D — Cloud-Free LAN Sync (Protocol v3)
- **Risk:** Unauthorized LAN peers brute-forcing pairing secrets offline/online, sniffing credentials in URLs/headers, replaying captured requests, or exploiting malformed HTTP framing.
- **Controls (`host/LanSync.cs`, `linux/deskland_linux/lan_sync.py`, `android/.../LanSyncClient.kt`):**
  - **Opt-in & Short-Lived:** Disabled by default; `10 min` (`600s`) TTL; per-IP `410 Gone` lockout after **5** failed authentication or signature attempts (with a **50**-attempt global ceiling so one hostile peer cannot DoS another LAN device).
  - **Scoped Interface Bind:** Binds to the detected active LAN IP (`DetectLanIp()`) with loopback fallback rather than `0.0.0.0` / `IPAddress.Any`.
  - **High-Entropy Challenge-Response + HMAC-SHA256 (v3):** Uses a **128-bit random pairing secret** (32 hex chars, eliminating offline brute-force of captured handshakes; weak 4/6-digit PINs are rejected) and never transmits the secret on the wire. Clients request a single-use 32-hex server nonce (`GET /pair/challenge`, 60s TTL), submit `HMAC-SHA256("diyardesk-lan-v3:" + secret, nonce + ":" + clientNonce)` to `POST /pair/auth`, and both peers locally derive a 32-byte `sessionKey`.
  - **Per-Request Signature & Replay Protection:** `/pair/info`, `/pair/theme/<id>.deskland`, and `/pair/handoff` require `X-Diyar-Session`, `X-Diyar-Ts` (±120s clock skew window), unique `X-Diyar-ReqNonce` (stored in a timestamped, expiry-pruned replay cache without bulk clearing), and `X-Diyar-Sig = HMAC-SHA256(sessionKey, METHOD\nPATH\nTS\nREQ_NONCE\nSHA256(BODY))`. Unexpected query strings (`?`) are rejected with `400 Bad Request`, and legacy `X-Diyar-Pin` headers are rejected with `403`.
  - **Bounded HTTP Parser (`host/LanSync.cs`):** Byte-level `BufferedStream` reader enforces `4 KB` max line length, max `32` headers / `16 KB` total headers, rejects `Transfer-Encoding`, and enforces `4 KB` (`/pair/auth`) and `256 KB` (`/pair/handoff`) body limits.
  - **Android Client Guardrails (`LanSyncClient.kt`):** Restricts connections strictly to RFC1918 private IPv4 ranges (`10/8`, `172.16/12`, `192.168/16`, `127.0.0.1`).

### Surface E — Native Render Thread & Diagnostics
- **Render-Thread State Ownership (`native/diyardesk-gl/src/lib.rs`):** `AppState` is owned exclusively by the render thread behind a bounded `SyncSender<EngineCommand>` (`512` capacity) and bounded outbox (`128` capacity), preventing cross-thread state mutex stalls.
- **Privacy-Safe Sharing (`prototype/share.js`):** Snapshot/video sharing replaces real desktop icons with synthetic sample placeholders so filenames and desktop contents are never leaked.

---

## 4. Residual Risks & Non-Goals

1. **Trusted Custom HTML/JS:** While host bridges, external networking, and cross-theme origins are blocked, imported HTML/JS themes still execute JavaScript inside Chromium WebView2's renderer process. Users should only import third-party themes from trusted authors.
2. **LAN Transport Confidentiality:** LAN Sync v3 provides 128-bit pairing secret protection (resistant to offline brute-force), request integrity, and replay protection over private Wi-Fi, but uses cleartext HTTP (not TLS) on the local RFC1918 LAN. Do not enable LAN pairing on untrusted public Wi-Fi networks.
3. **Unsigned Windows Binaries:** Public CI Windows installers/binaries do not currently carry a paid Authenticode certificate; always verify the published `.sha256` checksums.
