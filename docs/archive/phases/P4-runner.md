# P4 — 子行程執行器（`h3-runner`）

## 目標

可靠地啟動 h3-ncnn-vulkan、即時串流輸出、隨時取消，並保證 GUI 當掉時子行程一定會被結束。全部用 fake-h3 測試，不需要 GPU。

## 介面

```rust
#[async_trait]
pub trait EngineRunner: Send + Sync {
    async fn start(&self, plan: CommandPlan) -> Result<RunHandle, RunnerError>;
}

pub struct RunHandle {
    pub events: mpsc::Receiver<RunnerEvent>,
    pub cancel: CancellationToken,
}

pub enum RunnerEvent {
    Line { stream: Stream, text: String, at: SystemTime },   // 已經過 LineSplitter
    Exited { code: Option<i32>, cancelled: bool, duration: Duration },
}

pub struct TokioEngineRunner { /* 持有 Job Object */ }
```

## 實作要點

- 使用 `tokio::process::Command`：`stdin(null)`、`stdout(piped)`、`stderr(piped)`、`kill_on_drop(true)`、`creation_flags(CREATE_NO_WINDOW = 0x0800_0000)`
- 參數一律用 `.args(plan.args)`，**不經過 shell**
- 啟動後立即把行程加入 Job Object（`win32job` crate，`JobObjectLimitKillOnJobClose`）；Job Object 由 `TokioEngineRunner` 持有，整個 App 共用一個，App 結束時 handle 關閉，作業系統會結束 job 內所有行程
- stdout 與 stderr 各自一個 task 讀取，用 `h3_core::LineSplitter` 切行後送進同一個 `mpsc` channel（容量 1024）；channel 滿時**不可阻塞讀取**，改為丟棄最舊的 `Line` 並記一筆 `"[log dropped N lines]"`，避免子行程因管線寫滿而卡住
- 取消：`cancel.cancelled()` 觸發 → `child.start_kill()` → 等待 `child.wait()`；超過 10 秒仍未結束就回報錯誤
- `Exited` 一定是最後一個事件，且一定會送出（包含取消與錯誤情況）
- 非 Windows 平台：Job Object 部分以 `cfg(windows)` 隔離，其他平台編譯可過即可（no-op）

## fake-h3

依 `03-tdd-strategy.md` 第 3 節實作 `src/bin/fake-h3.rs`，並新增 `scripts/fixture-to-fake.ps1`：把 P0 的 `run_*.stdout.txt` / `stderr.txt` 轉成 fake 腳本（每行加 `out:` / `err:` 前綴，行間插入 `sleep:50`）。

腳本範例 `fake-scripts/t2va_ok.script`：

```text
out:loading model ...
cr:step 1/4
sleep:100
cr:step 2/4
sleep:100
cr:step 3/4
sleep:100
cr:step 4/4
touch:${OUTPUT}
exit:0
```

（`${OUTPUT}` 由 fake-h3 從自己收到的 `-o` 參數取代。實際內容以 P0 fixture 轉換結果為準。）

## 任務

- [ ] T4.1 fake-h3 腳本直譯器 + 自身單元測試
- [ ] T4.2 `TokioEngineRunner::start`
- [ ] T4.3 取消流程
- [ ] T4.4 Job Object 綁定
- [ ] T4.5 `scripts/fixture-to-fake.ps1` 與從 real fixture 轉出的腳本
- [ ] T4.6 `FakeRunner`（記憶體內實作，給 P5 / P6 用）：測試可以手動 `push_line()`、`finish(code)`

## 測試清單（先寫，`tests/runner_fake.rs`）

1. `t2va_ok.script` → 收到所有行（順序正確）、最後是 `Exited { code: Some(0), cancelled: false }`、輸出檔存在
2. `exit:3` → `Exited { code: Some(3) }`
3. stdout 與 stderr 交錯 → 兩者都收到，`stream` 標記正確
4. `cr:` 行 → 每次 `\r` 刷新都成為獨立的 `Line`
5. `FAKE_H3_ECHO_ARGS=1` + 提示詞 `一隻在雪地奔跑的紅狐狸 "quoted" $x` 時 → fake-h3 回報的 argv 與送出的完全相同
6. `FAKE_H3_ECHO_ENV=H3_WEIGHT_TMPDIR` → 印出設定值
7. `hang_forever.script`（`sleep:600000`）+ 200 ms 後取消 → 2 秒內收到 `Exited { cancelled: true }`
8. 取消後 `tasklist` 中沒有該 PID（用 `sysinfo` crate 或 `OpenProcess` 檢查）
9. `FAKE_H3_SPAWN_CHILD=1` + 卸除（drop）`TokioEngineRunner` → 子行程與孫行程都結束（驗證 Job Object）
10. 單獨測試：在子測試行程中啟動 fake-h3 後以 `std::process::exit` 結束該測試行程 → fake-h3 也結束（模擬 GUI 當掉；用一個 helper bin 或 `#[test]` 自己 re-exec 自己實作）
11. 輸出 20 萬行的腳本 → 不死結、不超過 channel 容量卡住，完成時間 < 10 秒
12. exe 路徑不存在 → `start` 回傳 `Err(RunnerError::Spawn)`，不 panic
13. 每次執行 `Exited` 都恰好出現一次且在最後

## 驗證

```powershell
cargo test -p h3-runner --test runner_fake
```

手動：執行測試 9、10 時開著工作管理員，確認沒有殘留 `fake-h3.exe`。

## 完成定義（DoD）

- [ ] 測試 1～13 通過，連續執行 5 次無偶發失敗（`for ($i=0;$i -lt 5;$i++){ cargo test -p h3-runner --test runner_fake }`）
- [ ] `h3-runner` 覆蓋率 ≥ 80%
- [ ] 沒有 `unwrap()` 出現在非測試程式碼中處理行程 I/O 的路徑
