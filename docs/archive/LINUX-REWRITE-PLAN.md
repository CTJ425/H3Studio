# H3 Studio — Linux（Debian 13）Rust 重寫計畫

> **2026-12-09 更新**：本計畫暫緩。ComfyUI Docker 部署已完成；LLM 改為 Docker（llm-scaler-vllm 或 llama.cpp Vulkan image）、移除 AI Playground。修正對照見 [LINUX-HANDOFF-2026-12-09.md §7](../LINUX-HANDOFF-2026-12-09.md)。

> **日期**：2026-12-09  
> **背景**：原 Windows 版原始碼（`C:\Users\Ivan\Documents\SideProject\h3image`）因資料遺失已不存在，只剩 `docs/`。本文件盤點「什麼還在、什麼要重做」，並給出在 Linux 上用 Rust 重寫的架構調整與施作步驟。  
> **新專案根目錄**：`/home/ivan/Project/h3-studio`（`docs/` 已在此）  
> **主機**：NUC13SBBi9（i9-13900K、64 GB）、Intel Arc B580 12 GB（`0000:03:00.0`、`card1`／`renderD129`）、Debian 13、kernel 7.3.4 bpo。**這是遠端主機**，任何步驟都不應需要重開機或實體操作。

---

## 1. 盤點：還在的 vs 要重做的

### 1.1 還在（可直接沿用）

| 項目 | 位置 | 用途 |
|---|---|---|
| 全部規格文件 | `docs/`（00–04、phases P0–P13、SPEC_WEB_UI、ROADMAP、PROGRESS、review、reports） | 重寫時的需求、資料模型、IPC 契約、決策紀錄 |
| 踩坑與黃金參數 | `docs/MASTER-HANDOFF-DEBIAN-REBUILD.md` | VRAM 排程、每 5 鏡重啟、FL2VA 編碼器防呆、LoRA 預設值等 |
| 已寫好的測試 | `docs/phases/P11-tests/rust/{h3-core,h3-runner}/*.rs` | 分鏡流程與 Character Bible 的測試，可作為 TDD 起點 |
| 真實任務快照 | `docs/reports/p11-storyboard-flow/evidence/*.job.json`、`*.engine.log`、`e2e-ltx-project.json` | 還原 `JobSpec`／`Settings`／分鏡專案的 JSON 結構，以及 log 解析用的 fixture |
| 量測數據 | `docs/phases/P11-tests/t11.0-measurement.json`、`reports/*/result.json` | 效能基準對照 |
| 全部模型（113 GB） | `~/ntfs/comfy-models/` | 交接文件列出的必抓／選抓全部都在，不需重抓 |
| ComfyUI 圖片 workflow | `~/ntfs/comfy-models/workflows/minimax_h3_image_*.json` | MiniMax 靜態生圖節點圖參考 |

### 1.2 遺失（必須重寫）

依 docs 中引用到的檔案還原出來的模組清單：

| 模組 | 原位置 | 內容 |
|---|---|---|
| `h3-core` | `crates/h3-core/src/{spec,validate,command,parse,progress,memory,storyboard,monitor}.rs` | 純邏輯：`JobSpec`、驗證、**`build_comfy_prompt_json`（ComfyUI 節點圖組裝，原 `command.rs:381-605`）**、log 解析、進度/ETA、分鏡資料模型 |
| `h3-runner` | `crates/h3-runner/src/{runner,manager,store,comfy_sidecar,monitor}.rs` | 子行程、佇列狀態機、JSON 持久化、ComfyUI Sidecar 生命週期、硬體取樣 |
| app 後端 | `src-tauri/src/{commands,storyboard_commands,events,state,media}.rs`、`web_server.rs` | IPC 命令、分鏡整批流程（`storyboard_produce`、`plan_produce`、`render_single_shot_inner`、`maybe_swap_minimax_fl2va_encoder`…）、媒體處理、Web UI 伺服器 |
| 前端 | `ui/src/**`（Svelte 5） | Settings / JobForm / Queue / JobDetail / History / Storyboard（~2000 行）/ Monitor 各頁、ASCII 進度條、bindings |
| ComfyUI 節點圖 | 原本寫死在 Rust 裡 | **沒有任何 JSON 備份**，只剩 log 裡的節點名稱（見 §1.3），需重新匯出 |
| 驗證腳本 | `scripts/verify.ps1` 等 | 品質關卡 |

### 1.3 ComfyUI 節點圖線索（從 docs 內 log/報告中出現的節點）

`UnetLoaderGGUF`、`CLIPLoaderGGUF`、`VAELoader`、`CLIPTextEncode`、`ConditioningZeroOut`、`MiniMaxH3ImageToVideo`、`LTXVImgToVideoInplace`、`VAEDecodeTiled`、`VAEDecodeAudio`、`LTXVAudioVAEDecode`、`LoraLoader*`。  
→ 這些只能當參考；**以 L1 在 Linux ComfyUI 上實際拉出、跑通後「Export (API)」的 JSON 為準**（新 image 的 ComfyUI 是 v0.45，節點名稱/參數可能不同）。

### 1.4 Windows 環境（在 Linux 上作廢，需換掉）

| 原 Windows 元件 | 狀態 |
|---|---|
| `SwarmUI/xpu-opt/venv-*`（Windows venv） | 作廢 |
| wildersa `ComfyUI-Intel-Arc-XPU` 的 `win_amd64` wheel | 作廢 → 改用 Intel 官方 `intel/llm-scaler` omni（Linux 原生） |
| `h3-ncnn-vulkan.exe`（方案 A） | 交接文件已決定不用，**整個 NCNN 後端移除** |
| Intel AI Playground 的 `llama-completion.exe` | 作廢 → 在主機編譯 `llama.cpp`（Vulkan） |
| WebView2、NSIS 安裝檔、Job Object、PDH/DXGI、PowerShell 腳本 | 作廢 → 見 §2 對應表 |

---

## 2. 架構調整：Windows → Linux 對照

### 2.1 關鍵決策（建議）

| # | 決策 | 理由 |
|---|---|---|
| L-D1 | **主體改為「無頭 Rust 伺服器（Axum）＋ Svelte SPA」**，用瀏覽器經 Tailscale 存取；Tauri 桌面殼列為選配 | 主機是遠端、無人看螢幕；`SPEC_WEB_UI.md` 本來就規劃了 Axum + WebSocket 與 `--headless`，且前端 ~98% 可共用。重寫時直接以 Web 為主，省掉 Tauri/WebKitGTK 依賴與影片 codec 問題 |
| L-D2 | **ComfyUI 跑在 Docker `intel/llm-scaler-omni`（BMG）** | 官方 Linux 正規路徑：OmniXPU、Kitchen、AIMDO（DynamicVRAM）、GGUF-XPU 全部預編好；主機不必裝 compute runtime；容器重啟＝乾淨的 SYCL/Level Zero context，正好實作「每 5 鏡回收」 |
| L-D3 | **只把 B580 的裝置節點傳進容器**（`/dev/dri/by-path/pci-0000:03:00.0-{card,render}`） | 容器內根本看不到 UHD 770，從根本消除「靜默退回內顯」地雷；仍保留 `torch.xpu.get_device_name` 檢查 |
| L-D4 | **只保留方案 B（ComfyUI）**，`Backend` 列舉只剩 Comfy | 依交接文件 §1-C-8；`EngineSettings` 的 exe/vram_budget/weight_tmpdir 等 NCNN 欄位刪除 |
| L-D5 | **媒體處理改用主機 `ffmpeg` CLI**（抽預覽幀、抽尾幀、裁 continue 第 1 幀、concat、轉 MP4） | 原本依賴 Windows venv 的 PyAV；ffmpeg 子行程最單純、可用 fake 測試替身 |
| L-D6 | **LLM：主機編譯 `llama.cpp`（Vulkan）跑 `llama-server`**，以 `GGML_VK_VISIBLE_DEVICES`/`--device` 鎖定 B580 | 與 ComfyUI 嚴格互斥（交接文件 §1-B-4）由後端排程器保證 |
| L-D7 | **從第一天就 `git init` 並推到私有遠端** | 這次就是因為沒有 git 才全部遺失 |

### 2.2 平台相依元件對照

| 功能 | Windows 原作法 | Linux 新作法 |
|---|---|---|
| 子行程隨 App 結束 | Job Object `KILL_ON_JOB_CLOSE` | 子行程開新 process group（`process_group(0)`）+ `prctl(PR_SET_PDEATHSIG, SIGTERM)`；取消時 `kill(-pgid)`；伺服器以 systemd service 跑（`KillMode=control-group`）；容器一律 `--rm --name h3-comfy`，啟動時先清掉殘留同名容器 |
| 隱藏主控台 | `CREATE_NO_WINDOW` | 不需要 |
| 指令顯示 | PowerShell 可貼上字串 | POSIX shell-quote（`shell-words` crate） |
| 資料目錄 | `%APPDATA%\com.h3studio.app` | XDG：`~/.local/share/h3-studio/`（`directories` crate）；**放 ext4，不要放 NTFS** |
| 原子寫入 | `MoveFileExW` + 重試（Defender 鎖檔） | `tempfile` + `rename(2)`（同檔案系統即原子） |
| ComfyUI Sidecar | 啟動 venv 的 `python main.py` | `docker run/stop/restart`（`bollard` crate 或直接呼叫 `docker` CLI）；健康檢查 `GET /system_stats`；進度走 ComfyUI WebSocket；log 用 `docker logs -f` |
| 硬體監看（P12） | PDH `GPU Engine` + DXGI + sysinfo | CPU/RAM/磁碟：`sysinfo` + `/proc/diskstats`；B580 功耗/溫度/風扇：`/sys/class/hwmon/hwmon*/`（name=`xe`，**Linux 上取得成本很低，可把 Windows 版刪掉的溫度/功耗加回來**）；GT 頻率/idle：`/sys/class/drm/card1/device/tile0/gt*/`；VRAM：ComfyUI `/system_stats`（容器內程序屬 root，主機讀不到其 fdinfo） |
| 驗證腳本 | `verify.ps1` | `scripts/verify.sh`（或 `justfile`）：`cargo fmt --check`、`clippy -D warnings`、`cargo test`、`npm run check`、`vitest`、bindings 是否最新 |
| 打包 | NSIS `setup.exe` | systemd user/system unit + 安裝腳本（.deb 選配） |
| 存取方式 | 桌面視窗（+ 選配手機 Web） | 瀏覽器（區網或 Tailscale）；登入驗證沿用 SPEC_WEB_UI §3 的 cookie/token 設計 |

### 2.3 新目錄結構

```text
/home/ivan/Project/h3-studio/
├─ Cargo.toml                 # workspace
├─ rust-toolchain.toml
├─ crates/
│  ├─ h3-core/                # 純邏輯（無 I/O）：spec、validate、comfy_graph、storyboard、progress、monitor
│  │  └─ tests/fixtures/      # L1 匯出的 ComfyUI API JSON（golden）、真實 log
│  ├─ h3-runner/              # 子行程/容器管理、JobManager、Store、LlmServer、Media(ffmpeg)、HwProbe
│  │  └─ src/bin/{fake-comfy,fake-ffmpeg}.rs   # 測試替身
│  └─ h3-server/              # Axum：HTTP API + WebSocket 事件 + 靜態 SPA + 認證；main.rs
├─ ui/                        # Svelte 5 + TS + Vite（Web 為主）
│  └─ src/lib/bindings/       # ts-rs 產生
├─ deploy/
│  ├─ h3-studio.service       # systemd
│  ├─ comfy-run.sh            # 與後端同一套 docker 參數，供手動除錯
│  └─ comfyui_host_models.yaml
├─ scripts/verify.sh
└─ docs/
```

---

## 3. 施作步驟

沿用 `docs/README.md` 的工作守則（一次一個 Phase、嚴格 TDD、更新 PROGRESS、每 Phase 一個 commit）。編號改為 **L0–L9**，以免與原 P0–P13 混淆；每個 Phase 註明可沿用的舊規格。

### L0 — 主機環境（不需重開機）

1. 套件：`docker.io`（或 docker-ce）、`vulkan-tools`、`ffmpeg`、`git`、`build-essential`、`cmake`、`pkg-config`、`libssl-dev`、`clinfo`、`intel-gpu-tools`。
2. 群組：`usermod -aG render,docker ivan`（重新登入 SSH 生效）。
3. 關閉休眠：`systemctl mask sleep.target suspend.target hibernate.target hybrid-sleep.target`。
4. `~/ntfs` 寫入 `/etc/fstab`（加 `nofail`），確保重開機後模型仍在；可評估改用核心 `ntfs3` 驅動以降低 FUSE 的 CPU 負擔。
5. Rust（rustup stable）、Node.js LTS。
6. 拉 image：`docker pull intel/llm-scaler-omni:0.2.0-b3`，跑官方 `validate_comfyui_image.sh`。

**DoD**：`vulkaninfo --summary` 看得到 B580；容器內 `torch.xpu.get_device_name(0)` = `Intel(R) Arc(TM) B580 Graphics`（交接文件 Test 0）。

### L1 — 引擎實測 Spike（取代舊 P0，最重要）

不寫 Rust，只在 ComfyUI Web UI 與 shell 上把每條路徑跑通，**產出後續所有 Phase 的 golden fixture**：

1. 用唯讀方式把 `~/ntfs/comfy-models` 掛進容器，跑以下 workflow，各自 **Export (API) 存成 JSON**：
   - MiniMax-H3 T2VA（Sakura TE、Turbo 4-step LoRA 1.0 + MysticXXX V5 0.65、640×352、4 points）
   - MiniMax-H3 FL2VA（首幀圖，`qwen3vl_32b` 視覺 TE）
   - MiniMax 預覽（最短幀數，取第 0 幀）
   - LTX-2.5 T2V / I2V（`OMNIXPU_ENABLE=0`、cfg=1 時 `ConditioningZeroOut`）
2. 確認 Linux 上的黃金參數：`--reserve-vram`（官方 entrypoint 預設 4 GiB；Windows 實測 3）、DynamicVRAM、`OMNIXPU_*` 環境變數是否仍適用、是否關閉 image 預設的 Mono Decode XPU（會搶 VRAM）。
3. 穩定性：連跑 ≥ 8 鏡，驗證「每 5 鏡重啟容器」是否足夠、`DEVICE_LOST` 出現時的 log 樣式。
4. 記錄 ComfyUI WebSocket 進度訊息與 `/history` 回傳格式 → parser fixture。
5. `llama.cpp` Vulkan 編譯，`llama-server` 跑 Gemma-4 12B，確認選到 B580、tok/s 與 Windows（16 tok/s）對照。
6. ffmpeg：抽第 0 幀／最後一幀、裁 continue 首幀、concat 含音軌，指令定稿。

**產出**：`crates/h3-core/tests/fixtures/comfy/*.json`、`.../logs/*.txt`、`docs/L1-findings.md`（實測結論，填入偏離紀錄）。

### L2 — 專案骨架（沿用舊 P1）

`git init` + 私有遠端、Cargo workspace（`h3-core`/`h3-runner`/`h3-server`）、Svelte + Vite、ts-rs bindings 產生、`scripts/verify.sh` 全綠、CI（選配）。

### L3 — `h3-core` 純邏輯（沿用舊 P2、P3、P11、P13 資料模型）

- `JobSpec`（Comfy only，含 `origin: Option<JobOrigin>`）、`Settings`（`comfy_model_dir`、`comfy_api_url`、`comfy_profile`、`llm_model_path`、`output_dir`…，以 evidence `job.json` 為相容基準）、`validate`。
- **`comfy_graph`**：以 L1 golden JSON 為模板，替換 prompt/seed/尺寸/幀數/LoRA/首幀；測試＝產出與 golden 逐欄比對。
- 規則：FL2VA 自動換 `qwen3vl_32b` 編碼器、LTX 空 negative 用 `ConditioningZeroOut`、seed 遮罩 `(1<<53)-1`、幀數對齊。
- 分鏡模型（Scene/Shot、preview 欄位、鎖定、過期旗標）、`plan_produce`、`BatchRun`。
- 把 `docs/phases/P11-tests/rust/` 的測試搬進來先讓它們 Red。

### L4 — `h3-runner`（沿用舊 P4、P5，加入交接文件 §1-B 的排程規則）

- `ComfyBackend` trait + `DockerComfy`（啟動/健康檢查/停止/重啟、送 prompt、WebSocket 進度、取消＝`/interrupt`）+ `FakeComfy` 測試替身。
- `LlmServer`（啟停 `llama-server`、OpenAI 相容 API）。
- **GPU 仲裁器**：LLM 與 ComfyUI 互斥、切換時先停另一方。
- `JobManager`：FIFO、狀態機、啟動時 Running→Failed("interrupted")、**每 5 鏡回收容器**、**單鏡 15 分鐘逾時**、`DEVICE_LOST`/失敗 → stop → 冷卻 3 秒 → 重啟 → 重試（絕不往壞掉的 Sidecar 送下一鏡）。
- `Store`：XDG 路徑、原子寫入、jobs/<id>/{job.json,engine.log}。
- `Media`：ffmpeg wrapper + fake-ffmpeg。

### L5 — `h3-server`（取代舊 P6 Tauri 後端，依 SPEC_WEB_UI）

- Axum：`POST /api/invoke`（或 REST）對應原 16+ 個命令、`GET /api/events` WebSocket（`job://*`、`storyboard://*`、`monitor://sample`）、靜態 SPA、影片/預覽圖只開放輸出目錄底下的檔案（Range request 以便 `<video>` 拖曳）。
- 認證：密碼/Token + cookie；預設只聽 `127.0.0.1` 與 Tailscale 介面。
- systemd unit（`Restart=on-failure`、`KillMode=control-group`）。

### L6 — 前端（沿用舊 P7、P10、P11、P13、SPEC_WEB_UI §4）

依序重建：設定 → 環境檢查 → 單鏡表單/佇列/歷史/詳情播放 → ASCII 進度條 → 分鏡四步驟（企劃 → 腳本 → 預覽 → 一鍵產出、跳過預覽選項）→ 右側整批進度欄 → 手機版版面。

### L7 — 監看頁（舊 P12 的 Linux 版）

`HwProbe` 改為 `LinuxHwProbe`（§2.2）；只在監看頁開啟時取樣；所有來源可失敗。可加回 B580 功耗/溫度/風扇。

### L8 — 實機驗收（舊 P8 + 交接文件 §4）

Test 0（裝置）→ Test 1（MiniMax-H3 2 分鐘 E2E、0 掉卡、含音軌 MP4）→ Test 2A/2B（Sakura T2VA、FL2VA 自動換編碼器）→ Test 3（LTX-2.5 對照）。結果寫入 `docs/reports/`。

### L9 — 部署

安裝腳本（建置 release、安裝 systemd unit、建立資料目錄、寫入 compose/run 參數）、備份策略（git 遠端＋資料目錄）。Tauri 桌面殼若仍需要，再作為選配 Phase。

---

## 4. 可平行進行的工作

- L1（需 GPU）期間，L2、L3 的非 Comfy 部分（spec、validate、storyboard）、L5 骨架都不需要 GPU，可同時進行。
- `comfy_graph` 必須等 L1 匯出 golden JSON 後才能寫。

## 5. 待使用者確認

1. **介面形式**：採 L-D1「無頭伺服器 + 瀏覽器」為主（建議），還是仍要 Tauri 桌面視窗？
2. **ComfyUI 部署**：採 L-D2 Docker（建議），還是自行編 `omni_xpu_kernel` Linux wheel 跑原生 venv？
3. **LTX-2.5** 是否保留為第二引擎（影響 L1 範圍與 UI）？
4. **git 遠端**放哪裡（GitHub 私有 repo / 其他）？
