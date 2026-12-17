# P5 — 任務佇列與持久化（`h3-runner`）

## 目標

實作 `JobManager`：FIFO 佇列、單一 GPU worker、任務狀態機（`01-architecture.md` 第 5 節）、設定與任務紀錄的持久化。

## 介面

```rust
pub struct JobManager { /* Arc 內部狀態 + worker task */ }

impl JobManager {
    pub fn new(runner: Arc<dyn EngineRunner>, store: Store, clock: Arc<dyn Clock>) -> (Self, broadcast::Receiver<ManagerEvent>);
    pub async fn enqueue(&self, settings: EngineSettings, spec: JobSpec) -> Result<JobId, EnqueueError>;
    pub async fn cancel(&self, id: JobId) -> Result<(), ManagerError>;
    pub async fn list(&self) -> Vec<JobSummary>;
    pub async fn get(&self, id: JobId) -> Option<JobDetail>;
    pub async fn log_tail(&self, id: JobId, n: usize) -> Vec<LogLine>;
    pub async fn delete(&self, id: JobId, delete_output: bool) -> Result<(), ManagerError>;
}

pub enum ManagerEvent {
    Updated(JobSummary),
    Progress { id: JobId, snapshot: ProgressSnapshot },
    Log { id: JobId, lines: Vec<LogLine> },   // 已批次（≤100 ms 或 ≥200 行就送出）
}

pub struct JobDetail {
    pub id: JobId, pub spec: JobSpec, pub settings_snapshot: EngineSettings,
    pub command_display: String, pub output_path: PathBuf,
    pub state: JobState, pub created_at, pub started_at, pub finished_at,
    pub exit_code: Option<i32>, pub failure: Option<String>, pub last_progress: Option<ProgressSnapshot>,
}
```

`Store` 負責：
- `settings.json` 讀寫
- `jobs/<id>/job.json`（`JobDetail`）與 `jobs/<id>/engine.log`（完整 Log，邊跑邊附加寫入）
- **原子寫入**：寫到 `*.tmp` → `flush` + `sync_all` → `rename` 覆蓋
- 讀到損毀的 JSON：該任務跳過並記錄警告，App 不崩潰；損毀檔改名為 `job.json.corrupt`

`JobId`：時間排序的字串，格式 `yyyyMMdd-HHmmss-xxxx`（4 碼隨機），兼作資料夾名稱。

## 任務

- [ ] T5.1 `JobState` 狀態機純函式 `transition(state, event) -> Result<JobState, InvalidTransition>`
- [ ] T5.2 `Store` 與原子寫入
- [ ] T5.3 `JobManager` worker 迴圈：取出 Queued → `build_command` → runner.start → 把 `RunnerEvent` 經 `parse_line` / `ProgressTracker` 轉成 `ManagerEvent` → `classify_exit` 決定終態
- [ ] T5.4 Log 批次器（時間或行數門檻）
- [ ] T5.5 啟動復原：Running → Failed("interrupted")；Queued → 保持 Queued，但佇列進入**暫停**狀態（不自動開始），等使用者按「繼續佇列」（`JobManager::resume()`）。UI 顯示「上次有未完成的佇列」。
- [ ] T5.6 Cancelled / Failed 時刪除不完整輸出檔

## 測試清單（先寫）

**狀態機**（純函式）
1. 合法轉移全部成功（表格測試）
2. 非法轉移（例如 Succeeded → Running、Cancelled → Running）回傳錯誤

**Store**（`tempfile`）
3. 設定存檔後重新讀取相同
4. 不存在的 `settings.json` → 回傳預設值
5. 寫入 `job.json` 中途模擬失敗（寫 tmp 後不 rename）→ 舊檔內容完整
6. 損毀的 `job.json` → `load_all` 略過並改名為 `.corrupt`
7. `engine.log` 附加寫入後可讀回最後 N 行

**JobManager**（`FakeRunner`）
8. enqueue 兩個任務 → 第一個 Running、第二個 Queued；第一個完成後第二個才 start（檢查 `FakeRunner` 的 start 呼叫順序與時間點）
9. 有 Error 的 spec → `enqueue` 回傳 `EnqueueError::Invalid(issues)`，不建立任務資料夾
10. 取消 Queued 任務 → 狀態 Cancelled，runner 從未對它呼叫 start
11. 取消 Running 任務 → 觸發 CancellationToken；收到 `Exited{cancelled:true}` 後狀態 Cancelled；下一個任務才開始
12. 執行中收到 Step 行 → 發出 `Progress` 事件，`last_progress` 更新
13. 1,000 行 Log 在 50 ms 內送入 → `Log` 事件數量 ≤ 10（驗證批次）
14. 成功結束 → Succeeded，`job.json` 有 `finished_at`、`exit_code: 0`
15. Exited 非 0 → Failed，`failure` 為最後的錯誤訊息
16. Failed / Cancelled → 不完整輸出檔已刪除；Succeeded → 輸出檔保留
17. 刪除 Running 任務 → 錯誤；刪除 Succeeded 任務且 `delete_output=true` → 資料夾與影片都刪除
18. 啟動復原：預先放一個 state=Running 的 `job.json` → 載入後為 Failed("interrupted")
18b. 啟動復原：預先放兩個 Queued 任務 → 載入後 `is_paused() == true`、runner 未被呼叫；`resume()` 後依建立時間順序執行

**端到端**（真的 `TokioEngineRunner` + fake-h3）
19. enqueue `t2va_ok` 腳本 → 最終 Succeeded，事件序列包含 Updated(Running)、Progress×N、Updated(Succeeded)

## 驗證

```powershell
cargo test -p h3-runner
```

## 完成定義（DoD）

- [ ] 測試 1～19 通過，`manager` 測試連續 5 次無偶發失敗
- [ ] 沒有使用真實時間 `sleep` 等待狀態（用事件或 `tokio::time::pause()`）
- [ ] `h3-runner` 覆蓋率 ≥ 80%
