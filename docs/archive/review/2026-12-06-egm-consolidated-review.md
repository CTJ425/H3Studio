# H3 Studio — EGM 綜合審查報告（Consolidated Review Report）

> **審查對象**：[2026-12-06-optimization-proposal.md](file:///c:/Users/Ivan/Documents/SideProject/h3image/docs/review/2026-12-06-optimization-proposal.md)  
> **審查日期**：2026-12-06  
> **審查模式**：EGM Uninterrupted Full Flow（6 位獨立上下文 Goldfish 專家審查角色）  
> **審查角色**：`egm-zoom-out`、`egm-inventive-catalyst`、`egm-comprehension`、`egm-design`、`egm-implementation-readiness`、`egm-codebase-details`  
> **總體結論**：**FAIL — 不可依初版提案直接動工**。初版提案對本機硬體現況的診斷方向正確，但在**範圍控制（YAGNI）、B580 顯存與格式計算、多引擎架構隔離、Rust/Tauri 編譯與執行期相容性、並發安全與安全邊界**存在 **11 項去重後 🔴 Blocker**。須依下方修訂路線先完成 30 分鐘零程式碼實機檢核（Stage 0），再以精簡、高可靠架構分階段實作。

---

## 1. 硬體現況與模型選型校正（經 6 角色壓力測試後）

本機實測規格：**Intel NUC 13 Extreme（i9-13900K 24C/32T、64 GB DDR5-5600、Intel Arc B580 12 GB + UHD 770 內顯、Crucial P3 1 TB NVMe `G:` + Intel RAID 0 SSD `B:` 剩餘 1.83 TB）**。

EGM 審查對初版「模型選型與硬體調優」提出 5 項關鍵修正：

1. **B580 實戰安全 VRAM 上限與誤診校正**：
   - 現有 `9216 MiB` 實測峰值已達 `9,567 MiB`（Vulkan 驅動額外開銷約 351 MiB），加上桌面佔用 ~1.4 GiB 與 **H3 Studio 自身 WebView2 GPU 行程（~0.3–0.5 GiB）**，手動硬拉 `--vram-budget 10000–10240 MiB` 會逼近 10.6+ GiB，極易觸發 OOM / WDDM TDR。
   - 實測 log 的 `277.9 s` 是 `VAE and media output`（含讀 9.2 GiB 權重 + 解碼 + VP9 軟體編碼），僅佔總時間 5.8%；**89.6%（4,309 s）是 DiT Core 透過 PCIe 4.0 x8 串流**。調高 800 MiB VRAM 僅多快取 ~2% 權重，收益 <5% 卻風險極高。
   - **TRIZ 突破方案**：善用本機閒置的 **Intel UHD Graphics 770 內顯** 承載 H3 Studio 的 WebView2 UI/影片解碼，把 B580 12 GB 完整留給推論；啟動前用 DXGI `IDXGIAdapter3::QueryVideoMemoryInfo` 動態算安全上限，並攔截 DiT step 0 前的早期 OOM 自動降額 768 MiB 重試（限 1 次）。
2. **Z-Image Turbo 在 B580 的正確量化與 Offload 配置**：
   - Z-Image Turbo **Q8_0 DiT (~7.22 GB) + Qwen3-4B Text Encoder (2.5–8 GB) + 1024² activations (1.5–2 GB)** 若不開 offload 會飆破 **9.5–11+ GiB**，不可能無腦「6–8 GiB 常駐」。
   - **正確配置**：搭配 **Q4_K_M 量化 Qwen3-4B** + 強制啟用 **`--clip-on-cpu` / `--offload-to-cpu`**（利用 i9-13900K + 64 GB DDR5），才能穩定控制在 B580 安全線內。
3. **移除「用 Wan/LTX 當 H3 草稿」與 `EngineKind::H3Image`（YAGNI）**：
   - `sd-cli` 影片原生輸出 MJPG `.avi` / animated `.webp`（需 FFmpeg 才能轉 `.webm`/`.mp4`，WebView2 無法播放 `.avi`），且 Wan/LTX 的提示詞、動態與音視同步行為**完全無法遷移到 MiniMax-H3**。
   - `h3image-ncnn-vulkan` 權重 94 GB、B580 單張需數分鐘，初版提案自己都在 §5.1 否決其作為主力生圖，不應預先塞進核心 enum 製造死分支。
   - **TRIZ 突破方案（同模型快速試鏡）**：H3 改用 **「H3 Fast Audition（`480×256` 或 `512×288` × `39` 幀 + `pi-H3 2-step -l 3`）」** 測試真實 H3 動態與聲音，滿意後一鍵「升級終稿（Promote to Final）」；並在 `h3-core::validate` 加入 **video token 二次方懸崖警示**（>6,000 tokens 主動建議拆多段 FL2VA）。
4. **冷啟動（222.5 s）先 Profile 再決定是否搬去 RAID 0**：
   - `conditioning 103.4 s`（~450 MB/s）與 `DiT load 119.2 s`（~320 MB/s）遠低於 Crucial P3 的 ~3,000 MB/s 循序讀，其中包含文字編碼、CPU 合併 155 LoRA 與 Defender 掃描；**先以 5 分鐘實測磁碟佇列與 CPU 使用率**（或先做 Windows Defender 模型目錄排除測試），勿盲目將 119 GB 搬往故障風險加倍的 RAID 0。
5. **解決 `sd.cpp` 重複冷啟動與多引擎佇列阻塞**：
   - 單圖生圖若每張重啟 `sd-cli.exe` 會重複載入 6–10 GB GGUF 並觸發 `ggml-vulkan` 10–60 s SPIR-V shader 編譯；可優先支援原生 **`-b N` 多 seed 批次出圖**，進階再評估由 Job Object 管理的短生命週期 **`sd-server`**（閒置 60 s 自動釋放，H3 出列前強制驅逐釋放 100% VRAM）。
   - 單 GPU 互斥不等於「嚴格 FIFO」：10 秒生圖不應被卡在 80 分鐘 H3 後面（Head-of-Line blocking），且交替執行不同引擎會反覆沖刷 64 GB OS page cache；應採用**短任務快車道 + 同引擎親和批次**（附老化防飢餓規則）。

---

## 2. 去重後優先行動清單（Consolidated Action Items）

### 🔴 Blockers（進入實作前必解）

| ID | 類別 | 核心問題與具體修正方向 | 來源角色 |
|---|---|---|---|
| **A-01** | 範圍 / YAGNI | **砍掉 `EngineKind::H3Image`、`Mode::ImageToImage` 與 `sd-cli` 影片分支**；將 Phase D 移出實作計畫改為獨立未來 RFC。核心先聚焦「H3 影片優化 + `sd-cli` 單一主力生圖引擎 + 圖→FL2VA 閉環」。 | ZoomOut, Design, ImpReady |
| **A-02** | 前置實測 Gate | **將 P0-bis 實機驗證抽成寫碼前的前置 Gate**：實測 `sd-cli.exe` Vulkan 在 B580 上的實際耗時、DLL 相依、中文參數處理、GPU 指定（`GGML_VK_VISIBLE_DEVICES`）、實際 `-h` 旗標、解析度倍數、進度格式與 `B:` / Defender 載入瓶頸；取得真實 fixture 後再鎖死實作規格。 | ZoomOut, Design, ImpReady |
| **A-03** | 多 GPU 安全 | **補上 `sd-cli` 的 B580 GPU 鎖定機制**：開發機有 B580 + UHD 770 兩張 Vulkan 卡，必須在 `CommandPlan.env` 明確傳遞 `GGML_VK_VISIBLE_DEVICES`（或驗證過的 `--backend`），並在 `check_environment` 檢查 `sd-cli` 裝置列舉結果，防止靜默跑到 UHD 770。 | ZoomOut, Design, ImpReady |
| **A-04** | 執行期崩潰 | **修復 `utf8_engine.rs` 對動態連結 `sd-cli.exe` 的閃退風險（`STATUS_DLL_NOT_FOUND`）**：`TokioEngineRunner::program_for` 只複製 `.exe` 至 `%APPDATA%\engine-utf8\`，會讓依賴 `ggml-vulkan.dll` / `stable-diffusion.dll` 的 `sd-cli.exe` 在中文提示詞時立刻崩潰。須在 `CommandPlan` 依引擎開關 `utf8_engine`（若需要則將原目錄加入子行程 `PATH`）。 | ZoomOut, Design, ImpReady, Codebase |
| **A-05** | 架構 / 型別 | **採用真正的 Tagged Enum（`EngineSpec::H3Video \| SdCpp`）+ 舊版 JSON 反序列化 Shim**，取代扁平 God-Struct `JobSpec` 與易懸空的 `sd_model_profile_id` 外鍵（歷史任務直接存模型路徑快照）；並修正 `EngineSettings` 移除 `Eq` derive（因 `LoraRef.scale: f32` 與 `default_cfg: f32` 會導致 Rust 編譯失敗）。 | ZoomOut, TRIZ, Comp, ImpReady, Codebase |
| **A-06** | 並發安全 | **撤回「放開 `self.inner` 鎖後直接 `spawn_blocking(save_job / choose_unique_output)`」的設計**：否則會造成 `job.json.tmp` 寫檔互蓋、狀態亂序覆寫、以及重現審查 #4 檔名撞名。改法：維持鎖內 `reserved_paths` 原子預約，並以單一序列化持久化 Actor（或低頻鎖內 `spawn_blocking`）確保寫入順序；`LogWriter` 須在 `finalize_job` 前 drop sender 並 `.await` 落盤。 | ZoomOut, TRIZ, Comp, Design, ImpReady, Codebase |
| **A-07** | 實機事實錯誤 | **不可刪除根目錄 `Cargo.toml` 的 `sysinfo = "0.35"`**：經程式碼稽核，`crates/h3-runner/Cargo.toml:28` 與 `tests/runner_fake.rs:8,34-43` 正用於 3 項 Job Object 行程存活測試；刪除會直接打爆 `cargo test --workspace`。 | ImpReady, Codebase |
| **A-08** | 編譯與測試斷裂 | **補齊既有測試、快照與多引擎契約**：變更 `JobSpec::default()` 會打爆 4 個 `insta` 快照與 `src-tauri/tests/ipc.rs:176`；新增 `EngineSettings` / `EnvReport` / `Mode` 欄位會打爆 `p2_jobspec.rs`、`manager.rs`、`ipc.rs`、`views.test.ts`、`Mode::as_cli_str` 與 `required_model_entries`；`EnvReport` 的 `u64` 欄位須加 `#[ts(type = "number")]`；`EngineKind` 等新型別須加 `#[ts(export)]` 並註冊於 `h3-core/src/bindings.rs`。 | ImpReady, Codebase |
| **A-09** | 安全邊界 & IPC | **修正 `save_extracted_frame` 與歷史檔案開啟安全漏洞**：1) `save_extracted_frame` 缺泛型 `app: tauri::AppHandle<R>`（無法編譯通過 `register_handlers<R: Runtime>`）；2) `frame_tag` 未防路徑穿越（須與 `job_id` 同採 `^[A-Za-z0-9_-]{1,64}$`）；3) Tauri v2 JSON invoke 傳 `Uint8Array` 會序列化成 `{"0":137,...}` 導致 `Vec<u8>` 反序列化失敗（且 32 MiB JSON 會膨脹至 ~128 MB），須改用 **Tauri v2 raw binary IPC (`tauri::ipc::Request` / `ArrayBuffer`)**；4) `open_in_default_player` 放寬歷史路徑時須強制 `is_file()` + 副檔名白名單。 | Design, TRIZ, ImpReady, Codebase |
| **A-10** | 檔案邊界 & 範圍 | **補全 `Target Scope & File Boundary`**：補入漏列的 `ui/src/App.svelte`、`crates/h3-core/src/bindings.rs`、`crates/h3-runner/tests/{utf8_engine,manager}.rs`、`src-tauri/tests/ipc.rs`、`crates/h3-core/tests/p2_jobspec.rs`（及 snapshots）、`ui/src/components/{QueueView,HistoryView}.svelte`、`ui/src/lib/stores/stores.test.ts`、`ui/src/components/views.test.ts`、`crates/h3-runner/src/bin/fake-h3.rs`。 | ImpReady, Codebase |
| **A-11** | 自包含與術語 | **補齊設計文件自包含性**：定義核心術語（`T2VA`、`FL2VA`、`pi-H3`、`-l` / `scheduler_points`、`H3_WEIGHT_TMPDIR`、`utf8_engine` 原理）與 MiniMax-H3 分階段載入/釋放記憶體機制（解釋為何 118.8 GiB 模型在 51.5 GiB RAM 下可達 `disk 0 MiB`）。 | Comp |

### 🟡 Majors（重要設計與體驗補強）

| ID | 核心問題與修正方向 | 來源角色 |
|---|---|---|
| **M-01** | **砍掉 Phase A 過早最佳化**：實戰單任務 log 僅數十 KB，捨棄手寫 64 KiB 反向 `read_log_tail_chunked`（易踩 UTF-8 跨塊切斷 CJK 字元）與複雜 `mpsc LogWriter`；僅將現有 `read_log_tail`、`delete_job_dir`、`save_settings` 包一層 `spawn_blocking`，並保留真正的瘦身修正（`parsed_events` → `last_error`）。 | ZoomOut, Comp, ImpReady, Codebase |
| **M-02** | **補齊多引擎 IPC 與 UI 契約**：明確定義 `SdCpp` 模式下的 `estimate_memory`（後端回錯誤碼、前端隱藏按鈕）、`check_environment`（分離 H3 與 `sd-cli` 檢查，讓只生圖的使用者不被 `isSettingsComplete` 卡在設定頁）、`JobSummary` 呈現（修正 `HistoryView` / `QueueView` 不再對圖片顯示 `22f`/`39f` 並補上圖片縮圖）、以及 `1280×720` 解析度預設修正（`720` 不是 32 也不是 64 的倍數！應改 `1280×704` 或 `1280×736`）。 | ZoomOut, Design, ImpReady, Codebase |
| **M-03** | **明確 `default_loras` 與 `default_scheduler_points` 的設定 UI 與套用時機**：僅在 `App.svelte` 首次載入設定且表單尚未被使用者編輯時套用，避免切分頁或「載入參數到表單」時覆蓋使用者輸入；另修正 `FormStore.localIssues` 僅對 `H3Video` 觸發 `NoSpeedLora`。 | Comp, ImpReady, Codebase |
| **M-04** | **`reveal_in_explorer` / `open_in_default_player` fallback 邊界**：不只攔 `path_forbidden`，當使用者清空或移除舊 `output_dir` 時（`output_dir_not_set` / `output_dir_invalid`），仍應能對歷史 `Succeeded` 任務的合法媒體檔正常開啟。 | ImpReady, Codebase |
| **M-05** | **WebView2 `<canvas>` 抽尾幀邊界與替代路線**：若採用 `<canvas>`，須處理 `readyState < 2`、`duration` NaN、`already-at-target` 不觸發 `seeked`、跨來源 `asset.localhost` CORS 與重啟後 `frames/*.png` asset scope 失效問題；**更佳替代**：因 H3 僅輸出 VP9（WebM/MKV），可評估 Rust 原生 VP9 抽尾幀（精準且同時支援無損 `.mkv`）或選用系統既有 `ffmpeg`。 | ZoomOut, TRIZ, Design, ImpReady |
| **M-06** | **消除設計分叉（「或」）與補齊替代方案比較**：Phase A/B 不得留「或」字選擇（如 `ManagerEvent::Warning` 會打爆 `events.rs` exhaustive match）；§5.1 應補入 `sd-server`、OpenVINO（Intel Arc 原生 XMX）與 DirectML 之量化取捨比較。 | Comp, Design, ImpReady, Codebase |

### 🟢 Nits（細節勘誤）
- `allow_succeeded_outputs`（`src-tauri/src/events.rs:33-40`）**已天然允許所有副檔名**，無須改程式邏輯，僅更新註解；真正硬編碼 `.webm` 的是 `HistoryView.svelte:52`。
- `manager.rs:193` 是 `load_all_jobs()`（讀檔），`let _ = store.save_job` 位於 **L204**。
- `§4.1` 寫「三層架構」卻列出四層；`§3.2` 寫「自適應分檔」實為手動兩檔；`classify_exit_with_last_error` 與 `classify_exit_last_error` 命名不一；`bench_rough0~3` 實測數據與磁碟拓撲應補記回 `docs/PROGRESS.md`。

---

## 3. 修訂後的務實執行路線（Recommended Lean Roadmap）

綜合 6 位 Goldfish 審查結果，建議改採以下 **4 個精簡、低風險階段**：

1. **Stage 0 — 30 分鐘零程式碼實機基準（P0-bis Gate）**
   - 測試 `sd-cli.exe`（Vulkan）+ **Z-Image Turbo（GGUF Q6_K/Q8_0 + Qwen3-4B Q4_K_M + `--clip-on-cpu`）** 在 B580 的實測速度、VRAM 峰值、`GGML_VK_VISIBLE_DEVICES` 裝置編號、DLL 相依與中文提示詞行為，擷取真實 `-h` 與 stderr fixture。
   - 實測 H3 載入時的磁碟 vs CPU 使用率（確認 Defender 排除與 `B:` RAID 0 是否真有顯著提速），並實測 **WebView2 指定 UHD 770** 後 B580 可用顯存增加量。
2. **Stage 1 — 精簡版程式碼穩定性與 UX 修補（無過度設計）**
   - `parsed_events` → `last_error`（O(1) 記憶體）。
   - `utf8_engine.rs` 修正並發 `.partial` 競態與過期副本清理（並依引擎可關閉）。
   - 歷史任務換目錄後仍可 `reveal_in_explorer` / `open_in_default_player`（含副檔名白名單）。
   - `jobsStore.remove` 清除 `logsByJob[id]`；`read_log_tail` / `delete_job_dir` / `save_settings` 包 `spawn_blocking`（**不**拆鎖、**不**手寫反向 chunk seek）。
   - `EngineSettings` 新增 `default_loras` / `default_scheduler_points`（移除 `Eq` derive），並加入「H3 快速試鏡（`512×288×39` + 2-step）→ 一鍵升級終稿」與 video token 懸崖警示。
3. **Stage 2 — 乾淨的多引擎抽象 + `sd-cli` 主力生圖 + 一鍵送入 FL2VA**
   - 以真正的 Tagged Enum（`EngineSpec::H3Video | SdCpp`）+ legacy JSON shim 整合 `sd-cli.exe`（支援 Z-Image Turbo / FLUX GGUF、`-b N` 多 seed 批次、鎖定 B580、短任務佇列快車道）。
   - `JobDetailView` / `HistoryView` / `QueueView` 支援圖片預覽、縮圖與一鍵 **「設為 FL2VA 首幀 / 尾幀」**（自動對齊 32 倍數並安全限制最大影片解析度避免誤跑 80 分鐘）。
4. **Stage 3 — 影片尾幀擷取閉環（依 Spike 結果二選一）**
   - 驗證 WebView2 `asset.localhost` CORS + `requestVideoFrameCallback` + Tauri v2 raw binary IPC；若受限或需支援 `.mkv`，改採 Rust 原生 VP9 抽尾幀或偵測系統 `ffmpeg`。

---

## 4. 追蹤矩陣（Traceability Matrix）

| 整合項 | `zoom-out` | `inventive-catalyst` | `comprehension` | `design` | `imp-readiness` | `codebase-details` |
|---|---|---|---|---|---|---|
| **A-01** 砍 YAGNI (`H3Image`/`sd-cli` video) | B-1 | Finding 4 | #7 | M-5 | #15, #23 | M-2(5) |
| **A-02** P0-bis 實機基準前置 Gate | B-3 | Finding 2, 4 | #10 | B-3, M-3 | #15 | — |
| **A-03** `sd-cli` B580 GPU 鎖定 | B-3(2) | — | — | B-2 | #15(3) | — |
| **A-04** `utf8_engine` DLL 閃退風險 | B-3(1) | — | #3 | M-1 | #16 | B-5 |
| **A-05** Tagged Enum + 移除 `Eq` + Profile 快照 | B-2 | Finding 5 | #5 | — | #5, #18 | B-2, M-2(1) |
| **A-06** `JobManager` 鎖內預約 + 持久化順序 | M-1(1) | Finding 6 | #4 | M-4(1,2) | #6, #7 | B-7 |
| **A-07** `sysinfo` 實際正在測試中使用 | M-1(4) | — | #9 | — | #4 | B-1 |
| **A-08** 編譯/快照/Bindings/TS 斷裂 | — | — | — | — | #3, #10, #17, #18 | B-3 |
| **A-09** `save_extracted_frame` 安全與 Binary IPC | M-2 | Finding 7 | #15 | B-4 | #20 | B-6, M-4(5) |
| **A-10** File Boundary 漏列 11+ 檔案 | — | — | — | — | #1 | B-4 |
| **A-11** 文件術語與分階段記憶體解釋 | — | — | #1, #2, #6 | — | — | — |
| **M-01** 捨棄反向 chunk seek & 過早最佳化 | M-1(2,3) | — | — | — | #8 | M-4(1,3) |
| **M-02** 多引擎 IPC / UI / `1280×720` 修正 | M-3 | Finding 3 | #7, #8 | M-4(3) | #17, #19 | M-3 |
| **M-03** `default_loras` 生命週期與防呆 | N-3 | — | #8 | — | #11 | M-2(6), M-3(5) |
| **M-04** 歷史檔案開啟 fallback 邊界 | — | — | — | B-4(3) | #12 | M-4(2) |
| **M-05** 尾幀擷取邊界與 Rust VP9 方案 | M-2 | Finding 7 | — | N-3 | #21, #22 | — |
| **M-06** 消除「或」分叉 & 補替代方案 | M-4 | Finding 1, 2 | #9 | B-1, M-2 | #6, #15 | M-2(2-4) |
