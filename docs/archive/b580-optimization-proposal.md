# Intel Arc B580 (12GB VRAM) 預覽與影片生成優化提案（供 Reviewer 審查）

> **文件目的**：彙整針對 `h3image`（H3 Studio）現有架構與 [intel_b580.md](file:///c:/Users/Ivan/Desktop/intel_b580.md) 交叉比對後的架構調整與加速建議，提供另一位 Agent / 審查者評估實作優先序、風險與驗證門檻。  
> **架構背景與圖解**：詳見 [architecture-workflow.html](file:///c:/Users/Ivan/Documents/SideProject/h3image/docs/architecture-workflow.html)（含系統架構與 P11 工作流 SVG）。

---

## 1. 硬體基線與實測數據（已驗證現況）

* **硬體環境**：Intel i9-13900K / 64GB DDR5 / Intel Arc B580 (12GB VRAM, 驅動 101.9033) / Windows 11 原生執行（無 Docker / WSL2）。
* **目前雙後端 + 本地 LLM 分工**：
  1. **本地 LLM**：Intel AI Playground 內附 `llama-completion.exe` 跑 `gemma-4-12B-it-heretic-Q4_K_M.gguf`，自動偵測鎖定 B580 `Vulkan1`（`16.01 tok/s`，比內顯 UHD 770 快 `5.7×`）。
  2. **ComfyUI XPU Sidecar（快速主力）**：管理 `G:\SwarmUI\xpu-opt\` 下本機 Python 3.13 venv（`Wildersa` PT 2.13+xpu / `Allanmeng` PT 2.15+xpu），帶 `--enable-dynamic-vram --reserve-vram 2`。LTX-2.5 強制 `OMNIXPU_ENABLE=0`（避免沙土／黏土破圖），MiniMax-H3 開啟 `OMNIXPU_ENABLE=1`。
  3. **`h3-ncnn-vulkan.exe`（BF16 底片）**：`-g 0 --vram-budget 9216` + `H3_WEIGHT_TMPDIR=G:\h3\tmp` 跑完整 BF16 MiniMax-H3。
* **關鍵實測基準**（來源：`docs/phases/P11-tests/t11.0-measurement.json`、`docs/PROGRESS.md`、`docs/report_10min_storyboard.html`）：
  * **LTX-2.5 預覽 (9 幀, 640×384)**：冷啟動 **262s** → 熱啟動 **2s**（131× 差距）；I2V 25 幀接續首幀誤差 **MAD = 4.08**（門檻 `< 8`）。
  * **MiniMax-H3 ComfyUI 預覽 (22 幀, 640×384)**：冷啟動 **142s** → 熱啟動 **2s**（71× 差距）。
  * **10 分鐘 60 鏡長片實測（LTX-2.5, 640×384×249f）**：總耗時 101.7 分（穩態 **96.4–100.5s/鏡**，平均 97s/鏡）、0 OOM；但出現 **3/60 鏡（~5.3%）XPU NaN 全黑輸出（~21.1 KB）**，由 `< 40,000 bytes` 重試機制全數攔截自癒。
  * **`h3-ncnn-vulkan` BF16 實測**：640×352×22 耗時 **356.2s**；832×480×124（4 步 pi-H3）耗時 **4,811.7s（~80 分鐘）**，峰值系統 RAM working set 達 **37,382–39,127 MiB（~38 GB）**。

---

## 2. 優化目標與不可退讓門檻（Guardrails）

所有加速提案必須同時滿足以下準確度與穩定度底線：
1. **首幀與成片一致性**：`compare_first_frame.py` 量測 **MAD `< 8`**（維持同等級於現行 `4.08`），不能為了省預覽時間引入風格或角色外觀漂移。
2. **數值穩定度**：不推升 `< 40,000 bytes` NaN 黑畫面率（基線 `5.3%`），且 LTX-2.5 不可回歸沙土／黏土破圖。
3. **12GB VRAM / 64GB RAM 邊界**：維持 0 OOM 過夜能力，不引入虛擬化記憶體爭搶（如 WSL2/Docker）。

---

## 3. 分級優化提案（P0 → P1 → P2）

### [P0-1] 消除批次內非必要 `/free` 與完善顯存回收邊界

* **現況問題與程式碼位置**：
  * `src-tauri/src/storyboard_commands.rs:459-466`（`render_single_shot_inner`）：**每算完一鏡影片就呼叫 `free_local_comfy_vram`**（送出 `POST /free` `{ "unload_models": true, "free_memory": true }`，見 `crates/h3-runner/src/comfy_sidecar.rs:157-159`），強制卸載已熱機的模型與 Gemma 負向編碼快取（`storyboard_commands.rs:1593-1594` 註記僅空負向提示詞就耗時 ~40s）。
  * `src-tauri/src/storyboard_commands.rs:1736-1743`（`render_previews_inner`）：在 `storyboard_produce` 第 ② 步（預覽）結束後立刻呼叫 `/free`，緊接著第 ③ 步（正式算片）又要重新載入同一個 ComfyUI 模型。
  * `src-tauri/src/storyboard_commands.rs:1747-1871`（`render_previews_loop`）：未納入 `WORKER_RECYCLE_INTERVAL`（15 次）回收保護；若連續產出 60 張預覽再接第 ③ 步算片（`since_recycle` 重新從 0 計數），將連續跑超過 75 個任務而不重啟 worker，重新暴露 SYCL 長跑碎片風險。
  * `src-tauri/src/storyboard_commands.rs:190-194`（`ensure_backend_for_render` 切往 `BackendKind::Ncnn`）：僅呼叫 `free_local_comfy_vram` 而不停止 ComfyUI Sidecar，殘留的 Python/Level Zero context 容易導致需要 9,216+ MiB 的 `h3-ncnn-vulkan` 失敗。
* **建議改動**：
  1. 移除 `render_single_shot_inner` 內每鏡後的 `free_local_comfy_vram`，以及 `storyboard_produce` 在步驟 ②→③ 之間的 `/free`；改為僅在「切換不同後端 / 模型」、「批次結束」或「重試 OOM」時卸載。
  2. 將 `WORKER_RECYCLE_INTERVAL`（或透過 `/system_stats` 探測剩餘 VRAM 低於安全水位才重啟的條件回收）共用至 `render_previews_loop` 與 `storyboard_produce` 第 ③ 步。
  3. 當 `ensure_backend_for_render` 切換至 `BackendKind::Ncnn` 時，比照 `prepare_gpu_for_llm`（`storyboard_commands.rs:143`）執行 `state.comfy_sidecar.stop().await`。
* **預期加速與準確度影響**：
  * **加速**：完全消除同模型批次內的重複冷重載與重複空負向編碼（每批可省下數十至數百秒）。
  * **準確度**：**零影響**（模型、採樣步數、量化精度均完全不變）。
* **風險與驗證**：連續常駐 VRAM 可能累積碎片；需透過 30–60 鏡長跑驗證 `/system_stats` 剩餘 VRAM、0 OOM 與穩態單鏡耗時。

---

### [P0-2] 預覽專用精簡 ComfyUI Graph（跳過 Audio VAE 與全幀解碼）

* **現況問題與程式碼位置**：
  * `src-tauri/src/storyboard_commands.rs:1664-1708`（`build_preview_job_spec`）與 `1814-1836`（`render_previews_loop`）目前以完整 `Mode::T2va` 送單給 `crates/h3-core/src/command.rs:381-605`（`build_comfy_prompt_json`）。
  * 為了取得 **1 張第 0 幀 PNG**，系統目前仍執行：載入 `audio_vae`、建立/串接 Audio Latent、跑 `LTXVAudioVAEDecode` / `VAEDecodeAudio`、用 `VAEDecodeTiled` 解碼全部 **9 幀（LTX）或 22 幀（MiniMax）**、以 `CreateVideo` + `SaveVideo` 封裝成 MP4，最後再外部啟動 PyAV (`media.rs:275-296`) 抽取第 0 幀並丟棄其餘影音。
* **建議改動**：
  * 在 `JobSpec` / `build_comfy_prompt_json` 新增預覽專用輸出模式（僅靜態圖）：
    * **保留**原模型 9 幀（LTX）或 22 幀（MiniMax）的 DiT 採樣與必要條件（確保與 I2V 第一幀的時空分佈一致）。
    * **跳過** `audio_vae` 載入與音訊解碼（若確認不影響 LTXAV latent 條件分佈；若有影響則僅跳過 `LTXVAudioVAEDecode`）。
    * **僅解碼第 0 幀 latent** 並直接輸出 `SaveImage` PNG，略過 `CreateVideo` / `SaveVideo` 與 PyAV 二次開檔抽幀。
* **預期加速與準確度影響**：
  * **加速**：消除每鏡音訊 VAE 解碼、8–21 幀多餘空間 VAE 解碼、MP4 編碼與 Python 子行程啟動開銷（預覽熱啟動可望進一步降至 ~1–1.5s/鏡）。
  * **準確度**：相較於 `intel_b580.md` 提議用 `Z-Image / Krea2` 生底圖造成的跨模型 VAE Domain Shift，本方案使用**同一個影片模型與 VAE**，可完全守住現有 **MAD = 4.08** 的首幀一致性。
* **風險與驗證**：需用 `scripts/e2e/compare_first_frame.py` 實測「有無 `LTXVConcatAVLatent`」對 LTX 25 幀 I2V 首幀 MAD 的影響，確認仍嚴格低於 `8`。

---

### [P1-1] 對齊 12GB VRAM 安全邊界與本機 Windows XPU 套件 Cherry-pick

* **現況問題與程式碼位置**：
  * `crates/h3-runner/src/comfy_sidecar.rs:374-375` 硬編碼 `--reserve-vram 2`（~10.2 GB 預算）。但 `docs/PROGRESS.md:47, 75` 已證實 Windows 桌面＋WebView2 常佔約 1.4 GiB，使得 `h3-ncnn-vulkan` 必須將預設預算壓到 `9216 MiB`（相當於預留 ~2.75 GiB）才能避免 OOM。
  * `intel_b580.md` 提到 `llm-scaler-omni` (`0.2.0-b4-comfyui-bmg`) 的 `comfy-aimdo-xpu`、`comfy-kitchen-xpu`、`CacheDiT` 與 `OMNI_COMFYUI_RESERVE_VRAM_GB`，但目前 `h3image` 為了避開 LTX-2.5 沙土破圖（`comfy_sidecar.rs:360-362`），將 LTX 的 `OMNIXPU_ENABLE` 全域設為 `0`。
* **建議改動**：
  1. 將 `--reserve-vram` 從寫死的 `2` 改為可調（或預設調高至 `2.5`–`3.0` GB，在有 WebView2 播放 `<video>` 或載入 `qwen3vl_32b` 時提供與 NCNN `9216 MiB` 同等級的緩衝）。
  2. **不改用 Linux Docker**，而是在 Windows 本機測試環境（`G:\SwarmUI\xpu-opt\venv-omnixpu-py313`）單獨評估升級上游 `comfy-aimdo-xpu` / `comfy-kitchen-xpu`。
  3. 若新版核心已修正 LTX-2.5 破圖，先做視覺回歸確認才放行 `OMNIXPU_ENABLE=1`；`CacheDiT` / Sparse Attention 則應設為「僅 Draft / 過場鏡頭啟用，Hero 特寫與預設 Final 關閉」。
* **預期加速與準確度影響**：減少長跑 `DEVICE_LOST` / OOM；若新版 BMG kernel 與分級 `CacheDiT` 通過回歸門檻，可望縮短 DiT 採樣時間。
* **風險與驗證**：任何量化／近似加速（`CacheDiT`、`fp8_gemm`）都可能影響 5.3% NaN 黑屏率或面部細節，必須以「20 鏡以上無沙土破圖 + 黑畫面重試率不上升」作為 Gate。

---

### [P1-2] Draft (512×320) 確認後的「階段批次升頻」升級機制

* **現況問題與程式碼位置**：
  * `crates/h3-core/src/storyboard.rs:294-299`（`preview_is_fresh`）與 `318-322`（`video_satisfied`）：切換 `RenderTier::Draft` → `Final` 時，因解析度不同會將所有已確認預覽標記為過期，且會重算全部 Draft 已完成影片，等於放棄先前已確認的構圖與動態。
* **建議改動**：
  * 參考 `intel_b580.md` 提及的 `SeedVR2` / `LTX-2.5` 後製放大定位，將工作流升級為：先用 `Draft (512×320)` 低成本（50–60s/鏡）完成動態與構圖定案，切至 `Final` 時提供「保留已核准構圖：對預覽圖／Draft 成片執行**階段批次升頻（Phase-batched Upscale）**」的選項，而非全部打掉重抽。
* **預期加速與準確度影響**：避免 Final 階段重複試錯抽卡，直接保住已核准的角色姿勢與鏡頭動態。
* **風險與驗證**：B580 12GB 跑 `SeedVR2` / 影片超分必須**獨立批次執行**（全部影片算完 → stop/free → 批次放大），且須先實測 640×384 / 1080p 的 VRAM 峰值與耗時，**暫不建議**在 12GB 上直接開放 4K 影片超分。

---

### [P1-3] MiniMax FL2VA Vision Encoder 顯式能力檢查

* **現況問題與程式碼位置**：
  * `src-tauri/src/storyboard_commands.rs:198-224`（`maybe_swap_minimax_fl2va_encoder`）僅在 `text_encoder` 名稱包含 `"ultra-heretic"` 且硬碟存在 `qwen3vl_32b_minimax_h3-Q4_K_M.gguf` 時才替換，否則就會如 `t11.0-measurement.json:64-73` 般在執行期以 `exit code 1` 失敗。
* **建議改動**：
  * 將此隱式子字串規則升級為 `validate()` 層的顯式檔案／能力檢查，若 `Mode::Fl2va` 配對 MiniMax-H3 但缺視覺編碼器，直接在送單前報錯引導；若未來測試 `HyperFlow H3 Flash`，也須強制驗證其步數（6 步 vs 預設 4 步）與圖節點相容性。

---

### [P2] 分鏡混合後端群組排程（Hero 走 NCNN BF16，其餘走 LTX Q4）與企劃期 T2I 定妝

* **建議改動**：
  1. **後端群組排程**：若要混用 ComfyUI（LTX Q4）與 `h3-ncnn-vulkan`（BF16 MiniMax-H3），`plan_produce` 應先集中跑完所有 ComfyUI 鏡頭 → 呼叫 `comfy_sidecar.stop()` → 再集中跑少數 Hero 鏡頭的 NCNN BF16，切勿逐鏡切換。
  2. **企劃期批次 T2I (`Z-Image / Krea2`)**：僅用於 Stage ① 企劃期批次產出角色定妝圖並填入 `ShotSpec.anchor_image_path`，不與 Stage ③/④ 影片算圖交錯。

---

## 4. 明確建議略過項目（Rejected / YAGNI from `intel_b580.md`）

| 項目 | 建議處置 | 原因 |
| :--- | :--- | :--- |
| **`niko1221/strata`** | **略過** | 僅支援 LLM/VLM，ComfyUI H3 tensor streaming（Issue #5741）尚未實作；與現有 `llama-completion.exe` 重複。 |
| **Linux Docker `llm-scaler-omni` / `build.sh`** | **略過** | `h3image` 已是 Windows 原生 Sidecar；加裝 WSL2/Docker 會吃掉 DynamicVRAM 與 NCNN 分頁（~38GB RAM）所需的 64GB 主記憶體。 |
| **`Mono Decode XPU` (Qwen3.5-9B)** | **略過** | `h3image` 已有 Rust 強型別結構化 JSON 分批解析（Gemma-4 12B, 16.01 tok/s）；在 ComfyUI 內常駐 LLM 會與擴散模型／Text Encoder 搶 12GB 顯存。 |
| **`Wan 2.2 14B` / `Wan Animate 2`** | **暫緩** | 無原生音訊軌，與 `h3image` 音畫同步設計（LTX-2.5 / MiniMax-H3）不同，導入需重建 `PromptStyle`、幀數對齊與 ComfyUI 圖節點。 |
| **逐鏡以 `Z-Image / Krea2` 替代同模型預覽** | **拒絕** | 每次切換多吞 142–262s 冷啟動，且破壞同模型 VAE 的 `MAD = 4.08` 一致性。 |

---

## 5. 附錄：本機環境清理安全指南（AI Playground 與 ComfyUI）

* **Intel AI Playground**：**目前不可直接刪除**，因 `%APPDATA%\com.h3studio.app\settings.json` 中 `"llm_exe_path": null`，程式自動fallback借用 `C:\Users\Ivan\AppData\Local\Programs\AI Playground\resources\LlamaCPP\llama-cpp\llama-completion.exe`。
  * **安全移除步驟**：先將上述 `llama-cpp` 資料夾完整複製至獨立路徑（如 `G:\h3\llama-cpp\`）→ 在 H3 Studio「設定」指定新的 `llm_exe_path` 並測試擴寫正常 → 再安心解除安裝整個 AI Playground。
* **ComfyUI**：
  * **❌ 絕對不可刪**：`G:\SwarmUI\xpu-opt\`（含 `ComfyUI-wildersa` / `venv-wildersa-py313` 等）與 `G:\comfy-models\`。除了算圖，`media.rs` 的**抽預覽圖、抽尾幀、匯出 MP4（PyAV）**也全依賴這裡的 Python。
  * **✅ 可安全刪除**：`AI Playground\resources\ComfyUI`，以及未設定給 H3 Studio（External 模式）使用的其他獨立版 ComfyUI。

---

## 6. 給 Reviewer 的重點審查問題（Review Checklist）

1. **[P0-1]** 移除 `render_single_shot_inner` 的每鏡 `POST /free` 後，在 B580 12GB 上連續跑 30–60 鏡 LTX-2.5（特別是啟用 `--reserve-vram 2.5` 或 `3.0` 時），是否會增加 OOM 機率，還是能靠 `OMNIXPU_DYNAMIC_VRAM_INTER_TILE_RECLAIM=1` 與 `/system_stats` 條件式回收維持 0 OOM？
2. **[P0-2]** 在 `build_comfy_prompt_json` 的預覽模式若跳過 `audio_vae` 載入與 `LTXVConcatAVLatent`，LTX-2.5 第 0 幀的潛空間取樣是否會與正式 `T2va/Fl2va` 產生分佈偏移（需確認 `compare_first_frame.py` 仍 `< 8`）？若會偏移，是否應保留 `LTXVConcatAVLatent` 只跳過 `LTXVAudioVAEDecode` 與第 1..8 幀 VAE 解碼？
3. **[P1-1]** 若將 Windows 本機 `venv-omnixpu-py313` 升級至最新 `comfy-kitchen-xpu` / `comfy-aimdo-xpu`，是否真的解決了 LTX-2.5 的沙土／黏土破圖，值得重新開啟 `OMNIXPU_ENABLE=1`？
4. **[P1-2]** 在 `SeedVR2` 尚未完成 12GB VRAM 實測前，Draft → Final 的升頻路徑是否應先以「高畫質潛空間 img2img / LTX spatial upscaler」或「僅升頻預覽 PNG 後重跑 Final I2V」作為較低風險的第一步？
5. **[P1-3]** 若未來要納入 `HyperFlow H3 Flash`，現有 `MiniMaxH3ImageToVideo` 圖（`command.rs:515-602`）與 `maybe_swap_minimax_fl2va_encoder` 需要哪些最小限度的顯式驗證改造？
