# P2 — 任務規格、驗證與指令組裝（`h3-core`）

## 目標

實作 `01-architecture.md` 第 4 節的資料模型與三個純函式：`normalize_frames`、`validate`、`build_command` / `build_estimate_command`。這是整個 App 最關鍵、也最容易測的部分，覆蓋率目標 ≥ 90%。

## 任務

- [ ] T2.1 `spec.rs`：`Mode`、`OutputFormat`、`RoughMode`、`Segment`、`LoraRef`、`JobSpec`、`EngineSettings`，全部 derive `Serialize`、`Deserialize`、`TS`、`Clone`、`Debug`、`PartialEq`；`JobSpec::default()` = T2VA、832×480、124 幀、`scheduler_points: None`、seed 42、rough 0、webm
- [ ] T2.2 `frames.rs`：`normalize_frames`、`frames_to_seconds`
- [ ] T2.3 `validate.rs`：`FsProbe` trait、`IssueCode` 列舉、`validate()`
- [ ] T2.4 `command.rs`：`CommandPlan`、`build_command`、`build_estimate_command`、`display` 字串的 PowerShell 引號處理
- [ ] T2.5 `bindings.rs`：測試 `export_bindings` 把 TS 型別輸出到 `ui/src/lib/bindings/`

## `IssueCode` 清單（每個都要有觸發與不觸發測試）

| Code | 嚴重度 | 條件 |
|---|---|---|
| `ExeNotFound` | Error | `exe_path` 不存在 |
| `ModelDirNotFound` | Error | `model_dir` 不存在 |
| `ModelFilesMissing` | Error | 所選模式的必要檔案缺少（清單來自 `02` 第 3 節；P0 前先用目錄名稱判斷） |
| `GpuNotSet` | Warning | `gpu_index` 為 None（多 GPU 機器可能選錯） |
| `OutputDirNotFound` | Error | |
| `TmpDirNotSet` | Warning | `weight_tmpdir` 為 None |
| `TmpDirLowSpace` | Warning | 暫存碟剩餘 < 40 GiB |
| `PromptEmpty` | Error | 提示詞去空白後為空 |
| `SegmentCountUnsupported` | Error | MVP 中 `segments.len() != 1` |
| `ModeUnsupported` | Error | MVP 中選 Ref2VA |
| `SizeNotMultipleOf32` | Error | 寬或高 |
| `SizeOutOfRange` | Error | 寬或高 < 32 或 > 4096 |
| `FramesWillBeAdjusted` | Warning | `normalize_frames(n) != n`（訊息含對齊後幀數與秒數） |
| `SchedulerPointsTooSmall` | Error | `Some(n)` 且 n < 2 |
| `KeyframeRequired` | Error | FL2VA 且 `keyframes` 為空 |
| `KeyframeNotFound` | Error | 任一關鍵幀 / 尾幀檔案不存在 |
| `LastImageNotAllowed` | Error | 非 FL2VA 卻設定 `last_image` |
| `LoraNotFound` | Error | |
| `LoraScaleOutOfRange` | Warning | scale 不在 -2.0～2.0 |
| `ReferenceAudioExperimental` | Warning | FL2VA 設定了 `reference_audio` |
| `RoughModeQuality` | Warning | rough ≥ 1（提示可能影響動作與聲音） |

## 測試清單（先寫，依序實作）

**frames**
1. `normalize_frames` 表格測試：1→22、22→22、23→39、120→124、124→124、344→345、345→345、400→345、0→22
2. proptest：任意 `n` 的結果 `r` 滿足 `(r - 5) % 17 == 0`、`22 <= r <= 345`、`n <= 345 ⇒ r >= n`
3. `frames_to_seconds(124)` ≈ 5.1667

**validate**（用 `FakeFs`）
4. 預設合法 spec + 齊全的假檔案系統 → 沒有 Error
5. 上表每個 `IssueCode` 各一個觸發測試（`rstest` 參數化）
6. 多個錯誤同時存在時全部回報，且 `field` 指向正確欄位（前端要用來標紅）

**command**（`insta` 快照）
7. 預設 T2VA → 參數順序固定為：`-t t2va -p <prompt> -s W,H -f N -r seed -m dir -o out [-g N] [-l N] [--rough-mode N] [--ram-budget] [--vram-budget] [--kv-cache-mib] [--lora .. --lora-scale ..]...`
8. `scheduler_points: None` → 不輸出 `-l`
9. `rough_mode` 為 0 → 不輸出 `--rough-mode`；預算為 0 → 不輸出預算參數
10. FL2VA + 首幀 + 尾幀 → 包含 `-t fl2va -i first --last-image last`
11. 兩個 LoRA → `--lora a --lora-scale 1 --lora b --lora-scale 0.8`（寫法依 P0 T0.14 結論調整）
12. `weight_tmpdir` 有值 → `env` 包含 `H3_WEIGHT_TMPDIR`
13. 幀數 120 → 實際送出 `-f 124`
14. 提示詞含中文、雙引號、反引號、`$`、換行 → `args` 原樣保留（不做跳脫）；`display` 在 PowerShell 中貼上可正確執行（單引號包住，內部單引號重複兩次）
15. `output_stem: None` + 固定時間 → 檔名 `h3_20261204-153000_42.webm`
16. `output_format: Mkv` → 副檔名 `.mkv`
17. 有 Error 時 `build_command` 回傳 `Err(issues)`，只有 Warning 時回傳 `Ok`
18. `build_estimate_command` → 有 `--estimate-memory`，沒有 `-o`，其餘尺寸 / 幀數 / 模式 / GPU / 預算參數相同

**bindings**
19. `export_bindings` 產出 `JobSpec.ts` 等檔案，內容可被 `svelte-check` 編譯

## 驗證

```powershell
cargo test -p h3-core
```

```powershell
.\scripts\verify.ps1 -Coverage
```

## 完成定義（DoD）

- [ ] 測試清單 1～19 全部實作並通過
- [ ] `h3-core` 行覆蓋率 ≥ 90%
- [ ] 快照檔已 commit，且人工比對過與 `02-h3-cli-reference.md` 一致
- [ ] `h3-core` 沒有任何 I/O、async 或 Tauri 依賴（`cargo tree -p h3-core` 確認）
