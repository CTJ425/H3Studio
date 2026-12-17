# H3 Studio Embedded Web UI Technical Specification (Phase 3)

- **Status**: **EGM-Reviewed & Locked** (Implementation Deferred until Desktop Phase 2 Complete)
- **Date**: 2026-12-07
- **Reviewed By**: `egm-design` (Security & Architecture), `egm-implementation-readiness` (Codebase Contract & Release Readiness)
- **Target Host**: Single Windows 11 Workstation (`i9-13900K`, `64 GB DDR5`, `Intel Arc B580 12 GB VRAM`)
- **Access Topology**: LAN Wi-Fi + Tailscale / WireGuard VPN (NO public internet port exposure)
- **Primary Clients**: Mobile browsers (iOS Safari, Android Chrome) + Desktop browsers (Chrome/Edge/Safari)

---

## 1. Goals & Non-Goals

### Goals
1. **Single-Process GPU Arbitration (R-24 Invariant)**: Embed an optional Axum HTTP + WebSocket server directly inside the existing `h3-studio` Tauri process so Desktop UI and Web UI share the **exact same `Arc<AppState>`** (`JobManager`, `ComfySidecarManager`, `llm_lock`, `storyboard_lock`, `Store`). Zero second backend process; zero dual-GPU contention on the 12 GB Arc B580.
2. **~98% Frontend Code Reuse**: Reuse the existing Svelte 5 SPA (`ui/dist`) and `ts-rs` bindings (`ui/src/lib/bindings/*`) by introducing a clean dual-transport switch inside `ui/src/lib/api/index.ts` (`TauriTransport` vs `HttpWsTransport`).
3. **Full Director Control + Strict Security Boundary**:
   - Web users can monitor live progress, preview Animatic slates, play/download shot & master MP4s, edit storyboards/prompts, toggle `🔒 locked`, upload reference images for I2V (`POST /api/upload`), and start/stop LLM or render jobs.
   - Host filesystem/executable settings and `web_*` server settings are **strictly immutable over Web** (`403 Forbidden`) to prevent remote command execution (RCE).
4. **Mobile-Grade Video Streaming & RWD**: Support HTTP `206 Partial Content` (Range requests) + `movflags=+faststart` on PyAV MP4 exports for instant iOS Safari / Android seeking, plus responsive layout for phones (`< 768px`) without rewriting components.
5. **Multi-Device Concurrency Safety**: Prevent lost updates between PC rendering and mobile editing via unified `storyboard_io_lock`, monotonic `revision: u64` optimistic locking, server-owned field protection, and synchronous `try_lock` before returning `202 Accepted`.

### Explicit Non-Goals (YAGNI)
- No standalone headless `h3-server` crate or Windows Service in Phase 3 (can be added later via a `--headless` CLI flag on the same binary if ever needed).
- No multi-user accounts, OAuth, or external database (single-workstation static PIN authentication only).
- No built-in public tunnel (ngrok/FRP); remote access relies on Tailscale/WireGuard.
- No WebRTC / HLS / DASH transcoding; direct HTTP Range streaming of normalized MP4 + chapter MP4s is sufficient.
- No remote host directory picker (`pickDirectory`); model selection uses existing `scan_models` dropdowns.

---

## 2. System Architecture & Decoupling Contracts

```mermaid
flowchart LR
    Phone["Phone / Tablet / Laptop Browser\n(LAN or Tailscale VPN)"]
    Desktop["H3 Studio Desktop Window\n(Tauri WebView2)"]

    subgraph Host["Single Process: h3-studio.exe (Windows 11 + Arc B580)"]
        IPC["Tauri IPC Commands"]
        Axum["Embedded Axum Server\n(127.0.0.1 or 0.0.0.0:7830)\nPIN Cookie + CSRF + Origin/Host Check"]
        Assets["Static SPA Resolver\nRelease: AppHandle::asset_resolver()\nDev: ../ui/dist fallback"]
        Bus["Dual EventHub\nTauri emit() + broadcast::Sender<WsEvent>"]
        State["Singleton Arc<AppState>\nJobManager | ComfySidecarManager\nllm_lock | storyboard_lock | storyboard_io_lock | Store"]
        GPU["Local AI Engines\nGemma-4 GPU (Vulkan1)\nComfyUI Plan B (OmniXPU)\nPyAV Media Pipeline"]
    end

    Desktop <--> IPC
    Phone <-->|"HTTP(S) + WS\n(HttpOnly Cookie)"| Axum
    Axum --> Assets
    IPC --> State
    Axum --> State
    State --> Bus
    Bus --> Desktop
    Bus --> Axum
    State --> GPU
```

### 2.1 `AppState` Decoupling & Core Command Reuse
- Wrap `AppState.settings` in `Arc<RwLock<EngineSettings>>` (or manage `Arc<AppState>` directly in both `app.manage(Arc::clone(&state))` and Axum `Router::with_state(...)`).
- Refactor `src-tauri/src/commands.rs` and `src-tauri/src/storyboard_commands.rs` into shared core async functions taking `(&AppState, &EventHub, ...)` so both `#[tauri::command]` wrappers and `web_server.rs`'s `/api/invoke` dispatcher execute identical business logic with zero duplication.
- Add to `AppState`:
  - `pub ws_tx: tokio::sync::broadcast::Sender<WsEvent>` (capacity `256`)
  - `pub storyboard_io_lock: Arc<Mutex<()>>` (serializes ALL storyboard JSON reads/writes)
  - `pub active_storyboard_op: Arc<RwLock<Option<ActiveStoryboardOp>>>` (for `/api/runtime/active` reconnect recovery)
  - `pub web_sessions: Arc<RwLock<SessionStore>>` (in-memory LRU map capped at 32 sessions with server-side `expires_at`)
  - `pub web_server_handle: Arc<Mutex<Option<WebServerHandle>>>` (`CancellationToken` + `JoinHandle` for hot restart on Desktop settings change)

### 2.2 Static SPA Serving in Release `.exe` (Zero Missing `ui/dist` 404s)
- **Production / Release (`--features custom-protocol`)**: Serve static frontend assets directly via Tauri's built-in `app_handle.asset_resolver().get(path)` (zero duplicate bundling; reuses `frontendDist` compiled into `h3-studio.exe`).
- **Development (`tauri dev`)**: Fallback to local `../ui/dist` directory if `asset_resolver()` has no bundled assets (returning `503` instructing `npm run build` if missing).
- **Routing Rule**: Static SPA assets (`/`, `/index.html`, `/assets/*`, favicon) are served without authentication so the browser can render the PIN login overlay after calling `GET /api/auth/status`. SPA `index.html` fallback MUST **never** match `/api/*` — any unmatched `/api/*` route MUST return JSON `404 CommandError`.

### 2.3 Unified Store Write Lock, Optimistic Locking (`revision`) & Server-Owned Field Protection
- Add `#[serde(default)] pub revision: u64` to `StoryboardProject` (`crates/h3-core/src/storyboard.rs`).
- **Unified `storyboard_io_lock`**: Every storyboard write (`storyboard_save`, `storyboard_generate_blueprint`, `storyboard_expand_scenes`, `storyboard_generate_prompts`, `render_single_shot_inner`, `export_scene_inner`, `export_master_inner`) MUST acquire `state.storyboard_io_lock` for its `read → validate/patch → revision += 1 → atomic_write` critical section.
- **New Project Creation**: If `project.id` is empty or does not exist on disk yet, initialize `revision = 1` and save without conflict check.
- **Conflict Detection**: On existing project update via `storyboard_save`, if `incoming.revision != stored.revision`, return `409 Conflict` (`CommandError { code: "revision_conflict", ... }`).
- **Server-Owned Field Protection**: `storyboard_save` MUST preserve server-owned fields from `stored` (`shot.video_path`, `shot.last_frame_path`, `shot.rendered_tier`, `shot.job_id`, `scene.exported_video_path`, `project.exported_video_path`) — ignoring any client-supplied tampering of these paths.
- **Scoped Render Patching**: Inside long-running tasks (`render_single_shot_inner`, `generate_prompts`, `expand_scenes`), release `storyboard_io_lock` during GPU inference; upon completion, re-acquire `storyboard_io_lock`, reload the latest `StoryboardProject` from disk, patch ONLY the affected shot/scene fields, increment `revision`, and save atomically.
- **Windows Atomic Replace Resilience**: Replace raw `std::fs::rename` in `Store::atomic_write_bytes` with `tempfile::NamedTempFile::persist` (Win32 `MoveFileExW` / `ReplaceFileW`) plus a short retry (3 attempts, 50ms backoff) on `ERROR_SHARING_VIOLATION` (Windows Defender transient locks).

### 2.4 Async `202 Accepted` Dispatch for Long-Running Operations (8 Commands)
The following **8 long-running commands** MUST NOT block an HTTP request:
1. `storyboard_generate_blueprint`
2. `storyboard_expand_scenes`
3. `storyboard_generate_outline`
4. `storyboard_generate_prompts`
5. `storyboard_render_shot`
6. `storyboard_render_batch`
7. `storyboard_export_scene_mp4`
8. `storyboard_export_mp4`

- **Race-Free Dispatch**: Before returning `202 Accepted`, the handler synchronously checks/acquires the mutual-exclusion state (`try_lock` / `active_storyboard_op`). If another exclusive operation is already running, return `409 Conflict` (`storyboard_busy` / `gpu_busy`) immediately — preventing double-tap duplicate spawns.
- **Response Schema**: `202 Accepted` returns `{ "accepted": true, "operation": "<cmd>", "projectId": "<id>" }`.
- **Frontend Contract**: Long-running storyboard API wrappers in `ui/src/lib/api/index.ts` return `Promise<StoryboardProject | null>`. When receiving `202 Accepted` (returns `null`), `storyboardStore` does NOT overwrite `active` with the `202` body; live updates arrive via `storyboard://updated` and `storyboard://progress` WebSocket events.
- **Event Bus Mode**: Phase 3A standardizes on broadcasting `storyboard://updated` + `storyboard://progress` (and `job://*`). On WebSocket `RecvError::Lagged`, the server pushes `{ "event": "system://resync_required", "payload": {} }` so the client automatically refetches `GET /api/runtime/active` and `storyboardList()`.

### 2.5 PyAV Faststart & Mobile Video Compatibility
- In `crates/h3-runner/src/media.rs` (`concat_videos_to_mp4`), pass `options={"movflags": "+faststart"}` while keeping `format="mp4"` and atomic `tmp_out`:
  ```python
  out = av.open(tmp_out, mode="w", format="mp4", options={"movflags": "+faststart"})
  ```
- `/api/media/...` serves files with `tower_http::services::ServeFile` (automatic `206 Partial Content`, `Accept-Ranges: bytes`, `ETag`, `HEAD`), accurate MIME (`video/mp4`, `video/webm`, `video/x-matroska`), `Cache-Control: private, no-cache`, and cache-busting query `?v={revision}` so re-rendered shots never serve stale Safari cache.
- **iOS Safari Single-Shot `.webm`/`.mkv` Fallback**: Exported Scene/Master H.264 `.mp4` files play natively on iOS Safari. For individual unexported `.webm`/`.mkv` shots, if `video.canPlayType(mime) === ""`, the Web UI gracefully displays the `last_frame` thumbnail + a Download button (Phase 3B may optionally add fast MP4 remux).

---

## 3. Settings, Authentication & Security Specification

### 3.1 `EngineSettings` Additions (`crates/h3-core/src/spec.rs`)
All new fields use `#[serde(default)]`:
- `web_enabled: bool` (default: `false`)
- `web_bind_lan: bool` (default: `false` → `127.0.0.1`; `true` → `0.0.0.0`)
- `web_port: u16` (default: `7830`)
- `#[serde(skip_serializing)]` on Web DTO (or masked to `None` in Web `get_settings`): `web_pin_hash: Option<String>` (salted **Argon2id** hash; Desktop-only command `set_web_pin(pin: Option<String>)` computes hash and invalidates all active sessions). Expose boolean `web_pin_configured: bool` to UI.
- **Safety Guard**: If `web_bind_lan == true` and `web_pin_hash` is `None`, the server refuses to bind `0.0.0.0` and reports an actionable error in `get_web_server_status()`.

### 3.2 Server Lifecycle, Windows Firewall & IP Discovery
- `save_settings` on Desktop gracefully stops (via `CancellationToken`) and restarts the embedded Axum server whenever `web_enabled` / `web_bind_lan` / `web_port` changes, capturing `AddrInUse` or bind errors in `last_error`.
- New Desktop-only command `get_web_server_status() -> WebServerStatus { running: bool, bind_addr: Option<String>, urls: Vec<String>, last_error: Option<String> }`:
  - Enumerates host IPv4 addresses, filtering out Windows virtual adapters (`vEthernet`, WSL2, Hyper-V, Docker) and tagging `LAN` (`192.168.x.x` / `10.x.x.x`) vs `Tailscale` (`100.64.0.0/10`).
  - Desktop Settings card includes a brief Windows Firewall hint (allow Private network on port `7830` if phone cannot connect over Wi-Fi).

### 3.3 Authentication, CSRF, DNS Rebinding & Session Hardening
- **PIN Login (`POST /api/auth/login`)**:
  - Verifies Argon2id hash; rate-limited to **5 failed attempts per source IP per 5 minutes** + **20 global failures per 5 minutes**.
  - On success, generates a fresh 256-bit CSPRNG token (preventing session fixation; invalidates any prior cookie), stores `{ token, expires_at: now + 7d }` in bounded LRU map (max `32` sessions), and sets `Set-Cookie: h3_session=<hex>; HttpOnly; SameSite=Strict; Path=/; Max-Age=604800`.
  - **Dynamic `Secure` Flag & Proxy Trust**: Only when peer `SocketAddr` is loopback (`127.0.0.1`/`::1`, e.g., Tailscale Serve reverse proxy) trust `X-Forwarded-Proto: https` (appending `; Secure` to cookie) and `X-Forwarded-For` for rate-limiting. Over plain LAN/Tailscale HTTP, omit `; Secure` so mobile browsers accept the cookie.
- **CSRF & DNS Rebinding Protection**:
  - Every `/api/*` request validates the `Host` header against an allowlist (`localhost`, `127.0.0.1`, host LAN/Tailscale IPs, `*.ts.net`).
  - Every mutating `POST` (`/api/invoke`, `/api/upload`, `/api/auth/logout`) and `GET /api/ws` validates `Origin` matches `Host` (or `Sec-Fetch-Site: same-origin`), and mutating `POST` requires custom header `X-H3-Requested-With: 1`. `/api/invoke` and `/api/auth/login` require `Content-Type: application/json`.
  - WebSocket authenticates strictly via `h3_session` cookie (NEVER URL query string).

### 3.4 Explicit Web RPC Allowlist & Path Validation (Fail-Closed)
- `POST /api/invoke` uses an **explicit allowlist** of permitted commands (never a blacklist). Desktop-only commands (`reveal_in_explorer`, `open_in_default_player`, `set_web_pin`, `get_web_server_status`) are NOT in the allowlist and return `403 Forbidden`.
- **`save_settings` on Web**: Only allows updating safe runtime fields (`comfy_profile`, `llm_use_gpu`, `ram_budget_mib`, `vram_budget_mib`, `gpu_index`). Any attempt to modify host paths (`exe_path`, `model_dir`, `lora_dir`, `comfy_opt_root`, `comfy_model_dir`, `comfy_api_url`, `llm_exe_path`, `llm_model_path`, `output_dir`, `weight_tmpdir`) or `web_*` fields returns `403 Forbidden`.
- **`probe_comfy_backend` on Web**: Ignores/rejects custom `apiUrl` arguments (always probes `settings.comfy_api_url` to prevent SSRF).
- **Input Path Whitelisting on Web** (enforced in `enqueue_job`, `validate_job`, `preview_command`, `estimate_memory`, `storyboard_save`):
  - `keyframes`, `last_image`, `reference_audio`, `anchor_image_path` MUST canonicalize with `Path::starts_with` inside `<app_data_dir>/uploads/` or `<app_data_dir>/storyboards/`.
  - `model_dir_override` and `loras[].path` MUST canonicalize inside `settings.model_dir`, `settings.lora_dir`, or `settings.comfy_model_dir`.

### 3.5 Opaque Media Endpoints & Upload Quotas
All media routes resolve paths strictly via `Store` + `std::fs::canonicalize()` + `Path::starts_with(allowed_root)` + extension check:
- `GET /api/media/job/{job_id}/output`
- `GET /api/media/storyboard/{project_id}/shot/{shot_id}/video`
- `GET /api/media/storyboard/{project_id}/shot/{shot_id}/frame` (optional `?thumb=1` cached under `<app_data_dir>/cache/thumbs/` via `spawn_blocking` + `Semaphore(4)`)
- `GET /api/media/storyboard/{project_id}/scene/{scene_id}/export`
- `GET /api/media/storyboard/{project_id}/export` (`?download=1` adds `Content-Disposition: attachment`)
- `GET /api/media/upload/{upload_id}` (regex `^[0-9a-f-]{36}\.(png|jpg|webp)$`, returns `X-Content-Type-Options: nosniff` + `Content-Security-Policy: sandbox`)

**Upload (`POST /api/upload`)**:
- `multipart/form-data`, max `15 MiB`, magic-byte validated (PNG `\x89PNG`, JPEG `\xFF\xD8\xFF`, WebP `RIFF....WEBP`).
- Saved as `<app_data_dir>/uploads/<uuid>.<ext>`.
- **Disk Quota & GC**: Hard `500 MiB` cap on `uploads/`; startup + periodic GC removes unreferenced uploads older than 7 days.

---

## 4. API & Frontend Transport Contracts

### 4.1 HTTP Endpoints & Error Mapping
- All `/api/invoke` argument structs use `#[serde(rename_all = "camelCase")]` to match Tauri v2 IPC argument names (`apiUrl`, `deleteOutput`, `projectId`, `sceneId`, `shotId`, `rewriteHint`, `onlyIncomplete`).
- Failed `/api/invoke` responses always return JSON `CommandError { code, message }` with HTTP status mapping:
  - `401`: `unauthorized`
  - `403`: `forbidden`
  - `404`: `not_found`
  - `409`: `revision_conflict`, `storyboard_busy`, `gpu_busy`, `job_running`
  - `400`: validation/input errors
  - `500`: `store_error` / internal errors
- `GET /api/runtime/active` returns `RuntimeActiveSnapshot` (`ts-rs` exported):
  ```rust
  pub struct RuntimeActiveSnapshot {
      pub active_job: Option<JobSummary>,
      pub active_job_progress: Option<JobProgressPayload>,
      pub active_storyboard: Option<ActiveStoryboardOp>,
  }
  pub struct ActiveStoryboardOp {
      pub project_id: String,
      pub operation: String,
      pub progress: StoryboardProgressPayload,
  }
  ```

### 4.2 Frontend Dual-Transport Adapter (`ui/src/lib/api/index.ts`)
- `isTauriEnv()`: `typeof window !== 'undefined' && '__TAURI_INTERNALS__' in window`.
- `pickFile` / `pickDirectory`: return `null` when `!isTauriEnv()` (UI uses `<input type="file">` + `POST /api/upload` when `capabilities.useHttpImageUpload` is true).
- Semantic Media URL Helpers (replacing raw-path `toAssetUrl`):
  - `jobVideoUrl(jobId, localPath)`
  - `shotVideoUrl(projectId, shotId, localPath, revision)`
  - `shotFrameUrl(projectId, shotId, localPath, revision, thumb?)`
  - `sceneExportUrl(projectId, sceneId, localPath, revision)`
  - `masterExportUrl(projectId, localPath, revision, download?)`
  - `uploadPreviewUrl(uploadId, localPath)`
- Auto-reconnecting singleton WebSocket client (`/api/ws`) with backoff (`1s → 2s → 5s`) that refetches `GET /api/runtime/active` + `storyboardList()` on reconnect or `system://resync_required`.

---

## 5. Mobile & Desktop Responsive UI Plan

1. **Responsive Shell (`App.svelte`)**: Below `768px`, collapse the `220px` left sidebar into a sticky bottom tab bar (`生成 / 分鏡 / 佇列 / 歷史 / 設定`).
2. **Storyboard Mobile Ergonomics (`StoryboardView.svelte`)**: Stack `.shot-body` vertically on `< 768px`, touch targets ≥ `40px`, preserve single click-to-mount `<video>`, replace Desktop `在檔案總管開啟` / `用系統播放器開啟` with `下載 MP4` on Web.
3. **Desktop Settings Panel (`SettingsView.svelte`)**: Add **"遠端網頁存取（LAN / Tailscale）"** card (Enable, LAN bind, Port, PIN setter, live LAN/Tailscale URLs with Copy button, Windows Firewall hint).
4. **Web Login Overlay**: Minimal PIN dialog shown when `!isTauriEnv()` and `/api/auth/status` returns `authenticated: false`.

---

## 6. Phased Rollout & Verification Plan (Deferred Until Desktop Complete)

- **Phase 3A (~1.5 days)**: `AppState` decoupling + `revision: u64` + `storyboard_io_lock` + Windows `NamedTempFile::persist` + PyAV `movflags=+faststart` + `web_server.rs` (`asset_resolver`, PIN Argon2id auth, CSRF/Host checks, allowlisted `/api/invoke`, `/api/ws`, opaque `/api/media/...`, async `202` + `/api/runtime/active`) + dual-transport `ui/src/lib/api/index.ts` + `< 768px` RWD.
- **Phase 3B (~0.5 day)**: `POST /api/upload` (magic-byte verified + 500 MiB quota/GC) + mobile I2V image upload UI + cached `?thumb=1` thumbnails.
- **Automated & Real-Device Verification**:
  - Rust tests: Argon2id PIN `401` & rate-limit `429`, CSRF/Origin/Host `403`, fail-closed `/api/invoke` allowlist `403`, `save_settings` host-path immutability `403`, `probe_comfy_backend` SSRF guard, `revision_conflict` `409`, `202` double-tap `409`, opaque media `206 Partial Content`, upload magic-byte rejection.
  - Real device E2E: Desktop H3 Studio → phone browser via LAN & Tailscale → PIN login → Animatic preview → iOS Safari 10-min MP4 scrub → concurrent mobile edit during PC render → phone photo I2V upload.
