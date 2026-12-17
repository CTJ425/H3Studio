# 01 — 架構設計

## 1. 技術決策（ADR 摘要）

| # | 決策 | 理由 | 否決的選項 |
|---|---|---|---|
| D1 | **Tauri v2** 作為 GUI 框架 | Rust 後端、打包數 MB；WebView2（Chromium 核心）原生支援 `.webm`（VP9 + Opus）播放 | egui（內嵌有聲影片播放成本高）、Electron（吃 RAM，會壓縮權重快取空間） |
| D2 | 前端用 **Svelte 5 + TypeScript + Vite** | 程式碼量少、狀態管理簡單、Vitest 生態完整 | React（樣板多）、純 HTML（難測試） |
| D3 | 核心邏輯放在**不依賴 Tauri 的純 Rust crate**（`h3-core`） | 參數驗證、指令組裝、輸出解析都是純函式，單元測試毫秒級完成 | 全部寫在 `src-tauri`（難測、耦合 UI） |
| D4 | 子行程執行抽象成 `EngineRunner` trait，測試用 **fake-h3** 測試替身執行檔 | 不需要 GPU 與 130 GB 模型就能測啟動、串流、取消、異常結束 | 只用 mock（測不到真實 OS 行程行為） |
| D5 | Windows 上以 **Job Object（KILL_ON_JOB_CLOSE）** 綁定子行程 | GUI 當掉時作業系統會自動結束 h3，避免殭屍行程佔用顯存 | 只靠 `Drop` 殺行程（GUI 被強制結束時不會執行） |
| D6 | 啟動子行程加 `CREATE_NO_WINDOW` 旗標 | 避免每次跑任務都閃出黑色主控台視窗 | — |
| D7 | 用 **ts-rs** 從 Rust 型別產生 TypeScript 型別 | IPC 型別單一來源，測試檢查產出檔是否最新 | specta（v2 整合仍在變動）、手寫型別（易不同步） |
| D8 | 持久化用 **JSON 檔**（`settings.json`、`jobs/<id>/job.json`），原子寫入 | 資料量小、可人工檢視、免資料庫 | SQLite（MVP 用不到） |
| D9 | GPU 同時只跑一個任務（單一 worker 的 FIFO 佇列） | 12 GB 顯存無法同時跑兩個 H3 | 並行執行 |
| D10 | 影片預覽透過 Tauri **asset protocol**，scope 只動態允許使用者設定的輸出目錄 | 安全且不需把影片讀進記憶體 | 讀檔轉 base64（大檔會卡） |

## 2. 系統架構

```text
┌──────────────────────── H3 Studio (Tauri v2 process) ─────────────────────────┐
│                                                                               │
│  ui/ (Svelte 5 + TS, WebView2)                                                │
│   ├─ SettingsView      ├─ JobFormView      ├─ QueueView                       │
│   ├─ JobDetailView (進度 / Log / <video>)   └─ HistoryView                    │
│            │ invoke()                    ▲ listen() 事件                       │
│            ▼                             │                                    │
│  src-tauri/ (app crate)                                                       │
│   ├─ commands.rs   ── IPC 命令，薄層，只做型別轉換與呼叫下層                    │
│   ├─ events.rs     ── JobManager 事件 → Tauri 事件                             │
│   └─ state.rs      ── AppState { manager, settings_store }                    │
│            │                                                                  │
│            ▼                                                                  │
│  crates/h3-runner  ── JobManager（佇列 / 狀態機 / 持久化）                       │
│            │          TokioEngineRunner（spawn / 串流 / 取消 / Job Object）     │
│            ▼                                                                  │
│  crates/h3-core    ── 純邏輯：JobSpec、validate、build_command、               │
│                       parse_line、ProgressTracker、parse_memory_estimate       │
└────────────┬──────────────────────────────────────────────────────────────────┘
             │ CreateProcessW (+ Job Object, CREATE_NO_WINDOW, UTF-16 args)
             ▼
   h3-ncnn-vulkan.exe  ──Vulkan──▶  Intel Arc B580
     ├─ 讀 models/h3/*（約 128 GB，NVMe）
     └─ H3_WEIGHT_TMPDIR（權重分頁暫存，需數十 GB）
```

## 3. 目錄結構

```text
h3image/
├─ Cargo.toml                 # workspace
├─ rust-toolchain.toml        # channel = "1.98.1"
├─ crates/
│  ├─ h3-core/                # 純邏輯（無 I/O、無 async、無 Tauri）
│  │  ├─ src/{lib,spec,validate,command,parse,progress,memory}.rs
│  │  └─ tests/fixtures/{real,synthetic}/*.txt
│  └─ h3-runner/              # 行程執行、佇列、持久化（tokio）
│     ├─ src/{lib,runner,job_object,manager,store}.rs
│     ├─ src/bin/fake-h3.rs   # 測試替身執行檔（見 03-tdd-strategy.md）
│     ├─ fake-scripts/        # fake-h3 腳本
│     └─ tests/{runner_fake,manager,real_engine}.rs
├─ src-tauri/                 # Tauri app crate
│  ├─ src/{main,lib,commands,events,state}.rs
│  ├─ capabilities/default.json
│  └─ tauri.conf.json
├─ ui/                        # Svelte 前端
│  ├─ src/lib/bindings/       # ts-rs 產生（勿手改）
│  ├─ src/lib/{api,stores}/
│  ├─ src/components/
│  └─ src/**/*.test.ts
├─ scripts/
│  ├─ verify.ps1              # 全部品質關卡
│  └─ gen-bindings.ps1
└─ docs/
```

## 4. 核心資料模型（`h3-core`）

> 以下為規格，欄位名稱可微調，但語意不得改變。所有需傳到前端的型別都要 `#[derive(Serialize, Deserialize, TS)]`。

```rust
pub enum Mode { T2va, Fl2va, Ref2va }          // MVP 只開放 T2va / Fl2va
pub enum OutputFormat { Webm, Mkv }
pub enum RoughMode { Exact = 0, ReuseText = 1, ReuseTextRef = 2, Freeze = 3 }

pub struct Segment { pub prompt: String, pub frames: u32 }   // frames 為使用者輸入值，送出前會被對齊

pub struct LoraRef { pub path: PathBuf, pub scale: f32 }

pub struct JobSpec {
    pub mode: Mode,
    pub segments: Vec<Segment>,        // MVP 長度必須為 1
    pub width: u32,
    pub height: u32,
    pub scheduler_points: Option<u32>, // 對應 -l；None = 引擎預設（50 點 = 49 次 forward）
    pub seed: u64,
    pub rough_mode: RoughMode,
    pub loras: Vec<LoraRef>,
    pub keyframes: Vec<PathBuf>,       // FL2VA：-i（依序）
    pub last_image: Option<PathBuf>,   // FL2VA：--last-image
    pub reference_audio: Option<PathBuf>,
    pub kv_cache_mib: Option<u32>,
    pub output_format: OutputFormat,
    pub output_stem: Option<String>,   // None = 自動以時間戳命名
}

pub struct EngineSettings {
    pub exe_path: PathBuf,
    pub model_dir: PathBuf,            // 傳給 -m，預設 <exe 所在目錄>/models/h3
    pub gpu_index: Option<i32>,        // -g；B580 機器上 UI 必須要求明確設定
    pub ram_budget_mib: u32,           // 0 = auto
    pub vram_budget_mib: u32,          // 0 = auto；預設 9216（DEFAULT_VRAM_BUDGET_MIB，B580 實測）
    pub weight_tmpdir: Option<PathBuf>,// 設定 H3_WEIGHT_TMPDIR 環境變數
    pub output_dir: PathBuf,
}

pub struct CommandPlan {
    pub program: PathBuf,
    pub args: Vec<OsString>,
    pub env: Vec<(String, OsString)>,
    pub output_path: PathBuf,
    pub display: String,               // 給人看、可貼到 PowerShell 的完整指令
}

pub struct ValidationIssue { pub field: String, pub code: IssueCode, pub severity: Severity, pub message: String }
pub enum Severity { Error, Warning }   // Error 擋送出，Warning 只提示
```

核心函式：

```rust
pub fn normalize_frames(requested: u32) -> u32;                       // 對齊到 17n+5，夾在 22..=345
pub fn validate(settings: &EngineSettings, spec: &JobSpec, fs: &dyn FsProbe) -> Vec<ValidationIssue>;
pub fn build_command(settings: &EngineSettings, spec: &JobSpec, now: Timestamp) -> Result<CommandPlan, Vec<ValidationIssue>>;
pub fn build_estimate_command(settings: &EngineSettings, spec: &JobSpec) -> Result<CommandPlan, Vec<ValidationIssue>>;
pub fn parse_line(line: &str) -> EngineEvent;
pub fn parse_memory_estimate(output: &str) -> Result<MemoryEstimate, ParseError>;
pub struct ProgressTracker { /* 吃 EngineEvent + 時間，吐出 ProgressSnapshot（step, total, elapsed, eta） */ }
```

`FsProbe` 是檔案系統查詢的 trait（`exists`、`is_dir`、`free_space`），讓 `validate` 保持純函式、可用假物件測試。

## 5. 任務狀態機（`h3-runner::manager`）

```text
          enqueue
   ┌────────────────┐
   ▼                │
 Queued ──start──▶ Running ──exit 0 且輸出檔存在──▶ Succeeded
   │                 │ ├──exit ≠ 0 或輸出檔不存在──▶ Failed(reason)
   │                 │ └──cancel──▶ Cancelled
   └──cancel──▶ Cancelled
 （App 啟動時，歷史中狀態仍為 Running 的任務 → Failed("interrupted")）
```

規則：
- 同時最多 1 個 `Running`
- 狀態轉移只能走上圖的箭頭；非法轉移回傳錯誤（要有測試）
- 取消 `Running` 任務後，要等子行程確實結束，才能啟動下一個任務
- `Cancelled` / `Failed` 時刪除不完整的輸出檔

## 6. IPC 契約（`src-tauri`）

### 命令（`invoke`）

| 命令 | 參數 | 回傳 | 說明 |
|---|---|---|---|
| `get_settings` | — | `EngineSettings` | |
| `save_settings` | `settings` | `()` | 存檔並更新 asset scope |
| `check_environment` | — | `EnvReport` | exe 是否存在、`-h` 是否能執行、各模式所需模型檔、暫存碟剩餘空間 |
| `validate_job` | `spec` | `Vec<ValidationIssue>` | 表單即時驗證（前端 debounce 300 ms） |
| `preview_command` | `spec` | `String` | 回傳 `CommandPlan.display` |
| `estimate_memory` | `spec` | `MemoryEstimate` | 執行 `--estimate-memory`，**不排入佇列**，但若 GPU 正在跑任務仍可執行（不佔顯存） |
| `enqueue_job` | `spec` | `JobId` | 驗證有 Error 時回傳錯誤 |
| `cancel_job` | `id` | `()` | |
| `list_jobs` | — | `Vec<JobSummary>` | 新到舊排序 |
| `get_job` | `id` | `JobDetail` | 含 spec、指令、時間、結束碼 |
| `get_job_log` | `id`, `tail: u32` | `Vec<LogLine>` | |
| `delete_job` | `id`, `delete_output: bool` | `()` | 不可刪除 Running 任務 |
| `get_queue_state` | — | `{ paused: bool }` | App 啟動時有上次未完成的 Queued 任務會是 paused |
| `resume_queue` | — | `()` | 繼續執行暫停的佇列 |
| `reveal_in_explorer` | `path` | `()` | 只允許輸出目錄底下的路徑 |

### 事件（`emit`，前端 `listen`）

| 事件名稱 | Payload | 頻率 |
|---|---|---|
| `job://updated` | `JobSummary` | 狀態改變時 |
| `job://progress` | `{ id, step, total, elapsed_ms, eta_ms? }` | 每次解析到進度 |
| `job://log` | `{ id, lines: LogLine[] }` | **批次**，最多每 100 ms 一次（避免大量小事件拖慢 WebView） |

## 7. 檔案與路徑

| 用途 | 位置 |
|---|---|
| 設定 | `%APPDATA%\com.h3studio.app\settings.json` |
| 任務紀錄 | `%APPDATA%\com.h3studio.app\jobs\<job-id>\job.json` |
| 任務 Log | `%APPDATA%\com.h3studio.app\jobs\<job-id>\engine.log` |
| 輸出影片 | 使用者設定的輸出目錄，預設檔名 `h3_<job-id>_<seed>.webm`（job id 已含時間戳與隨機碼）；若檔案已存在或被其他排隊中 / 執行中的任務佔用，自動加上 `_2`、`_3`…，絕不覆蓋 |

（實際 app data 路徑以 Tauri `app.path().app_data_dir()` 為準。）

## 8. 安全設定

- `capabilities/default.json` 只開放：自訂命令、`dialog:allow-open`（選檔）、`event` 必要權限。**不開** `shell`、`fs` 全域讀寫。
- `tauri.conf.json`：`app.security.csp` 設定為只允許 `'self'` 與 asset protocol；`assetProtocol.enable = true`，靜態 scope 為空，於載入設定後以 `app.asset_protocol_scope().allow_directory(output_dir, true)` 動態加入。
- 執行 h3 時用 `Command::new(exe).args(...)`，**禁止**經過 `cmd /c` 或 PowerShell 字串組合，避免提示詞造成指令注入。
