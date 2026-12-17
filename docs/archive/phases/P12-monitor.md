# P12 — 系統監看頁（Monitor）

## 目標

新增側欄分頁「監看」，在一頁內即時顯示 B580 算圖時的硬體與任務狀態，取代「開工作管理員 + 盯 Log」的作法。
概念參考 Strata Monitor（MIT，Python/Textual，輪詢 server `/metrics`）；**只借版面概念，不搬程式碼與外觀**，資料改由 Tauri 後端直接取樣。

| 區塊 | 內容 | 來源 |
|---|---|---|
| 任務狀態列 | 待機 / 排隊 / LLM 擴寫 / 載入模型 / 編碼 / 取樣 / 解碼 / 錯誤，加上執行中任務的 `step/total` 進度條 | 既有 `jobsStore` + `job://progress` + 後端 `activity` |
| 取樣速度 | 每步秒數（s/step）走勢、目前值、本任務平均 | `job://progress` 前端計算 |
| GPU 使用率 | 總使用率 + 各引擎（3D / Compute / Copy / VideoDecode…） | Windows PDH `GPU Engine` |
| VRAM | 專用記憶體已用 / 總量；共用 GPU 記憶體已用 | PDH `GPU Adapter Memory` + DXGI |
| CPU | 使用率、核心 / 執行緒數 | `sysinfo` |
| 系統 RAM | 已用 / 總量 | `sysinfo` |
| 磁碟 | 系統總讀取 / 寫入 MB/s | PDH `PhysicalDisk(_Total)` |
| 最近任務 | 最近 5 筆：時間、狀態、模式、尺寸×幀數、總耗時、平均 s/step | 既有 `jobsStore` |

**動機之一**：P11 ISSUES 的「越跑越慢」（Fl2va 每步 87 → 93 → 227 s，懷疑 XPU 顯存碎片累積）目前只能事後翻 Log 才看得出來。監看頁要能在算圖當下看到 s/step 變慢、共用 GPU 記憶體上升，作為重啟 ComfyUI 的判斷依據。

> 沿用 P11 規則：實作前 Rust 測試先放 `docs/phases/P12-tests/rust/`。`tauri dev` 會監看 `crates/`，在那裡新增檔案會讓 App 重新編譯並重啟，中斷使用者正在跑的任務。等使用者確認沒有任務在跑，再搬進 `crates/*/tests/`。

**不做**：GPU 溫度、功耗、頻率、PCIe 鏈路與吞吐量（B580 在 Windows 上需要 Intel IGCL，成本高、收益低，2026-12-08 使用者決定移除）；Strata 的 tok/s、context fill、experts in VRAM（本專案沒有對應概念）；獨立 TUI 程式；對外 HTTP `/metrics`。

## 決策紀錄（2026-12-08 定案）

1. **取樣在 Tauri 後端（Rust）**，以事件 `monitor://sample` 推給前端；不另開程式、不開 HTTP port。
2. **只在監看頁開著時取樣**（1000 ms）。PDH 的 `GPU Engine` 計數器在程序很多時本身有 CPU 成本，算圖時不應為沒人看的圖表付費。離開頁面就停；重新開啟時清空歷史重新累積。
3. **B580 與 UHD 770 必須分開**：用 DXGI 列舉介面卡取得 `AdapterLuid`，依 LUID 過濾 PDH 實例名稱。選卡規則：描述含設定中的 GPU 名稱 → 否則含 `B580` → 否則專用記憶體最大的非軟體介面卡。不可把兩張卡的數字加總。
4. **GPU 使用率 = 各引擎類型（同 LUID、跨所有 pid 加總後）的最大值**，與工作管理員一致。ncnn Vulkan 與 PyTorch XPU 主要落在 `Compute`，所以必須同時列出各引擎，不能只看 `3D`。
5. **硬體來源全部做成可失敗**：任一項拿不到就是 `null`，前端顯示「—」並在 tooltip 說明原因，整頁不可因此壞掉。
6. **不取 GPU 溫度、功耗、PCIe**：不引入 IGCL / `ControlLib.dll` / `xpu-smi` 任何依賴。
7. 取樣速度用 **s/step**，不用 it/s：本專案一步可達 18 分鐘（見 PROGRESS「B580 效能紀錄」），it/s 會是 0.001 這種難讀數字。

## 架構

```
h3-core::monitor        純函式：PDH 實例名解析、引擎聚合、環形緩衝
h3-runner::monitor      trait HwProbe + WindowsHwProbe（PDH/DXGI/sysinfo）+ FakeHwProbe；Sampler 任務
src-tauri::monitor_commands  monitor_start / monitor_stop / monitor_history；事件 monitor://sample
ui  MonitorView.svelte + stores/monitor.svelte.ts + utils/monitor.ts
```

### h3-core `src/monitor.rs`（純，無 I/O）

```rust
/// "pid_1234_luid_0x00000000_0x0000C2F1_phys_0_eng_3_engtype_Compute" → Some(..)
pub struct GpuEngineInstance { pub pid: u32, pub luid: String /* "0x00000000_0x0000C2F1" */, pub phys: u32, pub eng: u32, pub engtype: String }
pub fn parse_gpu_engine_instance(name: &str) -> Option<GpuEngineInstance>;

/// "luid_0x00000000_0x0000C2F1_phys_0" → Some(("0x00000000_0x0000C2F1", 0))
pub fn parse_adapter_instance(name: &str) -> Option<(String, u32)>;

/// 同 luid 的實例：依 engtype 加總（每類上限 100），回傳 (各引擎列表依 engtype 排序, 最大值)
pub fn aggregate_engine_load(samples: &[(GpuEngineInstance, f64)], luid: &str) -> (Vec<EngineLoad>, Option<f32>);

/// LUID 格式化，與 PDH 實例名一致：format!("0x{high:08X}_0x{low:08X}")
pub fn format_luid(high: i32, low: u32) -> String;

pub struct Ring<T> { cap: usize, .. }   // push / iter / clear；cap = 120
```

> PDH 實例名的 LUID 大小寫：以實測為準，比對時一律轉大寫。

### h3-runner `src/monitor/`

```rust
#[derive(Serialize, Deserialize, TS, Clone, Debug, PartialEq)] #[ts(export)]
pub struct MonitorSample {
    #[ts(type = "number")] pub ts_ms: u64,
    pub gpu: Option<GpuSample>,               // 找不到選定介面卡 → None
    pub cpu_percent: Option<f32>,
    pub cpu_cores: u32, pub cpu_threads: u32,
    #[ts(type = "number")] pub ram_used_mb: u64,
    #[ts(type = "number")] pub ram_total_mb: u64,
    #[ts(type = "number | null")] pub disk_read_bps: Option<u64>,
    #[ts(type = "number | null")] pub disk_write_bps: Option<u64>,
    pub activity: Activity,
    pub errors: Vec<String>,                  // 本次取樣失敗的來源，例："pdh_gpu_engine: PDH_CSTATUS_NO_OBJECT"
}

pub struct GpuSample {
    pub name: String, pub luid: String,
    pub load_percent: Option<f32>,
    pub engines: Vec<EngineLoad>,             // { engtype: String, percent: f32 }
    pub vram_used_mb: Option<u64>, pub vram_total_mb: Option<u64>,
    pub shared_used_mb: Option<u64>, pub shared_total_mb: Option<u64>,
}

#[serde(tag = "kind")]
pub enum Activity {
    Idle,
    Queued { count: u32 },
    LlmBusy,                                   // 擴寫 / 分鏡 Gemma 執行中
    Running { job_id: String, stage: Option<String>, step: u32, total: u32 },
}

pub trait HwProbe: Send {
    fn sample_hw(&mut self) -> HwReading;      // 除 activity 外的所有欄位
}
pub struct FakeHwProbe { pub script: VecDeque<HwReading> }   // 測試用
#[cfg(windows)] pub struct WindowsHwProbe { .. }             // 建構時選卡、開 PDH query、加 counter

/// 純函式，方便測試
pub fn derive_activity(running: Option<&JobSummary>, queued: u32, llm_busy: bool) -> Activity;
```

`WindowsHwProbe` 細節：

- `windows` crate（features：`Win32_System_Performance`、`Win32_Graphics_Dxgi`、`Win32_Foundation`），加在 h3-runner 的 `cfg(windows)` 依賴。現有 `windows-sys 0.59` 不動。
- PDH：`PdhOpenQueryW` → `PdhAddEnglishCounterW` 加
  `\GPU Engine(*)\Utilization Percentage`、`\GPU Adapter Memory(*)\Dedicated Usage`、`\GPU Adapter Memory(*)\Shared Usage`、`\PhysicalDisk(_Total)\Disk Read Bytes/sec`、`\PhysicalDisk(_Total)\Disk Write Bytes/sec`；
  每次取樣 `PdhCollectQueryData` 後用 `PdhGetFormattedCounterArrayW` 讀萬用字元陣列。第一次取樣的速率類計數器無效 → 回 `None`，不是 0。
- 用 `PdhAddEnglishCounterW`（英文名），因為系統是 zh-TW，在地化名稱會失敗。
- 總量：DXGI `IDXGIFactory1::EnumAdapters1` → `DXGI_ADAPTER_DESC1`（`Description`、`AdapterLuid`、`DedicatedVideoMemory`、`SharedSystemMemory`）；建構時讀一次。
- CPU / RAM：`sysinfo::System`，重用實例，`refresh_cpu_usage` + `refresh_memory`。
- PDH query handle 不是 `Send`：probe 只在專用 `std::thread` 上建立與使用（見 Sampler）。

### Sampler

- `MonitorSampler::start(probe_factory, activity_source, interval) -> SamplerHandle`：開一條 `std::thread` 執行 probe（PDH 是阻塞呼叫），結果經 `tokio::sync::mpsc` 送出；activity 由 async 端組合（讀 `JobManager::list()` 與 `llm_lock.try_lock()`）。
- `SamplerHandle::stop()`：設旗標、join thread，最長 2 s。
- 呼叫 `start` 時已在跑 → 回傳現有 handle（重複開頁不會開兩條）。
- 環形緩衝 120 筆（2 分鐘），`history()` 取全部。

### src-tauri

- `monitor_commands.rs`：
  - `monitor_start()`：啟動 sampler（冪等），回傳 `MonitorStatic { gpu_name, luid, vram_total_mb, shared_total_mb, cpu_cores, cpu_threads, ram_total_mb }`。
  - `monitor_stop()`：停止（冪等）。
  - `monitor_history() -> Vec<MonitorSample>`。
- `AppState` 新增 `monitor: Arc<Mutex<Option<SamplerHandle>>>`；`RunEvent::Exit` 時一併停止。
- 事件常數 `EVENT_MONITOR_SAMPLE = "monitor://sample"`，payload 為 `MonitorSample`。
- `bindings_tests` 加 export；bindings 同步到 `ui/src/lib/bindings/`。
- 非 Windows 編譯：`monitor_start` 回 `CommandError`「僅支援 Windows」（專案目前只出 Windows，但 `cargo check` 不可壞）。

### 前端

- `App.svelte`：`Page` 加 `'monitor'`，側欄在「佇列」與「歷史」之間加「監看」按鈕。
- `stores/monitor.svelte.ts`：`open()`（呼叫 `monitor_start`、`monitor_history`、listen 事件）、`close()`（unlisten、`monitor_stop`）；`samples` 上限 120；`frozen` 旗標（凍結時照收但不更新畫面）。
- `utils/monitor.ts`（純函式，Vitest）：
  - `classifyState(activity, jobs, nowMs) → 'idle'|'queued'|'llm'|'loading'|'encoding'|'sampling'|'decoding'|'error'`：
    - `Running` → 依 `stage` 分類，規則與 `formatStage` 共用同一組 regex（`loading …`、`DiT sampling`、`video|audio VAE`、`ComfyUI <node>`；ComfyUI 的 `KSampler*`→sampling、`*VAEDecode*`→decoding、`CLIPTextEncode*`/`*TextEncode*`→encoding、`*Loader*`→loading）；`stage` 為 `null` 或無法分類 → loading。
    - `LlmBusy` → llm；`Queued` → queued。
    - `Idle` 且最近一筆結束的任務是 `Failed`、結束不到 60 s → error；否則 idle。
  - `stepDurations(events) → number[]`：同一任務、`step` 遞增時記錄相鄰事件間隔（秒）；換任務即重置。
  - `formatBytesPerSec`、`formatMb`、`pct(used,total)`。
  - `recentJobs(jobs, n=5)`：依 `finished_at_ms` 降冪，含平均 s/step（`total>0` 且有 `last_progress` 才算）。
- `MonitorView.svelte` 與子元件：版面、樣式、狀態全部依下方「UI 設計」。
- `onMount` → `monitorStore.open()`，`onDestroy` → `close()`。
- i18n：`t.nav.monitor`、`t.monitor.*` 集中在 `zh-TW.ts`（清單見「UI 設計 → 文字」）。

## UI 設計

> 本節是驗收依據。2026-12-08 與使用者確認的版面示意圖即下方線框；實作必須照這個結構、順序與文字，不可自行增減區塊。配色一律用 `app.css` 既有變數，不另訂新主題。

### 線框

> 線框只表示區塊、順序與內容；中英文混排的字寬不等，框線寬度不代表比例，尺寸以下方「格線與尺寸」為準。

```
┌ 側欄 ───────┬ 狀態列（App 既有，不改）─────────────────────────────────────────────┐
│ H3 Studio   │ ● 環境就緒                                  執行中：河堤上的女孩…     │
│             ├────────────────────────────────────────────────────────────────────────┤
│ 生成        │ ① 狀態列                                                                │
│ 分鏡        │ (待機)(排隊)(LLM 擴寫)(載入)(編碼)[取樣](解碼)(錯誤)          [凍結]   │
│ 佇列 (2)    │ [============>       ] 60% · step 18/30 · 經過 2m01s · 剩 1m20s         │
│[監看]  ←新  │                                                                         │
│ 歷史        │ ② 指標卡（3 欄 × 2 列）                                                 │
│ 設定        │ ┌ 取樣速度 ──────┐ ┌ GPU 使用率 ────┐ ┌ VRAM ──────────┐               │
│             │ │ 62.4 s/step    │ │ 96 %           │ │ 10.2 / 12.0 GB │               │
│             │ │ 本任務平均 60.1│ │ Arc B580·Compute│ │ 共用 GPU 記憶體 6.8 GB│        │
│             │ │ ╱╲__╱‾‾╲_╱‾    │ │ ‾‾‾‾‾‾‾‾‾‾‾    │ │ ___╱‾‾‾‾‾‾‾    │               │
│             │ └────────────────┘ └────────────────┘ └────────────────┘               │
│             │ ┌ 磁碟 ──────────┐ ┌ CPU ───────────┐ ┌ 系統 RAM ──────┐               │
│             │ │ 9.0 MB/s       │ │ 18 %           │ │ 47.7 / 63.6 GB │               │
│             │ │ 寫入 0.2 MB/s  │ │ 8 核 · 16 執行緒│ │ 75 %           │               │
│             │ │ ‾╲_________    │ │ ___________    │ │ __╱‾‾‾‾‾‾‾     │               │
│             │ └────────────────┘ └────────────────┘ └────────────────┘               │
│             │ ③ 明細（左 1 : 右 1.6）                                                  │
│             │ ┌ GPU 引擎（Arc B580）┐ ┌ 最近任務 ─────────────────────────────────┐   │
│             │ │ Compute ██████████ 96│ │ 時間  狀態  模式   尺寸         耗時  s/step│   │
│             │ │ 3D      ▌          4 │ │ 15:54 完成  Fl2va 640×352×121 31m03 226.8│   │
│             │ │ Copy    █▎        12 │ │ 15:37 完成  Fl2va 640×352×121 16m27  92.7│   │
│             │ │ VideoDecode       0  │ │ 15:22 失敗  T2va  832×480×124  1m48    — │   │
│             │ └──────────────────────┘ └──────────────────────────────────────────┘   │
│             │ ④ 頁尾                                                                  │
│             │ Space 凍結          （有錯時：取樣錯誤…）   PDH · DXGI · sysinfo · 每 1 秒│
└─────────────┴────────────────────────────────────────────────────────────────────────┘
```

### 檔案

| 檔案 | 責任 |
|---|---|
| `components/monitor/MonitorView.svelte` | 頁面容器、開關 store、鍵盤、載入 / 失敗狀態 |
| `components/monitor/StateStrip.svelte` | ① 狀態膠囊、凍結按鈕、進度行 |
| `components/monitor/MetricCard.svelte` | ② 單張指標卡 |
| `components/monitor/Sparkline.svelte` | 走勢小圖 |
| `components/monitor/EngineBars.svelte` | ③ 左：GPU 引擎 |
| `components/monitor/RecentJobsTable.svelte` | ③ 右：最近任務 |
| `app.css` | 新增 `--font-mono: ui-monospace, 'Cascadia Mono', Consolas, 'Courier New', monospace;`（與 `AsciiProgress` 相同字型組，`AsciiProgress` 本階段不改） |

### 格線與尺寸

- 頁面根元素：`display: flex; flex-direction: column; gap: 14px;`，沿用 `.content` 既有 padding（20px 24px），不加最大寬度。
- 依**頁面根元素寬度**切換（用 CSS container query：根元素 `container-type: inline-size`）：

| 根元素寬度 | ② 指標卡 | ③ 明細 |
|---|---|---|
| ≥ 900px | 3 欄（`repeat(3, minmax(0, 1fr))`） | 兩欄 `minmax(0,1fr) minmax(0,1.6fr)` |
| 600–899px | 2 欄 | 上下堆疊（引擎在上） |
| < 600px | 1 欄 | 上下堆疊 |

- 卡片間距 `gap: 12px`。所有格線欄位用 `minmax(0, …)`，長字不得撐破版面。
- 任何寬度下頁面都不可出現水平捲軸；最近任務表若放不下，表格容器自己水平捲動。

### 共用樣式

- 卡片：沿用全域 `.card`（`--bg-elevated`、1px `--border`、`--radius`），但 padding 改為 `12px 14px`。
- 卡片標題：12px、`--text-muted`、一般字重。
- 主數值：22px、600、`--text`、`font-family: var(--font-mono)`、`font-variant-numeric: tabular-nums`。單位與數字同一行、同字型（`62.4 s/step`、`96 %`）。
- 副標：12px、`--text-muted`，單行，超出用 `text-overflow: ellipsis`，完整文字放 `title`。
- 色調（tone）：

| tone | 數值與走勢線顏色 |
|---|---|
| `normal` | 數值 `--text`；線 `--accent` |
| `warn` | 數值與線 `--warning` |
| `danger` | 數值與線 `--danger` |
| `unavailable` | 數值顯示「—」`--text-muted`；不畫線 |

- 動畫：只有引擎橫條寬度 `transition: width 0.3s`；`prefers-reduced-motion: reduce` 時取消。不做閃爍、脈動、陰影、漸層。

### ① 狀態列（`StateStrip`）

**第一行：狀態膠囊 + 凍結按鈕**

- 8 顆膠囊固定順序：待機、排隊、LLM 擴寫、載入、編碼、取樣、解碼、錯誤。全部永遠顯示，只有目前狀態（`classifyState` 結果）高亮。
- 膠囊：`padding: 3px 10px; border-radius: 999px; font-size: 12px;`。
  - 未啟用：背景 `rgba(148,163,184,0.08)`、文字 `--text-muted`、無外框。
  - 啟用：沿用全域 badge 配色、字重 600：
    - 載入 / 編碼 / 取樣 / 解碼 / LLM 擴寫 → `.badge-Running` 色（`rgba(56,189,248,0.2)`、`#7dd3fc`）
    - 排隊 → `.badge-Queued` 色
    - 錯誤 → `.badge-Failed` 色
    - 待機 → 背景 `rgba(148,163,184,0.2)`、文字 `--text`
- 錯誤膠囊啟用時 `title` 顯示該任務的 `failure`。
- 右側「凍結」按鈕（全域 `button` 樣式）：`aria-pressed` 反映狀態；凍結時文字改「繼續」，按鈕外框 `--warning`，並在膠囊列最右側多一顆「已凍結」膠囊（`.badge-Cancelled` 色）。

**第二行：進度行**（依狀態只出現一種）

| 狀態 | 內容 |
|---|---|
| Running 且 `total > 0` | `AsciiProgress`，`ratio = step/total`，label：`60% · step 18/30 · 經過 2m01s · 剩 1m20s`（沿用 `liveTiming`、`formatDuration`、`formatEta`，每秒外推；沒有 ETA 時省略「剩」段） |
| Running 且 `total = 0` | 文字：`{formatStage(stage)} · 經過 2m01s` |
| LlmBusy | 文字：`Gemma 擴寫中…` |
| Queued | 文字：`佇列中有 {n} 個任務等待` |
| Idle | 文字：`目前沒有任務`（`--text-muted`） |
| error | 文字：`上一個任務失敗：{failure 前 80 字}`（`--danger`） |

進度行文字一律 13px、`--font-mono`。

### ② 指標卡（`MetricCard`）

Props：`title`、`value: string | null`、`sub: string`、`series: (number | null)[]`、`scaleMax: number | 'auto'`、`tone`、`unavailableReason?: string`。
結構：標題 → 主數值 → 副標 → 走勢（高 28px、滿寬）。`role="group"`、`aria-label="{title} {value}"`。

| 卡片 | 主數值 | 副標 | 走勢資料 | 刻度 | tone 規則 |
|---|---|---|---|---|---|
| 取樣速度 | `62.4 s/step`（< 100 一位小數，≥ 100 取整數） | `本任務平均 60.1`；沒有執行中任務時 `上一個任務`，且主數值為該任務最後一步 | `stepDurations`（以步為點，不是以秒），最多 120 點；換任務才清空 | `auto`（0 到最大值 ×1.1） | 目前一步 > 本任務前 3 步平均 ×1.5 → `warn`，副標加「· 變慢」；從未有任務 → `unavailable`，副標「還沒有任務」 |
| GPU 使用率 | `96 %`（整數） | `{GPU 簡稱} · {使用率最高的 engtype}`；GPU 簡稱 = 名稱去掉 `Intel(R) `、`(TM)`、` Graphics` | `load_percent` | 0–100 | 無資料 → `unavailable` |
| VRAM | `10.2 / 12.0 GB`（MB ÷ 1024，一位小數） | `共用 GPU 記憶體 6.8 GB` | `vram_used_mb` | 0–`vram_total_mb` | ≥ 90% `warn`；≥ 97% `danger` |
| 磁碟 | 讀取 `9.0 MB/s` | `寫入 0.2 MB/s` | `disk_read_bps` | `auto`，但最小上限 50 MB/s（待機雜訊不會撐滿整張圖） | 永遠 `normal` |
| CPU | `18 %` | `{cores} 核 · {threads} 執行緒` | `cpu_percent` | 0–100 | 永遠 `normal` |
| 系統 RAM | `47.7 / 63.6 GB` | `75 %` | `ram_used_mb` | 0–`ram_total_mb` | ≥ 90% `warn`；≥ 97% `danger` |

`formatBytesPerSec`：< 1 MB/s → `512 KB/s`（整數）；< 1000 MB/s → `9.0 MB/s`（一位小數）；其餘 → `1.2 GB/s`。

`unavailable` 時副標改為原因（例：`找不到 B580`、`計數器讀取失敗`），完整錯誤放 `title`。第一次取樣的速率類數值為 `null` → 顯示「—」，不可顯示 0。

### Sparkline

- `<svg viewBox="0 0 120 28" preserveAspectRatio="none" aria-hidden="true">`，寬 100%、高 28px。
- 線：`stroke` 依 tone、`stroke-width: 1.5`、`vector-effect: non-scaling-stroke`、`fill: none`。
- 線下方填色：同色、不透明度 0.12（`<polygon>`）。
- `null` 斷開線段（拆成多條 `polyline`）；只有 1 點的段不畫。總點數 < 2 → 只保留 28px 空白。
- 值依 `scaleMax` 映射，超過的夾到頂。不畫座標軸、格線、數字。

### ③ 明細

**GPU 引擎（`EngineBars`）**

- 標題：`GPU 引擎（{GPU 簡稱}）`。
- 每列：`grid-template-columns: 96px minmax(0,1fr) 36px`，列距 6px：engtype 名稱（12px、`--text-muted`）｜橫條｜數值（12px、`--font-mono`、靠右、整數）。
- 橫條：高 6px、圓角 3px、底色 `--bg-input`、填色 `--accent`；> 90 時填色不變（不要警示色，滿載是正常的）。
- 排序：`Compute`、`3D`、`Copy`、`VideoDecode`、`VideoEncode`，其他依字母；最多 6 列。名稱照 PDH 原文（與工作管理員一致），不翻譯。
- 沒有資料：一行「沒有引擎資料」。

**最近任務（`RecentJobsTable`）**

- 標題：`最近任務`。最多 5 筆，資料來自 `recentJobs(jobsStore.jobs)`。
- 欄位與寬度（`table-layout: fixed`）：時間 52px｜狀態 56px｜模式 64px｜尺寸 auto｜耗時 64px｜s/step 56px。
  - 時間：結束時間 `HH:mm`。
  - 狀態：沿用全域 `.badge` + `.badge-{state}`，文字用既有狀態中文。
  - 尺寸：`640×352×121`（多段 FL2VA 加 `［N 段］`，與佇列一致）。
  - 耗時：`formatDuration(finished - started)`。
  - s/step：一位小數；沒有 → `—`。
- 數字欄 `--font-mono`、靠右；表頭 12px `--text-muted`、一般字重；列高 28px；列間 1px `--border` 分隔線。
- 整列可點，`cursor: pointer`、hover 背景 `rgba(148,163,184,0.08)`，點擊呼叫 `onOpenDetail(id)`（`App.svelte` 傳入，與 `QueueView` 相同）。列可用 Tab 聚焦、Enter 開啟。
- 沒有資料：一行「還沒有完成的任務」。

### ④ 頁尾

- 一行、12px、`--text-muted`、上方 1px `--border`、`padding-top: 8px`，三段 `justify-content: space-between`：
  - 左：`Space 凍結`；凍結時 `已凍結 · Space 繼續`（`--warning`）。
  - 中：有 `errors` 時 `取樣錯誤：{來源名稱，逗號分隔}`（`--danger`），`title` 放完整訊息；沒有錯就空。
  - 右：`PDH · DXGI · sysinfo · 每 1 秒`。

### 頁面狀態

| 狀態 | 畫面 |
|---|---|
| `monitor_start` 進行中 | 完整版面照常顯示，所有數值「—」，頁尾右側改 `連線中…` |
| `monitor_start` 失敗 | 只顯示一張 `.card`：標題「無法啟動監看」、錯誤訊息（`.issue-error`）、「重試」按鈕；其他區塊不顯示 |
| 找不到 GPU（`gpu = null`） | GPU 使用率、VRAM 卡 `unavailable`，副標「找不到 B580」；引擎卡顯示「找不到 B580」；其他照常 |
| 凍結 | 畫面停在凍結當下；store 繼續收樣本，解除後立即顯示最新狀態與完整走勢 |
| 單一欄位為 `null` | 只有該卡「—」，其他不受影響 |

### 互動與可近用

- `Space` 切換凍結；焦點在 `input`、`textarea`、`select`、`button`、`[contenteditable]` 上時不攔截（避免按鈕被觸發兩次）。在 `window` 掛 `keydown`，元件卸載時移除。
- 狀態膠囊容器 `role="list"`、每顆 `role="listitem"`，目前狀態 `aria-current="step"`。
- 數值更新不用 `aria-live`（每秒更新會吵）；進度行維持 `AsciiProgress` 既有的 `role="progressbar"`。
- 所有文字對比沿用 App 既有色票，不新增低於 `--text-muted` 的灰色。

### 文字（`zh-TW.ts` → `t.monitor`）

`nav.monitor`「監看」；`states`：待機、排隊、LLM 擴寫、載入、編碼、取樣、解碼、錯誤；`freeze`「凍結」、`resume`「繼續」、`frozen`「已凍結」；卡片標題：取樣速度、GPU 使用率、VRAM、磁碟、CPU、系統 RAM、GPU 引擎（{name}）、最近任務；副標模板：`本任務平均 {v}`、`上一個任務`、`還沒有任務`、`變慢`、`共用 GPU 記憶體 {v}`、`寫入 {v}`、`{c} 核 · {t} 執行緒`、`找不到 B580`、`計數器讀取失敗`；進度行：`Gemma 擴寫中…`、`佇列中有 {n} 個任務等待`、`目前沒有任務`、`上一個任務失敗：{msg}`；表頭：時間、狀態、模式、尺寸、耗時、s/step；空狀態：`沒有引擎資料`、`還沒有完成的任務`；頁尾：`Space 凍結`、`已凍結 · Space 繼續`、`取樣錯誤：{list}`、`PDH · DXGI · sysinfo · 每 1 秒`、`連線中…`；失敗卡：`無法啟動監看`、`重試`。

## 任務

- [ ] T12.1 `h3-core::monitor` 純函式 + 單元測試
- [ ] T12.2 `h3-runner::monitor`：型別、`derive_activity`、`FakeHwProbe`、`MonitorSampler` + 測試
- [ ] T12.3 `WindowsHwProbe`（DXGI 選卡、PDH、sysinfo）+ `examples/monitor_probe.rs`（印 5 次取樣）
- [ ] T12.4 src-tauri 命令、事件、`AppState`、退出清理、bindings
- [ ] T12.5 `utils/monitor.ts` + `stores/monitor.svelte.ts` + 測試
- [ ] T12.6 `components/monitor/` 六個元件（依「UI 設計」）、`app.css` 的 `--font-mono`、側欄入口、i18n
- [ ] T12.7 實機驗證並記錄到 PROGRESS

## 測試清單（先寫）

**h3-core（`tests/p12_monitor.rs`）**
1. `parse_gpu_engine_instance("pid_1234_luid_0x00000000_0x0000C2F1_phys_0_eng_3_engtype_Compute")` 各欄位正確；`engtype_VideoDecode`、`engtype_3D` 也能解析；缺 `engtype`、pid 非數字 → `None`。
2. `parse_adapter_instance("luid_0x00000000_0x0000C2F1_phys_0")` → `("0x00000000_0x0000C2F1", 0)`；大小寫混用時比對仍成立。
3. `aggregate_engine_load`：兩個 pid 在同 LUID 的 `Compute` 各 30、40 → Compute 70；`3D` 10 → 總使用率 70；另一 LUID（UHD 770）的 90 **不計入**；加總超過 100 → 夾到 100；無資料 → `(vec![], None)`。
4. `format_luid(0, 0xC2F1)` → `"0x00000000_0x0000C2F1"`。
5. `Ring` cap 3，push 5 筆 → 只剩最後 3 筆且順序正確；`clear` 後為空。

**h3-runner（`tests/monitor.rs`）**
6. `derive_activity`：無任務、未鎖 → `Idle`；2 筆排隊 → `Queued{2}`；LLM 鎖住且無執行中任務 → `LlmBusy`；有執行中任務 → `Running`（即使 LLM 也鎖住，以任務優先），`stage/step/total` 取自 `last_progress`。
7. `MonitorSampler` + `FakeHwProbe` + `tokio::time::pause`：interval 1 s 前進 3 s → 收到 3 筆；`stop()` 後不再收到；重複 `start` 不會產生第二條 thread（以 probe 建立次數驗證）。
8. `FakeHwProbe` 回 `gpu: None` 與 `errors` → 樣本照常送出、不 panic。
9. `#[cfg(windows)] #[ignore]` 實機測試：`WindowsHwProbe` 選到名稱含 `B580` 的卡，`vram_total_mb` 在 11 000–12 500 之間；連取 2 次後 `cpu_percent` 為 `Some`。

**src-tauri（`tests/ipc.rs`，mock builder）**
10. `monitor_start` → `monitor_history` 非空（用 fake probe 注入）；`monitor_stop` 兩次不出錯。

**前端（Vitest）**
11. `classifyState`：Running + `loading transformer/fl2va` → loading；`DiT sampling` → sampling；`video VAE 3/8` → decoding；`ComfyUI KSamplerAdvanced 4/8` → sampling；`ComfyUI VAEDecodeTiled` → decoding；`ComfyUI CLIPTextEncode` → encoding；Running + `stage: null` → loading；`Queued` → queued；`LlmBusy` → llm；Idle + 30 s 前失敗 → error；Idle + 90 s 前失敗 → idle。
12. `stepDurations`：同任務 step 1→2→3，時間差 60 s、62 s → `[60, 62]`；step 不變的事件不產生新點；換 job id → 重置。
13. `recentJobs`：只取 5 筆、降冪、平均 s/step 計算正確；無 `last_progress` → `null`。
14. 格式：`formatBytesPerSec(512*1024)` → `512 KB/s`、`9.0 MB/s`、`1.2 GB/s`；`formatGb(10400)` → `10.2`；s/step 62.44 → `62.4`、226.8 → `227`；GPU 簡稱 `Intel(R) Arc(TM) B580 Graphics` → `Arc B580`。
15. `Sparkline`：`[1, 2, null, 3, 4]` → 2 條 `polyline`；`[1, null, 2]` → 0 條；`[5]` → 0 條但 SVG 仍存在；超過 `scaleMax` 的點 y 夾在頂端。
16. `MetricCard` tone：VRAM 10 800/12 000（90%）→ `data-tone="warn"`；11 700/12 000 → `danger`；`value: null` → 顯示「—」、`data-tone="unavailable"`、沒有 `polyline`、副標為原因。
17. 取樣速度變慢：前 3 步 60、61、62，目前 95 → `warn` 且副標含「變慢」；目前 70 → `normal`。
18. `StateStrip`：8 顆膠囊固定順序、只有一顆 `aria-current="step"`；Running total 30 step 18 → 有 `progressbar` 且 `aria-valuenow=60`；LlmBusy → 顯示「Gemma 擴寫中…」且沒有 `progressbar`。
19. `MonitorView`：mock `monitor_start` 與送入一筆 `monitor://sample`（gpu load 96、vram 10 400/12 288）→ 畫面出現 `96 %`、`10.2 / 12.0 GB`；`disk_read_bps: null` → 磁碟卡顯示「—」；`gpu: null` → GPU 與 VRAM 卡副標「找不到 B580」；卸載元件時呼叫 `monitor_stop` 一次。
20. 凍結：按 Space 後再送樣本，畫面數字不變、出現「已凍結」、按鈕 `aria-pressed="true"`；焦點在 `input` 時按 Space 不凍結；再按一次恢復且顯示最新數字。
21. `monitor_start` reject → 只顯示「無法啟動監看」卡與「重試」；按重試再次呼叫 `monitor_start`。
22. `RecentJobsTable`：點第一列 → `onOpenDetail` 收到該任務 id；聚焦後按 Enter 同樣觸發；無資料顯示「還沒有完成的任務」。
23. `errors` 非空 → 頁尾出現「取樣錯誤：」與來源名稱。
24. 側欄在「佇列」與「歷史」之間出現「監看」，點擊切換到 `MonitorView`。

## 驗證

```powershell
cargo test --workspace
```

```powershell
cargo run -p h3-runner --example monitor_probe
```

```powershell
npm --prefix ui run test -- --run --coverage
```

```powershell
npm --prefix ui run check
```

手動（`tauri dev`，真引擎）：

1. 待機時開監看頁：GPU 名稱為 B580（不是 UHD 770），VRAM 總量 ≈ 12 GB，數值每秒更新。
2. 對照工作管理員「效能 → GPU 0（B580）」：使用率差距 ≤ 10 個百分點，專用 / 共用記憶體差距 ≤ 200 MB。
3. 佇列跑一個 T2VA 640×352×22（pi-H3 4-step）：狀態列依序經過 載入 → 編碼 → 取樣 → 解碼；載入階段磁碟讀取明顯升高；取樣時 Compute 引擎有負載；s/step 走勢出現點。
4. 跑一次 Gemma 擴寫：狀態變成「LLM 擴寫」。
5. 切到別頁後，用工作管理員確認 H3 Studio 的 CPU 使用率回到待機水準（取樣已停）。
6. 版面：視窗拉寬（≥ 900px 內容寬）是 3 欄卡片 + 左右明細；縮窄到 600–899px 變 2 欄、明細上下堆疊；再縮到 < 600px 變 1 欄。任何寬度都沒有水平捲軸。對照「UI 設計 → 線框」區塊順序一致。
7. 點最近任務的一列 → 進入該任務詳情，「返回」回到監看頁。

## 完成定義（DoD）

- [ ] 測試 1～8、10～24 通過，9 在本機 `--ignored` 通過；既有測試全綠；`verify.ps1` 全綠
- [ ] 手動 1～7 完成，PROGRESS 附截圖：待機、算圖中（3 欄）、窄視窗（1 欄）各一張
- [ ] 畫面與「UI 設計」逐項相符：區塊順序、文字、色調門檻、空狀態與失敗狀態；偏離須記入 PROGRESS「偏離紀錄」
- [ ] 監看頁開啟時 H3 Studio 自身 CPU 額外負擔 < 2%（工作管理員目測），關閉後歸零
- [ ] 任一硬體來源失敗時頁面仍可用（以拔掉 counter / fake probe 驗證）
- [ ] 沒有新增任何 IGCL / `ControlLib.dll` / `xpu-smi` 相關程式或依賴
