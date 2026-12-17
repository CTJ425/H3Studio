# P13 — 分鏡單頁：整批進度欄（Batch Rail）

## 目標

分鏡的產生、預覽、算片和合成全部在「分鏡」頁內看得到，不必切到「佇列」頁。分鏡頁改成左右兩欄：

- **左欄**：維持現有的 ① 企劃 → ② 分鏡腳本 → ③ 預覽 → ④ 一鍵產出，完成的步驟可以收合。
- **右欄**：固定的「整批進度欄」。顯示整批流程、目前這一鏡、全部鏡頭的狀態，以及其他佇列任務。

同時修正佇列頁會讓人誤會的地方：讓佇列頁看得出任務屬於哪個專案的第幾鏡、後面還有幾鏡沒送進佇列，取消按鈕的作用也要講清楚。

## 現況問題（2026-12-08 評估）

| # | 問題 | 位置 | 使用者看到的 |
|---|---|---|---|
| 1 | 一鍵產出是一鏡跑完才把下一鏡送進佇列 | `storyboard_commands.rs` `run_job_to_end`（約 L1603）、`render_single_shot_inner`（約 L362） | 佇列頁永遠只有 1 個任務；側欄「佇列 (1)」，其實後面還有很多鏡 |
| 2 | `JobSpec` / `JobSummary` 沒有記錄來源 | `h3-core/src/spec.rs`、`h3-runner/src/store.rs` | 佇列只顯示縮短的英文提示詞，看不出是哪個專案的第幾鏡 |
| 3 | 補英文（Gemma）、重啟 ComfyUI、每 15 鏡回收 Worker 都不是佇列任務 | `storyboard_produce`、`render_previews_loop` | 佇列頁顯示「沒有執行中的任務」可能長達數分鐘，像是跑完或卡住 |
| 4 | 進度條與剩餘時間只算目前這一鏡 | `QueueView.svelte` | 換鏡時進度從 0% 重來，看不到整批還剩多久 |
| 5 | 在佇列取消目前這一鏡，會停掉整批 | `render_single_shot_inner` 的 `JobState::Cancelled` 分支（約 L528）、`render_previews_loop`（約 L1874） | 按鈕寫「取消」，看起來只取消一個任務 |
| 6 | `storyboard://progress` 的 `current/total` 沒有統一的意思 | 預覽用「第幾張 / 這批張數」；算片用「鏡號 / 全片鏡數」；`cancelled` 用 `idx`、`warning` 用 `idx+1` | 只補算後幾鏡時進度條從中間開始；停止和失敗略過的計數差 1 |

## 決策紀錄（2026-12-08 定案）

1. **採用「分鏡頁 + 右側固定進度欄」**，不把佇列頁整個併進分鏡頁（分鏡頁已將近 2000 行，手動任務也沒地方放），也不做全 App 底部進度列（高度放不下鏡頭清單）。
2. **把整批本身當成一個資料模型**（`BatchRun`），由後端維護並推送事件。前端不再從 `storyboard://progress` 的字串和計數去猜。
3. **任務記錄來源**：`JobSpec` 加 `origin`。佇列頁、歷史和詳情可以顯示「分鏡〈專案〉· 第 6/12 鏡 · 預覽或算片」。
4. **分開「跳過這一鏡」和「停止整批」**。既有的取消行為維持「停止整批」不變，另外新增「跳過」。
5. **`storyboard://progress` 保留**（相容 P10 測試和現有的訊息文字），但計數改成統一的意思（見後端）。右側欄只讀 `storyboard://batch`。
6. **移除分鏡頁頂端的 `progress-banner`**，功能由右側欄的「整批流程」和「目前」兩張卡取代，不重複顯示。
7. **右側欄不做硬體取樣**：最下方迷你列只顯示從任務進度算出的 s/step，以及到 P12「監看」頁的連結。維持 P12「只有監看頁開著才取樣」的決定。
8. 沿用 P11 規則：實作前 Rust 測試先放 `docs/phases/P13-tests/rust/`。`tauri dev` 會監看 `crates/`，在那裡新增檔案會讓 App 重新編譯並重啟，中斷正在跑的任務。等使用者確認沒有任務在跑，再搬進 `crates/*/tests/`。

## 資料模型

### h3-core `src/spec.rs`：任務來源

```rust
#[derive(Serialize, Deserialize, TS, Clone, Debug, PartialEq, Eq)] #[ts(export)]
pub struct JobOrigin {
    pub project_id: String,
    pub project_title: String,          // 送出當下的標題快照（專案改名或刪除後仍可顯示）
    pub shot_id: String,
    pub shot_index: u32,                // 0-based
    pub shot_count: u32,                // 送出當下全片鏡數
    pub kind: BatchItemKind,            // Preview | Render
}

pub struct JobSpec {
    // …既有欄位…
    #[serde(default)]
    pub origin: Option<JobOrigin>,
}
```

- 舊的 `job.json` 沒有 `origin` → 讀成 `None`（`#[serde(default)]`）。
- `build_command` / `validate` 一律忽略 `origin`，指令快照不變。
- `JobSummary` 加 `origin: Option<JobOrigin>`，由 `JobDetail::to_summary` 從 `spec.origin` 複製。
- 前端 `formStore.loadSpec`（「載入參數到表單」）要把 `origin` 清成 `null`。從歷史重跑的任務不算分鏡任務。

### h3-core `src/storyboard.rs`：整批（純，無 I/O）

```rust
pub enum BatchKind { Produce, RenderPreviews, RenderBatch, RenderShot, Script, Prompts, ExportMp4 }
pub enum BatchPhase { Script, Prompts, Previews, Recycle, Renders, Export }
pub enum BatchItemKind { Preview, Render }
pub enum BatchItemState { Waiting, Running, Done, Failed, Skipped, Cancelled }
pub enum BatchOutcome { Completed, Cancelled, Failed }

pub struct BatchItem {
    pub shot_id: String,
    pub shot_index: u32,
    pub kind: BatchItemKind,
    pub state: BatchItemState,
    pub job_id: Option<String>,
    #[ts(type = "number | null")] pub started_at_ms: Option<u64>,
    #[ts(type = "number | null")] pub finished_at_ms: Option<u64>,
    pub message: Option<String>,        // 失敗原因、「已跳過」
}

pub struct BatchRun {
    pub run_id: String,                 // "{project_id}-{started_at_ms}"
    pub project_id: String,
    pub project_title: String,
    pub kind: BatchKind,
    pub phases: Vec<BatchPhase>,        // 這次預計會經過的段落，順序固定
    pub phase: BatchPhase,              // 目前段落
    #[ts(type = "number")] pub phase_started_at_ms: u64,
    pub phase_current: u32,             // 這一段已完成數（LLM 段落用：第幾批）
    pub phase_total: u32,
    pub note: String,                   // 目前在做什麼，一行中文（例：「Gemma 補英文 3/8」「重啟 ComfyUI Worker」）
    pub items: Vec<BatchItem>,          // 只有預覽與算片會產生項目；依執行順序
    #[ts(type = "number")] pub started_at_ms: u64,
    #[ts(type = "number | null")] pub finished_at_ms: Option<u64>,
    pub outcome: Option<BatchOutcome>,
    pub outcome_message: Option<String>,
}
```

純函式（皆要有單元測試）：

| 函式 | 行為 |
|---|---|
| `BatchRun::for_produce(project, plan: &ProducePlan, skip_previews, now)` | `phases`：有 `missing_prompts` → `Prompts`；不跳過且有 `previews` → `Previews`；有 `renders` 且會重啟 → `Recycle`；有 `renders` → `Renders`；最後加 `Export`。`items`：先依序放入 `previews`（Preview），再放入 `renders`（Render），全部 `Waiting` |
| `BatchRun::for_previews(project, indices, now)` / `for_render_batch(...)` / `for_render_shot(...)` | 對應的單段批次 |
| `BatchRun::for_llm(kind, project, now)` | `Script` / `Prompts`，沒有 `items` |
| `enter_phase(phase, note, total, now)` | 切換段落，重設 `phase_current = 0`、`phase_started_at_ms = now` |
| `start_item(shot_id, kind, job_id, now)` | 對應項目變成 `Running`，記錄開始時間 |
| `finish_item(shot_id, kind, state, message, now)` | 變成 `Done / Failed / Skipped / Cancelled`，記錄結束時間；如果是目前段落的項目，`phase_current += 1` |
| `finish(outcome, message, now)` | 結束整批；還是 `Waiting` 的項目維持 `Waiting`（代表沒做到） |
| `counts(kind) -> BatchCounts { done, failed, skipped, cancelled, waiting, running, total }` | 依項目種類分別統計 |
| `eta_ms(now, running_job_eta_ms: Option<u64>) -> Option<u64>` | 每個種類各自取「本次已完成項目的平均耗時」× 該種類 `Waiting` 數，再加上執行中項目的剩餘時間（有引擎 ETA 用 ETA，沒有就用平均減已經過的時間，最少 0）。某個種類還有 `Waiting`、但本次一個都還沒完成 → 回 `None`（前端顯示「估算中」）。不計入重啟與合成時間 |
| `current_item() -> Option<&BatchItem>` | 唯一的 `Running` 項目 |

## 後端（src-tauri）

### 狀態與事件

- `AppState` 新增：
  - `storyboard_batch: Arc<Mutex<Option<BatchRun>>>`：目前或最近一次的整批。整批結束後保留，下一次開始時才覆蓋。
  - `storyboard_skip: Arc<AtomicBool>`：「跳過這一鏡」旗標。
- 新增事件 `storyboard://batch`，payload 是完整的 `BatchRun`（項目數 ≤ 300，大小可接受）。每次 `BatchRun` 有變動就送一次。
- 新增 helper `BatchTracker { app, state }`，提供 `begin(run)`、`update(|run| …)`、`end(outcome, msg)`。每次修改後存回 `storyboard_batch` 並送出事件。所有批次命令只透過它改動 `BatchRun`。
- 新增命令：
  - `storyboard_batch_state() -> Option<BatchRun>`：頁面在批次中途掛載時取得目前狀態。
  - `storyboard_skip_current() -> Result<(), CommandError>`：沒有執行中的項目 → 回 `CommandError("nothing_to_skip")`。否則設定 `storyboard_skip = true`，並對 `storyboard_active_job_id` 呼叫 `manager.cancel`。

### 各命令接線

| 命令 | `BatchRun` 接線 |
|---|---|
| `storyboard_produce` | 開始時 `for_produce`；①～④ 每段開頭 `enter_phase`；`prompts_inner` 每完成一批 `phase_current += 1` 並更新 `note`；重啟 Worker 時 `enter_phase(Recycle)`，重啟完回到原本的段落；結束時 `end(Completed)`；停止時 `end(Cancelled)`；有失敗鏡頭時仍算 `Completed`，`outcome_message` 寫「{n} 鏡失敗」 |
| `storyboard_render_previews` | `for_previews` |
| `storyboard_render_batch`（進階區） | `for_render_batch` |
| `storyboard_render_shot` | `for_render_shot`（1 個項目） |
| `storyboard_generate_script`、`storyboard_generate_prompts`、`storyboard_generate_blueprint`、`storyboard_expand_scenes` | `for_llm`，只有段落和 `note` |
| `storyboard_export_mp4`、`storyboard_export_scene_mp4` | `for_llm(ExportMp4)` 加上 `enter_phase(Export)` |
| 錯誤提前返回（`?`） | 一律 `end(Failed, err.message)`：用 guard 物件在 drop 時檢查，還沒結束就標成 `Failed` |

- `run_job_to_end` 與 `render_single_shot_inner` 送任務時：
  - 在 `JobSpec` 填上 `origin`。
  - 拿到 `job_id` 後呼叫 `start_item`。
  - 任務結束後依結果呼叫 `finish_item`。
- **跳過**：在 `render_single_shot_inner` 和 `render_previews_loop` 的 `JobState::Cancelled` 分支，先做 `storyboard_skip.swap(false)`：
  - 是 `true` → 項目標成 `Skipped`；鏡頭 `status = Draft`、`error_message = "已跳過"`；送一次 `storyboard://progress` `warning`「第 N 鏡已跳過」，然後**繼續下一鏡**。
  - 是 `false` → 維持既有的停止整批行為，項目標成 `Cancelled`。
- `storyboard_cancel_batch` 開始前先把 `storyboard_skip` 設成 `false`，避免殘留的旗標讓停止變成跳過。

### `storyboard://progress` 計數統一

所有 `emit_progress` 改成：`current` = 這一段**已完成**數（含失敗和跳過），`total` = 這一段項目數。

- 預覽開始第 n 張時送 `current = n-1`（不再是 `n`）。
- 算片的 `total` 改成這次要算的鏡數（`renders.len()`），不再是全片鏡數。`current` 是已完成數，不再是鏡號。
- `cancelled`、`warning` 都依上面的規則。鏡號只寫在 `message` 文字裡。

## 前端

### Store

- `storyboard.svelte.ts`：
  - 新增 `batch = $state<BatchRun | null>(null)`。`init` 時呼叫 `storyboard_batch_state` 並 listen `storyboard://batch`；`dispose` 時 unlisten。
  - 新增 `skipCurrent()`。
- `jobs.svelte.ts`：新增 `otherJobs`：執行中與排隊中、而且 `origin == null` 的任務。
- 新純函式 `lib/utils/batch.ts`（Vitest）：

| 函式 | 行為 |
|---|---|
| `phaseLabel(phase)` | Script→「分鏡腳本」、Prompts→「補英文」、Previews→「預覽」、Recycle→「重啟」、Renders→「算片」、Export→「合成」 |
| `phaseStatus(run, phase) → 'done'\|'current'\|'todo'` | 依 `phases` 順序與目前的 `phase` 判斷；整批結束後全部 `done`，但沒做到的段落維持 `todo` |
| `overallLine(run, now, runningJob)` | 有項目：`完成 5/12 鏡 · 剩約 1h52m`（只計 Render；沒有 Render 就計 Preview，文字改「張」）；ETA 為 `None` →「估算中」；沒有項目：`run.note` |
| `itemIcon(state)` | Done ✓、Running ▶、Waiting ○、Failed ✕、Skipped —、Cancelled ■ |
| `itemRight(item, now, runningJob)` | Done → 耗時（`15m`）；Running → 百分比（step/total）；Waiting →「等待」；Failed →「失敗」；Skipped →「略過」；Cancelled →「停止」 |
| `originLabel(origin)` | `分鏡〈小貓的冒險〉· 第 6/12 鏡 · 算片`（預覽時最後一段寫「預覽」） |

### 元件

| 檔案 | 責任 |
|---|---|
| `components/storyboard/BatchRail.svelte` | 右側欄容器；依寬度切換「欄」或「頂端列 + 抽屜」 |
| `components/storyboard/BatchOverviewCard.svelte` | 整批流程卡 |
| `components/storyboard/BatchCurrentCard.svelte` | 目前卡（含跳過、停止按鈕） |
| `components/storyboard/BatchShotList.svelte` | 鏡頭清單 |
| `components/storyboard/OtherJobsCard.svelte` | 其他佇列任務（可收合） |
| `components/storyboard/StepSection.svelte` | 左欄 ①～④ 的可收合外框（標題、摘要、收合按鈕、內容 slot） |
| `StoryboardView.svelte` | 改成兩欄；①～④ 包進 `StepSection`；移除 `progress-banner` |
| `QueueView.svelte` | 顯示 `origin` 標籤、分鏡任務的兩顆按鈕、頂端整批提示 |
| `App.svelte` | 側欄「分鏡」在批次執行中加狀態點 |

## UI 設計

> 本節是驗收依據，照 2026-12-08 與使用者確認的示意圖：左邊分鏡步驟，右邊固定進度欄。配色一律用 `app.css` 既有變數。數字用 `--font-mono`（P12 新增；如果 P12 還沒做，本階段一併在 `app.css` 新增，定義與 P12 相同）。

### 線框

> 以下三張線框依 2026-12-08 使用者確認的 P13 示意圖繪製，區塊、順序、文字都要照做。線框只表示結構；中英文字寬不等，框線寬度不代表比例，尺寸以「格線與尺寸」為準。示意數字：專案「小貓的冒險」12 鏡，算片中第 6 鏡。

**線框 A：分鏡頁（內容寬 ≥ 960px，整批算片中）**

```
┌ 側欄 ──────┬────────────────────────────────────────────────────────────────────────────┐
│ 生成       │ 專案：[小貓的冒險 ▾]（停用）  [+ 新專案]（停用）  [刪除專案]（停用）          │
│ 分鏡 ●     ├─────────────────────────────────────────────┬──────────────────────────────┤
│ 佇列 (1)   │ 左欄（隨 .content 捲動）                      │ 右欄 300px（sticky，自己捲動）│
│ 監看       │                                               │                              │
│ 歷史       │ ┌ ① 企劃 ─────────── (預估 4m03s · 12 鏡) ▸ ┐│ ┌ 整批流程 · 小貓的冒險 ────┐│
│ 設定       │ └──────────────────────────────────────────┘│ │ (補英文 ✓)(預覽 ✓)(重啟 ✓)││
│            │                                               │ │ [算片] (合成)              ││
│ ● = 整批   │ ┌ ② 分鏡腳本（12 鏡）──── (12 鏡已寫好) ▸ ┐│ │ 完成 5/12 鏡 · 剩約 1h52m  ││
│   進行中   │ └──────────────────────────────────────────┘│ │ ████████░░░░░░░░░░░░       ││
│            │                                               │ │ 開始於 15:02 · 已 48m      ││
│            │ ┌ ③ 預覽 ─────────────────────── (12/12) ▾ ┐│ └────────────────────────────┘│
│            │ │ [縮][縮][縮][縮][縮][縮*]                 ││ ┌ 目前：第 6/12 鏡 · Fl2va ──┐│
│            │ │ [縮][縮][縮][縮][縮][縮]                  ││ │ 小貓爬上屋頂               ││
│            │ │ * = 右欄點第 6 鏡後閃藍框的那一格           ││ │ DiT 取樣 2/4 · 本鏡剩 9m   ││
│            │ └──────────────────────────────────────────┘│ │ [==========>         ] 50% ││
│            │                                               │ │ [跳過這一鏡] [停止整批]    ││
│            │ ┌ ④ 一鍵產出 ──────────────────── [產出中] ▾ ┐│ │ 跳過：這一鏡留在未完成，  ││
│            │ │ 補 0 鏡英文 · 產生 0 張預覽 · 算 7 鏡影片   ││ │ 繼續下一鏡。               ││
│            │ │ [產出中…]（停用）  ☐ 跳過預覽直接算片       ││ └────────────────────────────┘│
│            │ │ （有成片時：完整匯出成片…，既有）            ││ ┌ 鏡頭（12）── ✓5 ✕1 —0 ○6 ┐│
│            │ └──────────────────────────────────────────┘│ │ ✓ #4 片 小貓遇到小狗   15m ││
│            │                                               │ │ ✕ #5 片 雨中奔跑      失敗 ││
│            │ ▸ 進階：分段流程、分場檢視、Draft/Final…      │ │▶ #6 片 小貓爬上屋頂    50% ││ ← 藍底
│            │   （既有 details，不改）                      │ │ ○ #7 片 月光下的屋頂  等待 ││
│            │                                               │ │ ○ #8 片 回到家        等待 ││
│            │                                               │ │ …（超過 8 列在清單內捲動）  ││
│            │                                               │ └────────────────────────────┘│
│            │                                               │ ┌ ▸ 其他佇列任務（0）────────┐│
│            │                                               │ └────────────────────────────┘│
│            │                                               │ 62 s/step · 監看 ›            │
└────────────┴─────────────────────────────────────────────┴──────────────────────────────┘
(xxx) = 摘要／段落膠囊   [xxx] = 啟用中的膠囊或按鈕   ▸ 收合  ▾ 展開
```

- 左欄 ①② 依「預設收合規則」收合，只剩標題列和摘要膠囊；③④ 展開。
- 頁面頂端**沒有** `progress-banner`。
- ④ 的「產出中」膠囊是 `.badge-Running` 配色；按鈕停用並顯示「產出中…」。
- 右欄「目前」卡外框 `--accent`；鏡頭清單的執行中列是藍底。

**線框 B：右欄卡片的其他狀態**

```
B-1「目前」卡：沒有執行中項目（重啟、Gemma、合成）   B-2 整批卡：結束（有略過或失敗）
┌ 目前：重啟 ──────────────────────┐                 ┌ 上一次整批 · 小貓的冒險 ─────────┐  外框 --warning
│ 重啟 ComfyUI Worker              │  外框 --accent  │ (補英文 ✓)(預覽 ✓)(重啟 ✓)        │
│ 已 48s                           │                 │ (算片 ✓)(合成)                    │
│ [停止整批]                       │                 │ 完成 11/12 鏡 · 1 鏡略過           │
└──────────────────────────────────┘                 │ （再按一次「一鍵產出」只補未完成的）│
  ・沒有「跳過這一鏡」與說明文字                       │ ████████████████████░             │
  ・Gemma 時第一行為 `目前：補英文`、                 │ 結束於 17:40 · 共 2h38m            │
    第二行為 note（例：Gemma 補英文 3/8）             └──────────────────────────────────┘
                                                        ・這時「目前」卡隱藏
                                                        ・沒做到的段落（合成）維持 todo 樣式

B-3 整批卡：其他結束狀態與空狀態（外框 / 第二行）
  全部完成       --success  全部完成 · 12/12 鏡
  已停止         --warning  已停止 · 完成 5/12 鏡（已完成的都已存檔）
  失敗           --danger   {outcome_message 前 80 字}
  沒有整批       無外框色   還沒有執行中的整批。按左側「一鍵產出」開始。（沒有段落膠囊、色條、時間行）
```

**線框 C：佇列頁（分鏡整批進行中）**

```
┌ 佇列 ─────────────────────────────────────────────────────────────────────────────────┐
│ ┌──────────────────────────────────────────────────────────────────────────────────┐ │ 外框 --accent
│ │ 分鏡整批進行中：小貓的冒險 · 完成 5/12 鏡 · 還有 6 鏡尚未送入佇列   [到分鏡頁 ›] │ │
│ └──────────────────────────────────────────────────────────────────────────────────┘ │
│ ┌ 執行中 ──────────────────────────────────────────────────────────────────────────┐ │
│ │ 分鏡〈小貓的冒險〉· 第 6/12 鏡 · 算片                    ← 12px、--accent         │ │
│ │ [執行中] A small orange tabby cat climbs onto a moonlit roof…                     │ │
│ │                                     [詳情] [跳過這一鏡] [停止整批]                │ │
│ │ DiT 取樣                                                                          │ │
│ │ [==========>         ] 50% · step 2/4 · 經過 9m02s · 剩 9m                        │ │
│ └──────────────────────────────────────────────────────────────────────────────────┘ │
│ ┌ 排隊中（0）──────────────────────────────────────────────────────────────────────┐ │
│ │ 目前沒有排隊的任務（既有）                                                        │ │
│ └──────────────────────────────────────────────────────────────────────────────────┘ │
└───────────────────────────────────────────────────────────────────────────────────────┘
```

- 分鏡任務**沒有**單獨的「取消」；沒有 `origin` 的手動任務維持原本的「詳情」「取消」。
- 「停止整批」用 `.danger` 樣式，與右欄相同、同樣要確認。
- 整批沒在跑時，頂端提示卡不顯示。

**線框 D：精簡列（內容寬 < 960px）**

```
┌──────────────────────────────────────────────────────────────────────┐ sticky top:0，高 40px
│ 算片 · 5/12 鏡 · 第 6 鏡 50% · 剩約 1h52m                  [展開 ▾] │
├──────────────────────────────────────────────────────────────────────┤
│ （展開時）整批流程卡 / 目前卡 / 鏡頭清單 / 其他佇列任務，直向堆疊      │ 文件流內，不覆蓋內容
└──────────────────────────────────────────────────────────────────────┘
│ ① 企劃 … ④ 一鍵產出（一欄）                                          │
```

### 格線與尺寸

- 視窗最小寬 1280px（`tauri.conf.json`），扣掉側欄 220px 與內距，內容區約 1010px 起。
- `StoryboardView` 根元素設 `container-type: inline-size`：

| 根元素寬度 | 版面 |
|---|---|
| ≥ 960px | `grid-template-columns: minmax(0, 1fr) 300px; gap: 16px;` 左右兩欄 |
| < 960px | 一欄；右欄改成貼在頂端的「精簡列」，點「展開」在精簡列正下方展開成抽屜（文件流內，不用 `position: fixed`） |

- **右欄**：`position: sticky; top: 0; align-self: start; max-height: calc(100vh - 44px - 40px); overflow-y: auto;`。44px 是 App 狀態列，40px 是 `.content` 上下內距；捲動容器是既有的 `.content`。卡片之間 `gap: 10px`。
- **左欄**：維持現有內容寬度規則。移除 `progress-banner` 後，頂端只剩專案選擇列。
- **精簡列**（< 960px）：一行，高 40px，`--bg-elevated`、底線 1px `--border`、`position: sticky; top: 0; z-index: 5`。內容：`算片 · 5/12 鏡 · 第 6 鏡 50% · 剩約 1h52m  [展開 ▾]`。沒有整批時不顯示。

### 共用樣式

- 卡片沿用全域 `.card`，右欄卡片 padding `10px 12px`。
- 卡片標題 12px、`--text-muted`；主要文字 13px、`--text`；數字、計數、時間一律 `--font-mono`、`tabular-nums`。
- 段落膠囊：`padding: 2px 8px; border-radius: 999px; font-size: 11px;`
  - `done`：`.badge-Succeeded` 配色，文字後加「✓」。
  - `current`：`.badge-Running` 配色、字重 600。
  - `todo`：背景 `rgba(148,163,184,0.08)`、文字 `--text-muted`。
- 進度條：整批用 6px 圓角色條（底 `--bg-input`、填 `--accent`）；目前這一鏡用 `AsciiProgress`（沿用 P10）。
- 不做動畫，唯一例外是鏡頭清單點擊後左側目標的外框閃爍（見下方），`prefers-reduced-motion` 時改成不閃、只顯示 2 秒靜態外框。

### 右欄 ①：整批流程（`BatchOverviewCard`）

- 標題：`整批流程 · {project_title}`；結束後改 `上一次整批 · {project_title}`。
- 段落膠囊：依 `run.phases` 順序全部列出（只列這次會經過的段落）。
- 第二行 `overallLine`，下方整批色條（`ratio = 已完成 / total`；沒有項目時用 `phase_current / phase_total`，`phase_total = 0` 時不畫）。
- 第三行（12px、`--text-muted`）：`開始於 15:02 · 已 48m`；結束後改 `結束於 16:10 · 共 1h08m`。
- 結束狀態：
  - `Completed`，沒有失敗 → 卡片外框 `--success`，第二行 `全部完成 · 12/12 鏡`。
  - `Completed`，有失敗或略過 → 外框 `--warning`，第二行 `完成 10/12 鏡 · 1 鏡失敗 · 1 鏡略過（再按一次「一鍵產出」只補未完成的）`；數量為 0 的那一段省略。此時不會合成 MP4（既有規則：全部鏡頭完成才合成）。
  - `Cancelled` → 外框 `--warning`，第二行 `已停止 · 完成 5/12 鏡（已完成的都已存檔）`。
  - `Failed` → 外框 `--danger`，第二行 `outcome_message`（前 80 字，完整內容放 `title`）。
- 沒有任何整批（App 啟動後還沒跑過）：卡片顯示一行 `還沒有執行中的整批。按左側「一鍵產出」開始。`（`--text-muted`）。

### 右欄 ②：目前（`BatchCurrentCard`）

只在整批執行中顯示。外框 `--accent`。

| 情況 | 內容 |
|---|---|
| 有執行中項目 | 標題 `目前：第 {shot_index+1}/{shot_count} 鏡 · {預覽 或 Mode}`；第二行鏡頭標題（13px，單行省略）；第三行 `{formatStage(stage)} {step}/{total} · 本鏡剩 9m`（沒有 ETA 就省略「剩」）；第四行 `AsciiProgress`（`ratio = step/total`）；按鈕列 |
| 沒有執行中項目（Gemma、重啟、合成） | 標題 `目前：{phaseLabel}`；第二行 `run.note`；第三行 `已 {經過時間}`（每秒更新，從 `phase_started_at_ms` 起算）；按鈕列只有「停止整批」 |

- 按鈕列：`[跳過這一鏡]`（一般按鈕）、`[停止整批]`（`.danger`）。
  - 跳過：呼叫 `skipCurrent()`，送出後按鈕立即變成停用的「跳過中…」，直到該項目結束。
  - 停止：`window.confirm('停止整批「{title}」？已完成的鏡頭都會保留，之後再按「一鍵產出」可以續跑。')`，確定後呼叫既有的 `cancelBatch()`。
- 按鈕下方說明（11px、`--text-muted`）：`跳過：這一鏡留在未完成，繼續下一鏡。`

### 右欄 ③：鏡頭清單（`BatchShotList`）

- 標題：`鏡頭（{items 數}）`，右側小字 `✓ 5 ✕ 1 — 0 ○ 6`。
- 只列這次整批的 `items`（依執行順序）。同一鏡同時有預覽和算片時列兩列，第二欄分別標 `預`、`片`。
- 每列 `grid-template-columns: 18px 40px 22px minmax(0,1fr) 48px`：圖示｜`#鏡號`｜`預`或`片`｜鏡頭標題（單行省略）｜`itemRight`（靠右、mono）。列高 26px、圓角 6px。
- 圖示顏色：✓ `--success`、▶ `--accent`、✕ `--danger`、— 與 ○ `--text-muted`、■ `--warning`。
- 執行中那一列背景 `rgba(56,189,248,0.12)`。項目變成 Running 時，清單自動捲動讓它保持在可見範圍內；使用者手動捲動後 10 秒內不自動捲動。
- 失敗和跳過的列 `title` 顯示 `message`。
- **點擊一列**：
  1. 左欄 ② 如果是收合的，先展開。
  2. 捲動到 `shot-row-{shot_id}`（`scrollIntoView({ block: 'center' })`）。
  3. 該列外框 `2px solid var(--accent)`，1.2 秒後淡出。
- 可用 Tab 聚焦、Enter 觸發。
- 項目超過 8 列時，清單本身最多高 `8 × 26px`，超過的部分在清單內捲動。

### 右欄 ④：其他佇列任務（`OtherJobsCard`）

- 預設收合：`▸ 其他佇列任務（{n}）`；`n = 0` 時文字為 `其他佇列任務（0）`，不能展開。
- 展開後每列：`badge` + 提示詞（縮短 40 字）+ `{w}×{h}·{f}f`，點擊呼叫 `onOpenDetail(id)`。

### 右欄 ⑤：迷你列

- 一行 12px、`--text-muted`：`{目前 s/step} s/step · 監看 ›`。沒有執行中的任務時只顯示 `監看 ›`。
- 「監看 ›」切到 P12 監看頁。P12 還沒實作時整行不顯示。

### 左欄：可收合步驟（`StepSection`）

- 標題列：`{步驟標題}`（既有的 h3 文字）+ 右側摘要膠囊 + 收合鈕（`▸` / `▾`，`aria-expanded`）。整個標題列都可以點。
- 摘要膠囊內容：

| 步驟 | 摘要 |
|---|---|
| ① 企劃 | `預估 {片長} · {shots} 鏡`；大綱是空的 →「未填寫」 |
| ② 分鏡腳本 | `{n} 鏡已寫好`；有英文過期 → `{n} 鏡 · {k} 鏡英文過期`（`warn` 色） |
| ③ 預覽 | `{fresh}/{需要預覽數}`；有過期 → 加 `· {k} 張過期` |
| ④ 一鍵產出 | 批次執行中 →「產出中」（`.badge-Running`）；完成 →「已完成」；其他 → 既有的「補 X · 產生 Y · 算 Z」 |

- **預設收合規則**（只在「切換或載入專案」和「整批開始」這兩個時間點套用）：
  - ①：已經有鏡頭 → 收合。
  - ②：整批開始且有預覽或算片項目 → 收合。
  - ③：不需要預覽（`summary.previews === 0`）→ 收合。
  - ④：永遠展開。
- 使用者手動切換後，在這個專案內維持使用者的選擇，直到切換專案；不存 localStorage。
- 收合時內容用 `{#if}` 不渲染，不只是隱藏。

### 佇列頁（`QueueView`）調整

- 頂端提示卡（整批執行中才顯示）：`分鏡整批進行中：{title} · 完成 5/12 鏡 · 還有 6 鏡尚未送入佇列  [到分鏡頁 ›]`。外框 `--accent`。
- 執行中與排隊中的任務，如果有 `origin`：
  - 提示詞上方加一行 `originLabel`（12px、`--accent`）。
  - 「取消」按鈕換成 `[跳過這一鏡]` 與 `[停止整批]`，行為與右欄相同。
- 沒有 `origin` 的任務維持原樣。
- `HistoryView` 與 `JobDetailView`：有 `origin` 時在標題旁顯示 `originLabel`（純文字，不可點）。

### 側欄

- 「分鏡」按鈕在整批執行中於文字後加一個 8px 圓點（`--accent`），`title` 為 `整批進行中：{overallLine}`。
- 「佇列 (n)」的計數不變（佇列真正的任務數）。

### 頁面狀態

| 狀態 | 畫面 |
|---|---|
| 沒有任何專案 | 維持現有空狀態；右欄只顯示整批卡的空狀態 |
| 整批執行中（看的是同一個專案） | 完整右欄 |
| 整批執行中、頁面中途才打開 | 掛載時呼叫 `storyboard_batch_state` 還原，畫面與一直開著時相同 |
| 整批結束 | 整批卡顯示結束狀態；目前卡隱藏；鏡頭清單保留最終狀態 |
| App 重啟 | 沒有 `BatchRun`（只存在記憶體）→ 整批卡空狀態；被中斷的任務依既有 P5 規則標成中斷 |
| 專案選單 | 維持既有：執行中停用，所以不會出現「看 A 專案、跑 B 專案」的情況 |

### 文字（`zh-TW.ts` → `t.batch`）

段落：分鏡腳本、補英文、預覽、重啟、算片、合成；卡片標題：`整批流程 · {t}`、`上一次整批 · {t}`、`目前：第 {i}/{n} 鏡 · {k}`、`目前：{phase}`、`鏡頭（{n}）`、`其他佇列任務（{n}）`；整批行：`完成 {d}/{n} 鏡 · 剩約 {eta}`、`估算中`、`全部完成 · {n}/{n} 鏡`、`完成 {d}/{n} 鏡 · {f} 鏡失敗 · {s} 鏡略過（再按一次「一鍵產出」只補未完成的）`、`已停止 · 完成 {d}/{n} 鏡（已完成的都已存檔）`、`開始於 {hh:mm} · 已 {dur}`、`結束於 {hh:mm} · 共 {dur}`；按鈕：`跳過這一鏡`、`跳過中…`、`停止整批`、`到分鏡頁 ›`、`監看 ›`、`展開`、`收合`；說明：`跳過：這一鏡留在未完成，繼續下一鏡。`；確認框：`停止整批「{t}」？已完成的鏡頭都會保留，之後再按「一鍵產出」可以續跑。`；項目：`等待`、`失敗`、`略過`、`停止`、`預`、`片`；佇列提示：`分鏡整批進行中：{t} · 完成 {d}/{n} 鏡 · 還有 {w} 鏡尚未送入佇列`；空狀態：`還沒有執行中的整批。按左側「一鍵產出」開始。`；來源：`分鏡〈{t}〉· 第 {i}/{n} 鏡 · {預覽|算片}`。

## 任務

- [ ] T13.1 h3-core：`JobOrigin`、`JobSpec.origin`、`BatchRun` 與純函式 + 測試（先放 `docs/phases/P13-tests/rust/h3-core/`）
- [ ] T13.2 h3-runner：`JobSummary.origin`、`to_summary` + 舊 JSON 相容測試
- [ ] T13.3 src-tauri：`BatchTracker`、`storyboard_batch_state`、`storyboard_skip_current`、事件、各命令接線、`origin` 填入、跳過分支、`emit_progress` 計數統一、bindings
- [ ] T13.4 前端 store 與 `lib/utils/batch.ts` + 測試
- [ ] T13.5 `components/storyboard/` 六個元件、`StoryboardView` 兩欄化、移除 `progress-banner`
- [ ] T13.6 `QueueView`、`HistoryView`、`JobDetailView`、`App.svelte` 側欄、`formStore.loadSpec` 清 `origin`
- [ ] T13.7 遷移受影響的既有測試（`progress.test.ts`、`storyboardFlow.test.ts`、`stores.test.ts` 中依賴 `progress-banner` 或舊計數的部分），在 PROGRESS 偏離紀錄寫明改了哪些
- [ ] T13.8 實機 E2E（沿用 P10/P11 規則：先啟動方案 B ComfyUI）並記錄

## 測試清單（先寫）

**h3-core**
1. `JobSpec` 舊 JSON（沒有 `origin`）可讀，`origin == None`；有 `origin` 的序列化後再讀回相同。
2. `build_command` 對同一個 spec 有沒有 `origin`，輸出完全相同（快照不變）。
3. `for_produce`：缺英文 2、預覽 3、算片 4（ComfyUI）→ `phases = [Prompts, Previews, Recycle, Renders, Export]`，`items` 先 3 個 Preview、再 4 個 Render，全部 `Waiting`；`skip_previews = true` → 沒有 `Previews`，也沒有 Preview 項目；沒有缺英文 → 沒有 `Prompts`。
4. `start_item` / `finish_item`：狀態、時間、`phase_current` 正確；`finish_item` 對非目前段落的項目不增加 `phase_current`。
5. `counts`：混合 Done / Failed / Skipped / Waiting 的統計正確，Preview 和 Render 分開。
6. `eta_ms`：Render 已完成 2 個（10 分、12 分）、Waiting 3、執行中已過 4 分且沒有引擎 ETA → `11×3 + 7 = 40` 分；有引擎 ETA 5 分 → `33 + 5 = 38` 分；還有 Waiting 但同種類一個都沒完成 → `None`。
7. `finish(Cancelled)`：`Waiting` 項目維持 `Waiting`、`outcome` 與 `finished_at_ms` 有值。

**h3-runner**
8. `JobDetail::to_summary` 複製 `origin`；舊 `job.json` 載入後 `origin == None`。

**src-tauri（mock builder + fake runner）**
9. 一鍵產出 3 鏡（fake）：依序收到 `storyboard://batch`，最後 `outcome = Completed`、3 個 Render `Done`；每個佇列任務的 `JobSummary.origin.shot_index` 是 0、1、2。
10. 跳過：第 2 鏡執行中呼叫 `storyboard_skip_current` → 第 2 鏡 `Skipped`、鏡頭 `status = Draft`、`error_message = "已跳過"`；第 3 鏡照常完成；`outcome = Completed`。
11. 停止：第 2 鏡執行中呼叫 `storyboard_cancel_batch` → 第 2 鏡 `Cancelled`、第 3 鏡 `Waiting`、`outcome = Cancelled`。殘留的 `storyboard_skip = true` 時再停止，仍然是 `Cancelled`。
12. 沒有執行中項目時 `storyboard_skip_current` → `nothing_to_skip`。
13. `storyboard://progress` 計數：只算 4 鏡中的後 2 鏡 → 算片段的 `total = 2`，`current` 依序 0、1、2，不出現鏡號。
14. 命令中途錯誤（fake：`ensure_backend_for_render` 失敗）→ `BatchRun.outcome = Failed`、`outcome_message` 有內容。
15. `storyboard_batch_state`：執行中回目前狀態；結束後回最後一次；App 新建後回 `None`。

**前端（Vitest）**
16. `batch.ts`：`phaseStatus`、`overallLine`（含「估算中」與只有預覽時的「張」）、`itemIcon`、`itemRight`、`originLabel`。
17. `BatchOverviewCard`：四種結束狀態的外框 class 與文字；沒有整批時顯示空狀態文字。
18. `BatchCurrentCard`：有執行中項目 → 顯示鏡號、標題、`progressbar`、兩顆按鈕；Recycle 段落 → 顯示 `note` 與經過時間、只有「停止整批」；按跳過 → 呼叫 `storyboard_skip_current`、按鈕變成停用的「跳過中…」；按停止並確認 → 呼叫 `storyboard_cancel_batch`，取消確認 → 不呼叫。
19. `BatchShotList`：圖示與右側文字對應狀態；同一鏡有預覽和算片列成兩列；點擊一列 → 呼叫 `scrollIntoView`、② 被展開、目標列加上閃爍 class。
20. `StepSection`：載入有鏡頭的專案 → ① 收合；手動展開後送一次 `storyboard://batch` 不會被收回；切換專案 → 重新套用預設。
21. `StoryboardView`：不再有 `.progress-banner`；寬度 ≥ 960（mock container 寬度或直接測 class）時右欄存在；頁面在整批中途掛載 → 呼叫 `storyboard_batch_state` 並顯示「目前」卡。
22. `QueueView`：有 `origin` 的任務顯示 `originLabel` 與兩顆按鈕、沒有「取消」；沒有 `origin` 的維持「取消」；整批執行中顯示頂端提示卡與「還有 N 鏡尚未送入佇列」。
23. `App.svelte`：整批執行中，「分鏡」側欄按鈕有狀態點。
24. `formStore.loadSpec`：載入有 `origin` 的 spec 後，表單 spec 的 `origin` 為 `null`。

## 驗證

```powershell
cargo test --workspace
```

```powershell
npm --prefix ui run test -- --run --coverage
```

```powershell
npm --prefix ui run check
```

手動（`tauri dev`，先啟動方案 B ComfyUI；MiniMax-H3 小尺寸專案，4 鏡）：

1. 一鍵產出：全程不切頁，右欄依序看到 補英文 → 預覽 → 重啟 → 算片 → 合成；重啟期間「目前」卡顯示「重啟 ComfyUI Worker · 已 xxs」，不會變空。
2. 第 2 張預覽完成後，「完成 x/y · 剩約」出現時間（不再是「估算中」）。
3. 算片第 2 鏡時按「跳過這一鏡」：第 2 鏡顯示 —，第 3 鏡自動開始；最後整批卡顯示「完成 3/4 鏡 · 1 鏡略過（再按一次…）」，沒有合成 MP4。
4. 再按一次一鍵產出，只補第 2 鏡。
5. 執行中切到佇列頁：頂端提示卡顯示還有幾鏡沒送入佇列；任務上方有「分鏡〈…〉· 第 n/4 鏡」；按「停止整批」→ 回分鏡頁看到「已停止」。
6. 執行中關掉分鏡頁（切到別頁）再回來，右欄狀態完整還原。
7. 點右欄鏡頭清單 → 左欄捲到該鏡並閃一下外框。

## 完成定義（DoD）

- [ ] 測試 1～24 通過；既有測試全綠（受影響的已遷移並記錄）；`verify.ps1` 全綠
- [ ] 手動 1～7 完成，PROGRESS 附截圖：算片中（兩欄）、重啟中（目前卡顯示 note）、整批完成、佇列頁的分鏡任務
- [ ] 畫面與「UI 設計」逐項相符，並與線框 A～D 的區塊、順序、文字一致；偏離須記入 PROGRESS「偏離紀錄」
- [ ] 舊的 `job.json`、舊的分鏡專案都能正常開啟
- [ ] 分鏡頁不再有 `progress-banner`；佇列頁的分鏡任務沒有單獨的「取消」按鈕
