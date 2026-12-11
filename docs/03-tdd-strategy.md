# 03 — TDD 策略

## 1. 流程規則

每一個行為（behavior）都要走完一輪：

1. **Red**：先寫一個描述行為的測試，執行並確認它**因為正確的原因失敗**（例如「函式不存在」或「斷言不符」，不能是語法錯誤）。
2. **Green**：寫最少的程式碼讓測試通過。不要順便實作還沒有測試的功能。
3. **Refactor**：測試保持全綠，整理命名、去除重複。
4. 一個 Phase 內可以多次小 commit，建議訊息格式：`test(core): ...`（Red）、`feat(core): ...`（Green）、`refactor(core): ...`。

每個 Phase 檔案的「測試清單」就是待辦的 Red 測試，**依清單順序實作**。清單沒涵蓋但實作時發現的邊界情況，先補測試再改程式，並把新增的測試名稱加回該 Phase 檔案。

## 2. 測試金字塔

```text
            ┌─────────────────────────┐
            │  實機驗收（手動，P8）      │   B580 + 真模型，檢查清單 + 計時紀錄
            ├─────────────────────────┤
            │  真引擎測試（#[ignore]）   │   H3_E2E=1 才跑，用最小參數
            ├─────────────────────────┤
            │  整合測試                 │   h3-runner + fake-h3、Tauri mock runtime、
            │                          │   前端 mockIPC
            ├─────────────────────────┤
            │  單元測試（最多）          │   h3-core 純函式、前端 store / util
            └─────────────────────────┘
```

| 層級 | 工具 | 執行時間目標 | 何時跑 |
|---|---|---|---|
| Rust 單元 | `cargo test`、`rstest`（參數化）、`insta`（快照，需使用者同意安裝 `cargo install cargo-insta` 以審閱快照）、`proptest`（性質測試） | 全部 < 10 秒 | 每次存檔 / 每個 TDD 循環 |
| Rust 整合 | `cargo test`、`tokio::test`、fake-h3 | 全部 < 60 秒 | 每次 commit 前（`verify.ps1`） |
| Tauri 後端 | `tauri::test::mock_builder()` + `get_ipc_response` | < 30 秒 | `verify.ps1` |
| 前端 | Vitest + `@testing-library/svelte` + `@tauri-apps/api/mocks`（`mockIPC`） | < 30 秒 | `verify.ps1` |
| 真引擎 | `cargo test -p h3-runner --test real_engine -- --ignored`，需 `H3_E2E=1` | 數分鐘 | P0、P8、引擎升級時 |
| 實機驗收 | `04-verification.md` 檢查清單 | 數小時 | P8、發佈前 |

## 3. 測試替身：fake-h3

`crates/h3-runner/src/bin/fake-h3.rs` 是 `h3-runner` crate 裡的一個 bin target，**模擬 h3-ncnn-vulkan 的行程行為**，讓 runner 與 manager 的測試不需要 GPU。

行為由環境變數控制（測試中設定在 `CommandPlan.env`）：

| 環境變數 | 作用 |
|---|---|
| `FAKE_H3_SCRIPT` | 腳本檔路徑，逐行重播。格式：`out:<text>`、`err:<text>`、`cr:<text>`（以 `\r` 結尾不換行）、`sleep:<ms>`、`touch:<path>`（建立輸出檔）、`exit:<code>` |
| `FAKE_H3_IGNORE_TERMINATE` | 不適用於 Windows（TerminateProcess 無法攔截），僅保留給未來跨平台 |
| `FAKE_H3_SPAWN_CHILD=1` | 再啟動一個子行程並等待，用來驗證 Job Object 會連帶結束孫行程 |
| `FAKE_H3_ECHO_ARGS=1` | 把收到的 argv 以 JSON 印到 stdout 第一行，用來驗證參數傳遞（特別是中文、空白、引號） |
| `FAKE_H3_ECHO_ENV=<NAME>` | 印出指定環境變數值，用來驗證 `H3_WEIGHT_TMPDIR` 有傳進去 |

fake-h3 的腳本內容**優先由 P0 的真實 fixture 轉換**而來（`scripts/fixture-to-fake.ps1`，P4 實作），保證替身與真引擎輸出一致。

測試取得 fake-h3 路徑：
- `h3-runner` 的整合測試（`crates/h3-runner/tests/*.rs`）直接用 `env!("CARGO_BIN_EXE_fake-h3")`，Cargo 會在跑測試前自動建置它。
- `src-tauri` 的測試與 `tauri dev` 手動測試，用 `target\debug\fake-h3.exe`（先執行 `cargo build -p h3-runner --bin fake-h3`），在設定頁把 exe 路徑指向它即可。
- fake-h3 不會被打包進正式安裝檔（Tauri 只打包 `h3-studio` 本身）。

## 4. Fixture 規範

| 目錄 | 內容 | 規則 |
|---|---|---|
| `crates/h3-core/tests/fixtures/real/` | P0 從真引擎擷取的原始輸出 | **不得手動修改**；檔頭不加註解，另存同名 `.meta.md` 記錄擷取指令、日期、引擎版本、驅動版本 |
| `crates/h3-core/tests/fixtures/synthetic/` | 手寫的邊界案例（空行、截斷行、亂碼、超長行） | 檔名描述用途，例如 `progress_cr_mixed.txt` |
| `crates/h3-runner/fake-scripts/` | fake-h3 腳本 | 從 real fixture 轉換，或手寫特殊情境（例如 `hang_forever.script`） |

在 P0 拿到真實輸出之前，P3 可先用 synthetic fixture 開發，但要把相關測試標上 `// PROVISIONAL: replace with real fixture after P0`，P0 補齊後必須回頭替換並移除註記。

## 5. 各類程式的測試手法

| 對象 | 手法 |
|---|---|
| `normalize_frames`、尺寸檢查 | `rstest` 表格測試 + `proptest`（性質：結果一定是 17n+5、一定 ≥ 輸入或等於上限、一定在範圍內） |
| `build_command` | `insta` 快照測試（`assert_yaml_snapshot!(plan)`），快照檔要 commit；新增參數時更新快照並人工審閱 diff |
| `validate` | 每個 `IssueCode` 至少一個觸發測試 + 一個不觸發測試；用 `FakeFs` 實作 `FsProbe` |
| `parse_line` | 對每個 real fixture 整檔解析，快照測試事件序列；另加 synthetic 邊界案例 |
| `ProgressTracker` | 注入假時鐘（`trait Clock`），驗證 ETA 計算 |
| `TokioEngineRunner` | fake-h3 整合測試：正常結束、非零結束、取消、輸出含 `\r`、中文參數、stderr 大量輸出不阻塞 |
| `JobManager` | 用 `FakeRunner`（記憶體內實作 `EngineRunner`，可手動控制事件）測狀態機與佇列；另用 fake-h3 跑一個端到端情境 |
| `Store`（持久化） | `tempfile::TempDir`；驗證原子寫入（寫入中途失敗時舊檔仍完整）、損毀 JSON 的處理 |
| Tauri 命令 | `tauri::test::mock_builder()` 建立 app，注入 `FakeRunner`，呼叫命令驗證回傳與事件 |
| Svelte 元件 | `@testing-library/svelte` 渲染，`mockIPC` 回傳假資料，驗證使用者看得到的文字與互動；不測實作細節 |
| ts 型別同步 | 測試執行 `cargo test -p h3-core export_bindings` 後，`git diff --exit-code ui/src/lib/bindings` 必須無差異 |

## 6. 不測什麼

- 不測第三方函式庫本身（Tauri、tokio、Svelte）
- 不對 CSS 視覺做快照
- 真引擎的生成品質不做自動化判斷（交給 P8 人工驗收）

## 7. 覆蓋率

使用 `cargo-llvm-cov`（需使用者同意安裝：`cargo install cargo-llvm-cov`）與 Vitest 的 `--coverage`（`@vitest/coverage-v8`）。

| 範圍 | 行覆蓋率門檻 |
|---|---|
| `h3-core` | ≥ 90% |
| `h3-runner` | ≥ 80% |
| `src-tauri` | ≥ 60% |
| `ui/src` | ≥ 70% |

覆蓋率是下限，不是目標；不要為了衝數字寫沒有斷言的測試。
