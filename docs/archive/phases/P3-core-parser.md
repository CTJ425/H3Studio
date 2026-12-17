# P3 — 輸出解析與進度追蹤（`h3-core`）

## 目標

把 h3-ncnn-vulkan 的 stdout / stderr 轉成結構化事件，算出進度與預估剩餘時間，並解析 `--estimate-memory` 結果。

> **解析規則以 P0 的 real fixture 為準。** 若 P0 尚未完成，先用 synthetic fixture，測試加上 `// PROVISIONAL` 註記（見 `03-tdd-strategy.md` 第 4 節）。

## 資料模型

```rust
pub enum EngineEvent {
    Stage { name: String },                              // 例如載入權重、DiT、VAE 解碼
    Step { current: u32, total: u32, secs_per_step: Option<f32> },
    Device { name: String },                             // 引擎印出的 Vulkan 裝置名稱
    OutputWritten { path: String },
    Warning { message: String },
    Error { kind: ErrorKind, message: String },
    Text(String),                                        // 無法分類的一般輸出
}
pub enum ErrorKind { ModelMissing, OutOfMemory, InvalidArgument, Vulkan, Io, Unknown }

pub struct LineSplitter { /* 吃位元組塊，吐出完整行；\r 與 \n 都視為行結尾；保留不完整尾段 */ }

pub struct ProgressSnapshot { pub stage: Option<String>, pub step: u32, pub total: u32, pub elapsed_ms: u64, pub eta_ms: Option<u64> }
pub struct ProgressTracker<C: Clock> { /* ... */ }

pub struct MemoryEstimate { pub ram_mib: u32, pub vram_mib: u32, pub exceeds_b580: bool, pub raw: String }
```

## 任務

- [ ] T3.1 `LineSplitter`：處理 `\r\n`、單獨 `\r`（進度條原地刷新）、單獨 `\n`、跨區塊的半行、UTF-8 多位元組字元被切在兩個區塊之間、非 UTF-8 位元組（lossy 解碼）
- [ ] T3.2 `parse_line`：依 P0 fixture 定義的模式辨識事件（用 `regex` crate，模式集中定義為常數並附上 fixture 中的範例行）
- [ ] T3.3 `ProgressTracker`：ETA = 最近 N 步（預設 3）平均每步時間 × 剩餘步數；第一步完成前 ETA 為 None；切換到 VAE 等非步進階段時保留最後的步數
- [ ] T3.4 `parse_memory_estimate`
- [ ] T3.5 `classify_exit(code, events, output_exists) -> JobOutcome`：結合結束碼、最後的 Error 事件與輸出檔是否存在，判定成功或失敗原因

## 測試清單（先寫）

**LineSplitter**
1. `"a\nb\n"` → `["a","b"]`
2. `"a\r\nb"` 再 `finish()` → `["a","b"]`
3. `"step 1\rstep 2\r"` → `["step 1","step 2"]`
4. 區塊 `"ab"`、`"c\n"` → `["abc"]`
5. 中文「狐」的 3 個位元組分在兩個區塊 → 正確還原
6. 非法 UTF-8 → 以 `U+FFFD` 取代，不 panic
7. 單行超過 64 KiB → 截斷並附上 `…[truncated]`，不無限增長記憶體

**parse_line**（每個 real fixture 一個快照測試）
8. `run_t2va_small` 整檔解析 → 快照；`Step` 事件的 `total` 等於實際 forward 次數
9. `run_fl2va_small` 整檔解析 → 快照
10. `err_missing_model` → 至少一個 `Error { kind: ModelMissing }`
11. `err_bad_gpu` → `Error { kind: Vulkan }` 或 `InvalidArgument`（依實測）
12. `help` 不產生 `Error` 事件
13. 空行 → `Text("")` 或被忽略（擇一並寫明）

**ProgressTracker**（假時鐘）
14. 尚未有 Step → `eta_ms: None`
15. 每步固定 10 秒、共 4 步、完成第 1 步 → ETA 30 秒
16. 步速變化時只取最近 3 步平均
17. 收到 `Stage("VAE…")` 後 `stage` 更新，`step` 保持不變

**memory**
18. `estimate_832x480x124` → `vram_mib` 與 README 表格同量級（±50%），`exceeds_b580 == false`
19. `estimate_1280x736x243` → `exceeds_b580 == true`
20. 無法解析的輸出 → `Err(ParseError)`，不 panic

**classify_exit**
21. 結束碼 0 + 輸出檔存在 → `Succeeded`
22. 結束碼 0 + 輸出檔不存在 → `Failed(OutputMissing)`
23. 結束碼 ≠ 0 + 有 `Error` 事件 → `Failed` 並帶最後一個錯誤訊息
24. 結束碼 ≠ 0 + 沒有 `Error` 事件 → `Failed(ExitCode(n))`

## 驗證

```powershell
cargo test -p h3-core
```

```powershell
cargo insta review
```

## 完成定義（DoD）

- [ ] 測試 1～24 通過
- [ ] 所有 `PROVISIONAL` 註記已移除（若 P0 已完成）
- [ ] 正規表示式每一條都有附 fixture 範例行的註解
- [ ] `h3-core` 覆蓋率仍 ≥ 90%
