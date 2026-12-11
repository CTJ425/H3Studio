# P8 — 真引擎整合與 B580 實機驗收

## 目標

用真的 h3-ncnn-vulkan 與模型，在 Intel Arc B580 上驗證整個 App，並留下效能紀錄。

## 前置

- P0 有模型任務已完成（模型、LoRA、B580 的 `-g` 編號已知）
- P1～P7 DoD 全部完成

## 任務

- [ ] T8.1 `crates/h3-runner/tests/real_engine.rs`：所有測試標 `#[ignore]`，且開頭檢查 `H3_E2E == "1"`，否則直接 return；設定從環境變數讀取：`H3_EXE`、`H3_MODEL_DIR`、`H3_GPU`、`H3_WEIGHT_TMPDIR`、`H3_OUT_DIR`、`H3_LORA_4STEP`（選用）
- [ ] T8.2 真引擎輸出與 P0 fixture 若有差異（例如引擎升級），更新 fixture 與快照，記錄在 PROGRESS.md
- [ ] T8.3 依 `04-verification.md` 第 3 節逐項實機驗收，填寫效能紀錄表
- [ ] T8.4 根據實測調整預設值：`JobSpec::default()` 的解析度 / 幀數、LoRA 建議步數、`B580_USABLE_VRAM_MIB`、ETA 平均視窗；每次調整都要有對應的測試更新

## 測試清單（`real_engine.rs`，先寫）

1. `help_runs`：`-h` 結束碼與 P0 記錄一致
2. `estimate_memory_matches_fixture_shape`：`--estimate-memory` 輸出可被 `parse_memory_estimate` 解析
3. `t2va_minimal`：640×352、22 幀、`-l 3` → Succeeded、輸出檔 > 0 bytes、進度事件 total = 2
4. `fl2va_minimal`：同上，加首幀圖片（測試資料 `tests/data/first_640x352.png`）
5. `cancel_releases_process`：啟動 832×480 × 124 幀，收到第一個 Step 後取消 → 10 秒內結束，PID 不存在
6. `manager_end_to_end`：`JobManager` + `TokioEngineRunner` 跑 `t2va_minimal`，事件序列完整

## 執行

```powershell
$env:H3_E2E = '1'; $env:H3_EXE = 'D:\h3\h3-ncnn-vulkan\h3-ncnn-vulkan.exe'; $env:H3_MODEL_DIR = 'D:\h3\h3-ncnn-vulkan\models\h3'; $env:H3_GPU = '0'; $env:H3_WEIGHT_TMPDIR = 'D:\h3\tmp'; $env:H3_OUT_DIR = 'D:\h3\out'; cargo test -p h3-runner --test real_engine -- --ignored --test-threads=1 --nocapture
```

（路徑與 GPU 編號換成 P0 實測值。）

## 完成定義（DoD）

- [ ] `real_engine` 測試 1～6 通過
- [ ] `04-verification.md` A1～A15 全部通過，或失敗項目已開 issue 並寫入 PROGRESS.md「已知問題」
- [ ] 效能紀錄表已填寫
- [ ] `verify.ps1` 仍全綠
