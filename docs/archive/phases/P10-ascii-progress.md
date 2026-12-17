# P10 — ASCII 進度條（`[=====>    ]`）

## 目標

在三個會讓使用者乾等的地方，統一顯示文字式進度條：

| 場景 | 位置 | 進度來源 |
|---|---|---|
| ① Gemma 單句擴寫 | `JobFormView`，正在擴寫的 segment 提示詞輸入框正下方 | **時間估算**（後端無進度） |
| ② 分鏡 Gemma / 算圖批次 | `StoryboardView` 頂部 `progress-banner` | 真實 `current/total` + 本批時間估算 |
| ③ 佇列算圖 | `QueueView` 執行中卡片，取代 CSS 色條 | 真實 `step/total` + 既有 ETA |

**本階段只改前端，不改 Rust / IPC / bindings。**

## 決策紀錄（2026-12-08 討論定案）

1. Gemma 擴寫採「時間估算」：不串流 llama 輸出、不算 token（`max_tokens=640` 當分母不準，模型常在 ~200 token 結束）。
2. 三個場景都做，共用一個元件。
3. 預估值：表單擴寫以 `localStorage` 記最近 5 次實際耗時平均，GPU / CPU 分開；分鏡用本輪事件間隔平均；超過預估卡在 95%。
4. 樣式 B：`[`、20 格、已完成 `=`、前端一格 `>`、未完成空格、`]`；等寬字型。不用全形【】。
5. 位置如上表；佇列三行壓成兩行。

## 設計

### 純函式 `src/lib/utils/asciiBar.ts`

```ts
export const BAR_WIDTH = 20;
/** ratio 先 clamp 到 [0,1]；filled = floor(ratio*W)；0<filled<W 時最後一格換成 '>' */
export function asciiBar(ratio: number, width = BAR_WIDTH): string;
/** 時間估算比例：elapsed/estimate，上限 0.95；estimate<=0 時回 0 */
export function estimateRatio(elapsedMs: number, estimateMs: number): number;
```

輸出範例（width 20）：

| ratio | 輸出 |
|---|---|
| 0 | `[                    ]` |
| 0.5 | `[=========>          ]` |
| 0.95 | `[==================> ]` |
| 1 | `[====================]` |

> 規則：`filled = Math.floor(ratio*20)`；`filled === 0` → 全空白；`filled === 20` → 全 `=`；其餘 → `'='.repeat(filled-1) + '>' + ' '.repeat(20-filled)`。

### 元件 `src/components/AsciiProgress.svelte`

Props：`ratio: number`、`label?: string`（顯示在條右側）、`tone?: 'normal' | 'warn' | 'error'`。

- 根元素保留 `role="progressbar"`、`aria-valuemin=0`、`aria-valuemax=100`、`aria-valuenow={Math.round(ratio*100)}`（既有測試 `views.test.ts` 依賴此行為）。
- 條本身用 `<code>` / `font-family: var(--font-mono, ui-monospace, Consolas, monospace)`，`white-space: pre`，避免空白被壓縮。
- 只負責顯示，不自己計時。

### 預估值 store `src/lib/stores/llmTiming.ts`

- `localStorage` key：`h3studio.llmTiming.v1`，值 `{ gpu: number[], cpu: number[] }`，各保留最近 5 筆 `elapsed_ms`。
- `estimateMs(bucket)`：有紀錄取平均；無紀錄 GPU 30 000、CPU 90 000。
- `record(bucket, ms)`：push 後截到 5 筆；localStorage 例外（隱私模式、壞 JSON）一律吞掉並退回預設值。
- 開始前推測 bucket：`!settings.llm_use_gpu || jobsStore.runningJob != null` → `cpu`，否則 `gpu`（對應 `commands.rs:832-846` 的 GPU 忙碌時 CPU fallback 邏輯）。
- 完成後記錄的 bucket 以實際結果為準：`res.used_cpu_fallback || !settings.llm_use_gpu` → `cpu`。

### ① 表單擴寫

- `formStore` 新增 `expandStartedAtMs: number | null`、`expandEstimateMs: number`；`expandSegmentPrompt` 開始時設定，`finally` 清除；成功時 `record(...)`（失敗不記錄）。
- `JobFormView`：T2VA 單段（約 L431 textarea 之後）與多段（約 L488-510 每段 textarea 之後）在 `formStore.expandingSegmentIdx === idx` 時渲染 `AsciiProgress`。
- 元件內以 250 ms `setInterval` 更新 `now`（`$effect` 回傳清除），`ratio = estimateRatio(now - startedAt, estimate)`。
- label：未超時 `45% · 13s / ~30s`；超時 `95% · 已 42s（超過預估）`。
- 完成 / 失敗 / 復原：條立即消失；原有 toast 與按鈕「擴寫中…」不變。

### ② 分鏡橫幅

- `storyboardStore` 新增：本輪開始時間、上一個 progress 事件時間、事件間隔陣列。`busyKind` 由 `idle` 轉非 idle 時重置；`current` 前進時記錄間隔。
- 橫幅右側把 `{current} / {total}` 換成 `AsciiProgress`：
  - `ratio = current/total`（`total === 0` 時不顯示條，只保留文字）。
  - label：`3/12 · 本批 ~18s/45s`。「本批」已過時間 = now − 上一個事件時間；預估 = 間隔平均，第一批無間隔時用 `llmTiming.estimateMs(gpu/cpu)`。非 busy 時只顯示 `3/12`。
- `phase === 'error'` → `tone="error"`；`'warning'` → `tone="warn"`；條停在當下 `current`。
- 「停止」按鈕、`[phase] message` 保留不動。

### ③ 佇列

將 `QueueView.svelte` L68-96 三區塊改為兩行：

```
去噪中
[============>       ]  60% · step 18/30 · 經過 2m01s · 剩 1m20s
```

- 第一行：`formatStage(stage)`（保留 `title` 屬性）。
- 第二行：`AsciiProgress`，`ratio = step/total`（`total<=0` → 0），label 組合既有 `t.queue.stepLabel`、`formatDuration`、`formatEta`；`total<=0` 時省略 step 段。
- 移除 `.progress-bar` / `.progress-fill` CSS。

### i18n

新增至 `zh-TW.ts`（字串集中，不寫死在元件）：`progress.overEstimate`（「已 {s}（超過預估）」）、`progress.batch`（「本批 ~{a}/{b}」）等。

## 任務

- [ ] T10.1 `asciiBar.ts` + 單元測試
- [ ] T10.2 `llmTiming.ts` + 單元測試
- [ ] T10.3 `AsciiProgress.svelte`
- [ ] T10.4 表單擴寫接線（`form.svelte.ts`、`JobFormView.svelte`）
- [ ] T10.5 分鏡橫幅接線（`storyboard.svelte.ts`、`StoryboardView.svelte`）
- [ ] T10.6 佇列改版（`QueueView.svelte`）
- [ ] T10.7 i18n 字串

## 測試清單（先寫，Vitest）

**純函式**
1. `asciiBar(0)` → 20 個空白；`asciiBar(1)` → 20 個 `=`；`asciiBar(0.5)` → `'='.repeat(9)+'>'+' '.repeat(10)`；`asciiBar(-1)`、`asciiBar(2)`、`asciiBar(NaN)` 不丟例外且長度恆為 22。
2. `estimateRatio(15_000, 30_000)` → 0.5；`estimateRatio(60_000, 30_000)` → 0.95；`estimateRatio(1, 0)` → 0。

**llmTiming**
3. 無紀錄 → GPU 30 000、CPU 90 000；記錄 6 筆 → 只取最後 5 筆平均；GPU/CPU 互不影響。
4. localStorage 內容為壞 JSON / `setItem` 丟例外 → 不丟錯，回預設值。

**元件**
5. `AsciiProgress` ratio 0.6 → `aria-valuenow=60`，文字包含 `[============>       ]`。
6. `JobFormView`：`expand_prompt` mock 為未 resolve 的 promise → 對應 segment 下出現 `progressbar`；假計時器前進 15 s（預估 30 s）→ `aria-valuenow=50`；前進到 60 s → 95 且文字含「超過預估」；resolve 後 `progressbar` 消失且 localStorage 多一筆紀錄。
7. `JobFormView`：多段時擴寫第 2 段 → 只有第 2 段下方有進度條。
8. `StoryboardView`：送出 `storyboard://progress` `{current:3,total:12}` → 出現 `aria-valuenow=25` 與 `3/12`；`phase:'error'` → 橫幅仍有 error class，條保留。
9. `QueueView`：既有測試（`views.test.ts` ~L219）改為驗證 `AsciiProgress` 的 `aria-valuenow`，並驗證同一行含 step 與「剩」字樣；不再存在 `.progress-fill`。

## 驗證

```powershell
npm --prefix ui run test -- --run --coverage
```

```powershell
npm --prefix ui run check
```

手動（fake 引擎，見 P7 驗證段）：佇列跑 fake-h3 任務看到條逐步前進；設定頁 LLM 路徑指向真 Gemma，按「AI 擴寫提示詞」兩次，第二次的預估秒數應接近第一次實際耗時；分鏡跑一次「展開分鏡」看到 `n/total · 本批` 更新。

## 完成定義（DoD）

- [ ] 測試 1～9 通過，既有測試全綠
- [ ] 沒有改動 `crates/`、`src-tauri/`、`ui/src/lib/bindings/`
- [ ] 進度條在 Windows 預設字型下對齊（等寬，空白不被壓縮）
- [ ] PROGRESS.md 附三個場景截圖
