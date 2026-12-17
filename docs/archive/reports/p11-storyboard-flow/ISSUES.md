# P11 簡化分鏡流程：E2E 發現的問題與根因（交接用）

> 日期：2026-12-08 · 硬體：Intel Arc B580（11.9 GB）、RAM 64 GB · ComfyUI 方案 B（wildersa OmniXPU，`127.0.0.1:7821`）
> 規格：`docs/phases/P11-storyboard-simplified.md` · 證據：`docs/reports/p11-storyboard-flow/evidence/`
> 狀態：**使用者已要求全面停止產生**。下列問題都尚未修正（#3、#5 除外），程式改動未提交。

## 給調查者的規則

- **不要在使用者的影片還在算的時候改 `crates/`、`src-tauri/` 或重產 bindings**：`tauri dev` 會重建並重啟 App，正在跑的任務會被中斷。
- 送 GPU 任務前先確認佇列是空的（`list_jobs` 沒有 Queued/Running）；E2E 先手動啟動 ComfyUI 方案 B，不要依賴自動啟動。
- 本機沒有 `git`；改動狀態請直接比對檔案。
- 綁定檔請用 `scripts/gen-bindings.ps1`（單純 `cargo test` 會寫到 `crates/*/bindings/`，不是 UI 用的那份）。
- 建置測試建議 `CARGO_TARGET_DIR=target\p10-test`，避開 `tauri dev` 的 target。

## 已確認可用（不需調查）

| 項目 | 結果 |
|---|---|
| Rust 測試（h3-core 11 個 P11、h3-runner 4 個角色區塊，整個 workspace） | 全綠 |
| 前端 vitest 12 檔 94 測試、svelte-check | 全綠，0 錯誤 0 警告 |
| ① 匯入 .md → 大綱／角色、辨識角色 | ✅ |
| ② 一鍵產生腳本（4 鏡、全部 Cut、英文不空、橫幅顯示步驟 1/3→3/3） | ✅ 約 65 秒 |
| 結構化角色設定 → 英文逐角色一行 | ✅ 小貓正確畫成橘色虎斑貓（P10 曾被畫成狗） |
| 改中文 → 「英文已過期／預覽已過期」、依中文重寫英文、重產預覽、換一張 | ✅ |
| 預覽圖 = 成片第一幀 | ✅ 已完成的 3 鏡平均像素差 5.58／3.19／4.50（門檻 < 8） |

LTX 預覽與提示詞的內容核對：`evidence/ltx-previews.png`（四鏡依序：追蝴蝶、爬樹枝、發現小貓、並肩坐）；第 3 鏡的「葉堆」沒有畫出，其餘吻合。

---

## 問題一覽

| # | 嚴重度 | 問題 | 狀態 |
|---|---|---|---|
| 1 | 🔴 高 | LTX 由預覽起算（I2V / Fl2va）的成片每鏡 15–31 分鐘，正常 T2V 約 4 分鐘 | 未修，根因見下（部分為假設） |
| 2 | 🟠 中 | LTX 預覽每張約 100 秒，規格目標 60 秒；其中約 45 秒是無用的空白 negative 編碼 | 未修，根因已確認 |
| 3 | 🟢 | 每張預覽後都釋放顯存，模型每張重載（150–167 秒/張） | **已修**：改成整批結束才釋放 |
| 4 | 🟠 中 | 新的 `preview_seed` 超過 JS 安全整數（2^53），存檔後被四捨五入 | 未修 |
| 5 | 🟢 | E2E 腳本在鏡頭之間誤判「產出已結束」 | **已修** |
| 6 | 🟡 低 | T11.0 量測腳本的 MiniMax I2V 失敗 | 量測腳本問題，產品流程無此問題 |
| 7 | 🟡 低 | MiniMax 的完整 P11 流程（預覽→I2V 成片）尚未真機驗證 | 未跑 |

---

## #1 LTX I2V 成片極慢（最優先）

### 現象

今天所有 LTX 121/241 幀成功任務的「每步取樣時間」（8 步蒸餾）：

| Job | 模式 | 幀數 | 總時間 | 每步 | 備註 |
|---|---|---|---|---|---|
| 20261208-100407-1993 | T2va | 241 | 388 s | 7.2 s | |
| 20261208-102116-ba0e | T2va | 241 | 436 s | 8.9 s | |
| 20261208-104313-66d8 | T2va | 121 | 341 s | 6.9 s | |
| 20261208-104854-2e60 | T2va | 121 | 263 s | 6.9 s | |
| **20261208-105318-e9d5** | T2va | 121 | **956 s** | **95.7 s** | T2V 也慢過一次 |
| 20261208-110917-0bac | T2va | 121 | 253 s | 6.8 s | |
| 20261208-120419-1d1b … 121711-04d7（4 個） | T2va | 121 | 245–274 s | ~7 s | P10 分鏡批次 |
| **20261208-152204-ade3** | **Fl2va** | 121 | **927 s** | **86.6 s** | P11 第 1 鏡 |
| **20261208-153733-3322** | **Fl2va** | 121 | **987 s** | **92.7 s** | P11 第 2 鏡 |
| **20261208-155400-0d9b** | **Fl2va** | 121 | **1863 s** | **226.8 s** | P11 第 3 鏡（越來越慢） |
| 20261208-162503-50a9 | Fl2va | 121 | — | — | 第 4 鏡，使用者要求停止時被取消 |

對照：T11.0 的 LTX I2V（25 幀，同樣由預覽起算）只要 88 秒，第一幀差 4.08。

產生方式：每鏡由 `storyboard_produce` → `render_single_shot_inner` 個別送出；每鏡結束後呼叫 `free_local_comfy_vram`（`POST /free {unload_models, free_memory}`）。

### 已確認的事實

1. **慢在取樣，不在載入**：文字編碼與載入約 2 分鐘（與快的任務相同），慢的是 `SamplerCustomAdvanced` 每一步（`evidence/i2v-shot*-slow_*.engine.log`，對照 `t2v-fast_*.engine.log`）。
2. **ComfyUI 載入狀態**（`evidence/comfyui-internal-log-excerpt.txt`）：
   - Fl2va 時 `LTXVImgToVideoInplace` 在取樣**之前**就載入影片 VAE（1.4 GB）來編碼第一幀。
   - Gemma-4 12B 文字編碼器 `LTXAVTEModel_` 載入 7.86 GB（632 MB offloaded），編碼後仍有 **7.84 GB 「remains loaded」**（只釋放 14.7 MB）。
   - 接著 `LTXAV`（擴散模型）`loaded partially; 9004 MB usable, 8995 MB loaded, 4640 MB offloaded`。
   - 7.8 + 9.0 GB 在 11.9 GB 的卡上同時「loaded」。
3. 9 幀的預覽在同樣的載入狀態下很正常（約 5.3 秒/步），所以問題隨**活化記憶體（幀數）**放大。
4. 慢不是 P11 新寫的程式造成的：同一個 workflow 的 T2V 在 P11 之前（10:53）也慢過一次；P11 只是讓**每一鏡都走 Fl2va**，於是每鏡都撞上。
5. 同一個 ComfyUI 程序內，一鏡比一鏡慢（87 → 93 → 227 秒/步），即使每鏡之間都有呼叫 `/free`。

### 假設（待驗證）

- **H1 顯存超額 → 溢到共享記憶體**：ComfyUI 以 `--enable-dynamic-vram --reserve-vram 2` 啟動（`crates/h3-runner/src/comfy_sidecar.rs:373-375`），並設定 `OMNIXPU_DYNAMIC_VRAM_*` 環境變數（同檔 :364-365）。文字編碼器在取樣時仍佔著顯存，加上 Fl2va 先載入的 VAE，121 幀的活化記憶體裝不下，被 Windows／XPU 驅動放到系統共享記憶體 → 每步慢約 13 倍。驗證方法：取樣時看「工作管理員 → GPU → 共用 GPU 記憶體」是否上升；或比較 `torch.xpu.memory_reserved()`。
- **H2 XPU 顯存碎片／洩漏累積**：`/free` 只卸模型，SYCL 配置器的碎片不會回收；`storyboard_commands.rs:26` 的 `WORKER_RECYCLE_INTERVAL = 15`（每 15 鏡重啟 Worker，註解寫「prevent overnight SYCL VRAM leaks」）表示以前就遇過。支持證據：第 3 鏡明顯比前兩鏡更慢；P10 那 4 個快的鏡頭都是在 LLM 步驟剛重啟過的 ComfyUI 上算的（`prepare_gpu_for_llm` 會停掉 sidecar，`storyboard_commands.rs` 的 `prepare_gpu_for_llm`），而 P11 產出前同一個程序先跑了 5–6 個預覽任務。
- **H3 I2V 特有的額外配置**：`LTXVImgToVideoInplace`（`crates/h3-core/src/command.rs:466`）在取樣前讓 VAE 常駐。可用「同一程序、同提示詞、T2va vs Fl2va 各一次」區分 H3 與 H2。

### 建議的驗證實驗（每個只跑 1 鏡 121 幀，約 4–15 分鐘）

1. 重啟 ComfyUI（「停止釋放顯存」後再啟動）→ 立刻送 1 個 LTX Fl2va 121 幀（用 `build_shot_job_spec` 的路徑，或照 `evidence/i2v-shot1-slow_*.job.json` 的 spec 重送）→ 記錄每步時間。若約 7 秒/步 → H2 成立。
2. 不重啟、緊接再送同樣的任務 → 看是否變慢。
3. 同一程序送 T2va 121 幀 → 與 1、2 比較（H3）。
4. 取樣期間記錄共享 GPU 記憶體（H1）。

### 可能的修正方向（依代價排序）

1. 先做 #2 的修正（少一次 Gemma 編碼，顯存峰值也會下降）。
2. `storyboard_produce` 在「預覽結束 → 開始算影片」之間重啟一次 Worker（現成邏輯：`state.comfy_sidecar.stop()` + `ensure_backend_for_render`，同 render_batch 的 recycle）；必要時把 `WORKER_RECYCLE_INTERVAL` 對 LTX Fl2va 調小。
3. 取樣前讓文字編碼器離開顯存：把 LTX workflow 拆成兩次 prompt（先編碼、`/free`、再取樣），或確認 ComfyUI 有無可用的 unload 節點／選項。
4. 調整 sidecar 參數（`--reserve-vram`、是否關閉 dynamic VRAM）需實測，可能影響 MiniMax（OmniXPU 開啟時）的表現。

---

## #2 LTX 每個任務都編碼一個用不到的空白 negative（根因已確認）

- 位置：`crates/h3-core/src/command.rs:454` 節點 `"6"`：`CLIPTextEncode { text: "" }`，接到 `LTXVConditioning.negative`（:455），再到 `CFGGuider { cfg: 1.0 }`（:502）。
- ComfyUI 在 `cfg == 1.0` 時不計算 uncond：`G:\SwarmUI\xpu-opt\ComfyUI-wildersa\comfy\samplers.py:610`（`math.isclose(cond_scale, 1.0)` → `uncond_ = None`）。
- 代價：每個 LTX 任務多一次 Gemma-4 12B 編碼，實測 **41–50 秒**（`evidence/preview-ltx_*.engine.log`：第 1 次 `CLIPTextEncode` 在 6.5 秒、第 2 次在 53.7 秒、`LTXVConditioning` 在 95.1 秒）。預覽 9 幀的 153 秒中，兩次編碼約 89 秒，取樣只有約 53 秒。
- MiniMax workflow 用 `BasicGuider`（`command.rs:590`），沒有這個問題。
- 修正方向：節點 6 改成 `ConditioningZeroOut`（核心節點，`ComfyUI-wildersa/nodes.py:274`），輸入接節點 5 的輸出；或改用 `BasicGuider` 並確認 `LTXVConditioning` 的接法。預期預覽 ~100 秒 → ~55 秒，每鏡成片也少約 45 秒。需要更新 `crates/h3-core` 的 workflow 快照測試（`crates/h3-core/tests/snapshots/`）。
- 注意：若 ComfyUI 啟動時快取了節點輸出，連續相同的空白編碼可能會被快取；但 `free_local_comfy_vram` 會清掉快取，所以分鏡流程中每鏡都會重算。

## #3 預覽之間釋放顯存（已修）

- 原本 `run_job_to_end` 每張預覽後呼叫 `free_local_comfy_vram`，模型與編碼快取每張重來（150–167 秒/張）。
- 已改成 `render_previews_inner`（`src-tauri/src/storyboard_commands.rs:1727`）在整批結束後才釋放一次；實測首張 135 秒、之後 96–103 秒。
- 調查 #1 時可評估：這讓預覽批次在同一程序內連跑多個任務，可能加重 H2 的碎片累積。

## #4 `preview_seed` 超過 JS 安全整數

- 位置：`src-tauri/src/storyboard_commands.rs:1710` `fresh_seed()` 把 `now_ms ^ … ^ rand_salt()`（完整 64 位元雜湊）當 seed。
- 實例：E2E 中 seed 為 `185519210075754900`、`15643448408410448000`，都大於 `2^53-1`（9 007 199 254 740 991）。
- 影響：ts 綁定是 `number`；UI 存檔（`storyboard_save`）會把 seed 四捨五入，之後「重產預覽」不會得到同一張圖。舊的 `shot.seed`（`now_ms ^ …`，約 1.8e12）沒有此問題。
- 修正方向：`fresh_seed` 結果遮罩到 `0..=2^53-1`（或 2^32），並加單元測試。

## #5 E2E 腳本誤判產出結束（已修）

- `scripts/e2e/p11-flow-e2e.mjs`：原本只看進度橫幅有沒有「停止」按鈕；鏡頭之間按鈕會短暫消失。
- 已改成 `makeIdleCheck`（:53）：橫幅無按鈕 **且** 佇列空 **且** 持續 8 秒。另加 `--verify <model> <projectId>` 模式（`verifyOnly`，:117）可接續驗收一個仍在 App 中產出的專案。

## #6 T11.0 量測腳本的 MiniMax I2V 失敗（非產品問題）

- 錯誤：`mat1 and mat2 shapes cannot be multiplied (960x1152 and 3456x1152)`，發生在 Qwen3-VL 視覺塔（`evidence/minimax-i2v-wrong-encoder_*.engine.log`）。
- 原因：量測腳本直接送 `enqueue_job`，text encoder 仍是 `qwen3-vl-32b-ultra-heretic-minimax-h3-q5_k_m.gguf`；Fl2va 必須換成 `qwen3vl_32b_minimax_h3-Q4_K_M.gguf`。產品路徑 `build_shot_job_spec` → `maybe_swap_minimax_fl2va_encoder`（`storyboard_commands.rs`）會自動換。
- 建議：評估把這個換編碼器的邏輯下移到 `h3-core`／`enqueue_job` 的驗證，避免一般模式的 Fl2va 也踩到。

## #7 MiniMax 的 P11 流程尚未真機驗證

- E2E 在 LTX 之後才輪到 MiniMax，使用者要求停止前尚未開始。
- 已知：MiniMax 22 幀預覽冷啟動 142 秒（T11.0）；P10 分鏡 MiniMax 4 鏡成片共 11 分 5 秒、角色最忠實。
- 待驗：MiniMax 預覽 → Fl2va 成片的速度（MiniMax 的 Fl2va 會換成 32B 視覺編碼器，顯存壓力可能比 LTX 更大）與第一幀差。
- 指令：`node scripts/e2e/p11-flow-e2e.mjs minimax`（佇列空閒時）。

---

## 相關檔案

| 檔案 | 內容 |
|---|---|
| `crates/h3-core/src/command.rs:381-` | `build_comfy_prompt_json`：LTX／MiniMax workflow（#1、#2） |
| `crates/h3-runner/src/comfy_sidecar.rs:146` | `free_local_comfy_vram`（`/free`） |
| `crates/h3-runner/src/comfy_sidecar.rs:358-382` | sidecar 啟動參數與 OmniXPU 環境變數（#1） |
| `src-tauri/src/storyboard_commands.rs:224-` | `build_shot_job_spec`：第一幀改用 `first_frame_for`（P11） |
| `src-tauri/src/storyboard_commands.rs:356-` | `render_single_shot_inner`：每鏡後 `/free`（#1） |
| `src-tauri/src/storyboard_commands.rs:1597-` | P11 新增：`run_job_to_end`、預覽、`storyboard_generate_script`、`storyboard_render_previews`、`storyboard_produce` |
| `crates/h3-core/src/storyboard.rs` | P11 純函式（`plan_produce`、`first_frame_for` 等） |
| `scripts/e2e/p11-flow-e2e.mjs` | 真機 E2E（含 `--verify`） |
| `scripts/e2e/build-p11-report.mjs` | 由 E2E 結果產生 `index.html` |
| `docs/phases/P11-tests/t11.0-measurement.json` | T11.0 量測（冷啟動預覽、LTX I2V 第一幀差） |

## 證據清單（`evidence/`）

| 檔案 | 用途 |
|---|---|
| `t2v-fast_20261208-121711-04d7.*` | 正常 LTX T2V 121 幀（~7 秒/步）對照組 |
| `t2v-slow_20261208-105318-e9d5.*` | P11 之前就出現過的慢 T2V（95.7 秒/步） |
| `i2v-shot{1,2,3}-slow_*.*` | P11 一鍵產出的 3 鏡 Fl2va（87／93／227 秒/步） |
| `preview-ltx_20261208-150123-78f5.*` | 9 幀預覽時間線（兩次 CLIPTextEncode） |
| `minimax-i2v-wrong-encoder_*.*` | #6 錯誤 |
| `comfyui-internal-log-excerpt.txt` | ComfyUI 載入／卸載紀錄 |
| `e2e-ltx-project.json` | E2E 專案（`sb_1796713688629`）當時狀態：3 鏡完成、第 4 鏡取消 |
| `ltx-previews.png` | 4 張 LTX 預覽 |
| `../e2e/p11-ltx/` | E2E 截圖與 `result.json`（第一次執行，結束於 #5 的誤判） |
