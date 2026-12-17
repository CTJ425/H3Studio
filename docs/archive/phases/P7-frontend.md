# P7 — 前端介面（`ui/`）

## 目標

用 Svelte 5 + TypeScript 完成所有 MVP 畫面。所有對後端的呼叫集中在 `src/lib/api/`，元件測試用 `mockIPC` 模擬後端。

## 畫面

| 畫面 | 內容 |
|---|---|
| 版面 | 左側導覽：生成 / 佇列 / 歷史 / 設定；頂部狀態列：目前 GPU 任務、環境狀態燈號 |
| 設定 `SettingsView` | exe 路徑、模型目錄、GPU 編號、暫存目錄、輸出目錄（皆有「瀏覽…」用 dialog plugin）、RAM / VRAM 預算；「檢查環境」按鈕顯示 `EnvReport`；首次啟動若設定不完整自動導向此頁 |
| 生成 `JobFormView` | 模式（T2VA / FL2VA）；提示詞（多行）；寬高（含常用預設：640×352、832×480、1280×736）；幀數 + 對齊後秒數提示；步數（自動 / 自訂，顯示 forward 次數）；seed + 骰子按鈕；FL2VA 首幀 / 尾幀（拖放或瀏覽，顯示縮圖）；LoRA 清單（新增、移除、強度、套用建議步數）；進階：rough mode、kv cache、參考音訊、輸出格式；「估算記憶體」、「預覽指令」（可複製）、「加入佇列」 |
| 佇列 `QueueView` | 執行中任務：進度條、第幾步 / 共幾步、已用時間、ETA、目前階段、取消按鈕；排隊中任務清單（可取消）|
| 任務詳情 `JobDetailView` | 參數摘要、完整指令、Log 面板（虛擬捲動，最多保留 5,000 行，自動捲動可暫停）、完成後 `<video controls>` 播放（`convertFileSrc`）、開啟資料夾、載入參數到表單、刪除 |
| 歷史 `HistoryView` | 卡片或表格：縮圖（`<video preload="metadata">`）、提示詞前 60 字、解析度、狀態、耗時、日期；篩選狀態 |

`.mkv` 任務不嵌入播放器，只顯示「用預設播放器開啟」。

## 任務

- [ ] T7.1 `src/lib/api/`：每個 IPC 命令一個型別安全的函式（使用 `bindings/` 型別），事件訂閱 helper `onJobUpdated` 等
- [ ] T7.2 `src/lib/stores/`：`settings`、`jobs`（以事件即時更新，啟動時 `list_jobs` 初始化）、`form`（表單狀態 + debounce 300 ms 呼叫 `validate_job`）
- [ ] T7.3 各畫面元件
- [ ] T7.4 錯誤顯示：`ValidationIssue` 依 `field` 顯示在欄位旁；Warning 黃色、Error 紅色；`CommandError` 以 toast 顯示
- [ ] T7.5 純函式工具：`formatDuration`、`formatEta`、`framesToSeconds`（與 Rust 結果一致）、`shortenPrompt`
- [ ] T7.6 UI 文字集中在 `src/lib/i18n/zh-TW.ts`

## 測試清單（先寫，Vitest）

**工具函式**
1. `formatDuration(3_725_000)` → `"1:02:05"`；`formatEta(null)` → `"計算中…"`
2. `framesToSeconds(124)` → `"5.17"`

**stores**（`mockIPC`）
3. `jobs` store 收到 `job://updated` → 對應任務狀態更新，未知 id 會新增
4. `form` store 修改寬度 → 300 ms 後只呼叫一次 `validate_job`（假計時器）
5. `jobs` store 的 Log 超過 5,000 行 → 只保留最新 5,000 行

**元件**（`@testing-library/svelte`）
6. `JobFormView`：寬度輸入 100 且後端回傳 `SizeNotMultipleOf32` → 欄位旁出現錯誤文字，「加入佇列」停用
7. `JobFormView`：幀數 120 → 顯示「124 幀（5.17 秒）」
8. `JobFormView`：切換到 FL2VA 且未選首幀 → 「加入佇列」停用
9. `JobFormView`：按「預覽指令」→ 顯示後端回傳字串，按「複製」呼叫 clipboard
10. `JobFormView`：套用 LoRA 建議步數 → 步數欄位變成對應值
11. `QueueView`：Running 任務 + progress 事件 → 進度條 `aria-valuenow` 正確；按取消 → 呼叫 `cancel_job`
12. `JobDetailView`：Succeeded 的 webm 任務 → 有 `<video>` 且 `src` 為 `convertFileSrc` 結果；mkv 任務 → 沒有 `<video>`，有「用預設播放器開啟」
13. `JobDetailView`：按「載入參數」→ 導到生成頁且表單值等於該任務 spec
14. `SettingsView`：`check_environment` 回傳缺模型檔 → 顯示缺少的模式與檔案
15. `App`：設定不完整 → 預設顯示設定頁

## 驗證

```powershell
npm --prefix ui run test -- --run --coverage
```

```powershell
cargo build -p h3-runner --bin fake-h3; .\ui\node_modules\.bin\tauri.cmd dev
```

在 App 設定頁把 exe 路徑指向 `target\debug\fake-h3.exe`，模型目錄指向 `crates\h3-runner\fake-scripts\fake-models`（P7 建立的假模型目錄結構），走完 `04-verification.md` 第 4 節 UI 檢查清單。

> fake-h3 要能在沒有 `FAKE_H3_SCRIPT` 時使用預設腳本（依 `-t` 與 `--estimate-memory` 選擇內建腳本），並在 `touch` 時複製 `fake-scripts/sample.webm`（一個數秒、有聲音的小檔，由 agent 用 ffmpeg 產生，或請使用者提供）到 `-o` 路徑，讓播放器可以實際播放。

## 完成定義（DoD）

- [ ] 測試 1～15 通過，前端覆蓋率 ≥ 70%
- [ ] UI 檢查清單全部通過，PROGRESS.md 附上生成頁、佇列頁、詳情頁截圖
- [ ] 元件中沒有直接呼叫 `invoke`（只透過 `src/lib/api/`）
