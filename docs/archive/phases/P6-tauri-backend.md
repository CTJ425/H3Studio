# P6 — Tauri 後端命令與事件（`src-tauri`）

## 目標

把 `JobManager` 與 `h3-core` 包成 `01-architecture.md` 第 6 節定義的 IPC 命令與事件。這一層要**薄**：只做型別轉換、權限檢查、呼叫下層。

## 任務

- [ ] T6.1 `state.rs`：`AppState { manager: JobManager, store: Store, settings: RwLock<EngineSettings> }`；`setup` 時從 `app_data_dir()` 建立 Store、載入設定、建立 `TokioEngineRunner`
- [ ] T6.2 `commands.rs`：實作所有命令；錯誤統一轉成 `CommandError { code, message }`（可序列化，前端依 `code` 顯示）
- [ ] T6.3 `events.rs`：訂閱 `ManagerEvent` 廣播，轉成 `job://updated`、`job://progress`、`job://log`
- [ ] T6.4 `check_environment`：exe 存在 → 執行 `-h`（timeout 10 秒，經 runner 以 `CREATE_NO_WINDOW` 執行）→ 依 `02` 文件第 3 節檢查模型檔 → 查暫存碟剩餘空間（`fs4` 或 `windows` crate `GetDiskFreeSpaceExW`）→ 回傳 `EnvReport`
- [ ] T6.5 `estimate_memory`：以 `build_estimate_command` 啟動、收集全部輸出、`parse_memory_estimate`；timeout 120 秒
- [ ] T6.6 Asset scope：`save_settings` 與啟動時呼叫 `app.asset_protocol_scope().allow_directory(&output_dir, true)`
- [ ] T6.7 `reveal_in_explorer`：路徑正規化（`dunce::canonicalize`）後必須在 `output_dir` 底下，否則拒絕；以 `tauri-plugin-opener` 的 `reveal_item_in_dir` 開啟
- [ ] T6.8 `capabilities/default.json` 與 CSP，依 `01` 文件第 8 節
- [ ] T6.9 ts-rs 匯出所有 IPC 型別（`EnvReport`、`JobSummary`、`JobDetail`、`LogLine`、`CommandError`、事件 payload）
- [ ] T6.10 讓 `AppState` 可注入 `Arc<dyn EngineRunner>`，測試時換成 `FakeRunner`

## 測試清單（先寫）

使用 `tauri::test::mock_builder()` + `tauri::test::get_ipc_response`，`AppState` 注入 `FakeRunner` 與 `TempDir`。

1. `get_settings` 首次 → 預設值
2. `save_settings` 後 `get_settings` 相同，且設定檔已寫入
3. `validate_job` 傳入寬度 100 → 回傳含 `SizeNotMultipleOf32`
4. `preview_command` → 與 `h3_core::build_command(...).display` 一致
5. `enqueue_job` 合法 → 回傳 JobId；`list_jobs` 包含它
6. `enqueue_job` 不合法 → `CommandError { code: "invalid_job" }`
7. `FakeRunner` 推送 Step 行 → 前端收到 `job://progress`（用 `app.listen` 收事件驗證）
8. `cancel_job` → 收到 `job://updated` 狀態 Cancelled
9. `reveal_in_explorer` 傳入輸出目錄外的路徑（含 `..` 跳脫）→ 拒絕
10. `check_environment` 用 fake-h3 當 exe、假模型目錄 → 報告 exe OK、缺少的模型檔正確列出
11. `estimate_memory` 用 fake-h3 播放 `estimate_832x480x124` fixture → 回傳正確數值
12. `delete_job` Running 任務 → `CommandError { code: "job_running" }`
12b. `get_queue_state` 在有遺留 Queued 任務時回傳 `paused: true`；`resume_queue` 後 `FakeRunner` 收到 start
13. bindings 匯出後 `git diff --exit-code ui/src/lib/bindings` 無差異（由 `verify.ps1` 執行）

## 驗證

```powershell
cargo test -p h3-studio
```

```powershell
.\scripts\verify.ps1
```

## 完成定義（DoD）

- [ ] 測試 1～13 通過
- [ ] `commands.rs` 中沒有業務邏輯（驗證、組指令、解析都在 `h3-core` / `h3-runner`）
- [ ] capabilities 只包含實際使用的權限
- [ ] `src-tauri` 覆蓋率 ≥ 60%
