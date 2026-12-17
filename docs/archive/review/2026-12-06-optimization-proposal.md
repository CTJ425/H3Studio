# H3 Studio 全面優化提案（v2）：程式碼、GitHub Vulkan 生態選型與影音／圖片產出管線

> **修訂版本**：v2（已依 [2026-12-06-egm-consolidated-review.md](2026-12-06-egm-consolidated-review.md) 修正全數 11 項 Blocker 與 6 項 Major，並納入 GitHub Vulkan 開源專案評估）  
> **目標硬體**：Intel NUC 13 Extreme（i9-13900K 24C/32T、64 GB DDR5-5600、Intel Arc B580 12 GB VRAM + Intel UHD Graphics 770 內顯、SK Hynix 512 GB NVMe `C:`、Crucial P3 1 TB NVMe `G:`、Intel RAID 0 SSD `B:` 剩餘 1.83 TB）  
> **基準文件**：[00-requirements.md](../00-requirements.md)、[01-architecture.md](../01-architecture.md)、[02-h3-cli-reference.md](../02-h3-cli-reference.md)、[PROGRESS.md](../PROGRESS.md)

---

## 1. 問題陳述、核心術語與現況診斷

本專案（H3 Studio）的目標是在本機穩定、高效地產出**有聲影片**與**高品質圖片**。為確保任何工程師不靠口頭知識即可讀懂本設計，先定義關鍵領域術語與現有四層架構（`h3-core` 純邏輯 → `h3-runner` 子行程與佇列 → `src-tauri` IPC 薄層 → `ui` Svelte 5 前端）。

### 1.1 核心術語與系統機制定義

| 術語／元件 | 定義與機制說明 |
|---|---|
| **T2VA** | Text-to-Video-Audio，`h3-ncnn-vulkan` 的純文字生成有聲影片（VP9 + Opus `.webm` 或無損 `.mkv`）模式。 |
| **FL2VA** | First/Last-to-Video-Audio，給定首幀（`-i`）與選用尾幀（`--last-image`）生成有聲影片；引擎亦支援多段接續（多組 `-p` / `-f` 搭配相鄰關鍵幀）。 |
| **pi-H3 & `-l` / `scheduler_points`** | `pi-H3` 為 MiniMax-H3 的蒸餾加速 LoRA。CLI 旗標 `-l N`（即 `JobSpec.scheduler_points`）設定 scheduler 取樣點數，實際 DiT forward 次數為 `N - 1`；預設未傳 `-l` 時引擎跑 50 點（49 次 forward），搭配 `pi-H3 4-step` 設 `-l 5`（4 次 forward）、`2-step` 設 `-l 3`（2 次 forward）。 |
| **`.webm` vs `.mkv`** | `h3-ncnn-vulkan` 依 `-o` 副檔名輸出 `.webm`（有損 VP9 + Opus，WebView2 原生可播）或 `.mkv`（無損 VP9 RGB 4:4:4 + PCM，WebView2 不支援，僅能用外部播放器開啟）。 |
| **`--rough-mode`** | H3 K/V 快取重用加速模式（`0` 精確、`1` 重用文字、`2` 重用文字＋參考、`3` 凍結）；實測 `bench_rough0~3` 四組在 4-step 下幾乎無顯著提速，瓶頸主要在權重搬移。 |
| **`H3_WEIGHT_TMPDIR`** | 引擎把權重分頁寫到磁碟時使用的暫存目錄環境變數（與系統 `TMPDIR` 無關），當 RAM 不足才大量落盤；目前環境檢查在剩餘 < 40 GiB 時發警告。 |
| **`utf8_engine.rs`（UTF-8 manifest 副本）** | Windows 上 `h3-ncnn-vulkan.exe` 以 ANSI 碼頁（繁中環境為 Big5/CP950）讀取 `argv`，中文 `-p` 參數會掉字。`TokioEngineRunner::program_for` 偵測到非 ASCII 參數時，會複製 `.exe` 到 `%APPDATA%\com.h3studio.app\engine-utf8\` 並寫入 `<activeCodePage>UTF-8</activeCodePage>` manifest 後執行。 |
| **`TokioEngineRunner` & Windows Job Object** | 透過 `win32job` 將子行程綁定 `KILL_ON_JOB_CLOSE`，確保 H3 Studio 關閉或崩潰時作業系統自動清除佔用 GPU 的引擎子行程。 |
| **`EngineEvent` & `ProgressTracker`** | `h3-core::parse_line` 將 stdout/stderr 解析為 `Stage`、`Step`、`Device`、`OutputWritten`、`Warning`、`Error(ErrorKind)` 或 `Text`；`ProgressTracker` 依階段與步驟耗時推算 ETA。 |
| **Asset Scope（`allow_succeeded_outputs`）** | Tauri 安全策略：前端透過 `asset://`（`http://asset.localhost`）載入本地媒體，後端僅對 `JobState::Succeeded` 任務的單一 `output_path` 呼叫 `scope.allow_file(...)`（目前已允許任何副檔名，不限影片），不開放整個目錄。 |

### 1.2 硬體實測診斷（修正誤診與顯存算術）

根據本機實測 `run_t2va_832x480x124_lora4.stderr.txt` 與 `estimate_832x480x124_lora4_auto.txt`：

1. **為何 118.8 GiB 模型在 51.5 GiB RAM 預算下仍顯示 `disk 0 MiB`？**  
   `h3-ncnn-vulkan` **依階段順序載入並釋放**各子模型（`Text Encoder` 46.75 GiB → `DiT Core` 38.43 GiB → `Video VAE` 9.03 GiB + `Audio VAE` 0.25 GiB）。只要**單一階段**工作集放得進 51.5 GiB RAM（Text Encoder 實測峰值 RAM 39.3 GiB、DiT Core 33.9 GiB），該階段權重即可全部駐留系統 RAM（`disk 0 MiB`），不須把分頁寫到磁碟。
2. **真正的時間瓶頸是「DiT PCIe 權重串流（89.6%）」而非 VAE（5.8%）**：
   - 832×480×124（14,430 video tokens，`-l 5`）總耗時 `4,811.7 s`（~80 分）：
     - `DiT total`: `4,309.3 s`（每步 `1,077.3 s` × 4），因 12 GB VRAM 僅能常駐 5,438 MiB DiT 權重（~14%），剩餘 ~86% 每步皆須經 B580 的 PCIe 4.0 x8 從 RAM 反覆搬入 VRAM。
     - `VAE and media output`: `277.9 s`（僅佔 **5.8%**，且包含讀取 9.2 GiB VAE 權重、Audio/Video VAE 解碼、以及 VP9/Opus 軟體編碼與封裝），並非純粹因 Video VAE 分頁所致。
   - 因此，將 `--vram-budget` 從 `9216 MiB` 硬調高至 `10,000–10,240 MiB` 僅能多快取 ~2% DiT 權重，整體提速 <5%，卻會讓實測峰值從 `9,567 MiB`（`9216` 設定實測已有 ~351 MiB Vulkan 驅動開銷）拉高至 ~10.4–10.6+ GiB；扣除桌面 ~1.4 GiB 與 **H3 Studio 自身 WebView2 GPU 行程（~0.3–0.5 GiB）** 後幾乎零餘裕，極易觸發 OOM 與 WDDM TDR 重置。
3. **冷啟動有效吞吐異常（320–450 MB/s）須先 Profile**：  
   `conditioning 103.36 s`（含讀 46.75 GiB 與文字編碼）與 `DiT load 119.19 s`（含讀 38.43 GiB 與 CPU 合併 155 LoRA）有效速率遠低於 `G:` Crucial P3 的 ~3,000 MB/s 循序讀。在未量測磁碟佇列、CPU 合併與 Windows Defender 即時掃描佔比前，不應盲目把 119 GB 權重搬移到故障風險加倍的 `B:` RAID 0。此外因單階段（37.3 + 31.9 GiB）總和大於 63.6 GiB 可用 RAM，連續兩次執行會發生 OS Page Cache LRU 洗刷，無法享受到二次快取加速。
4. **B580 矩陣能力與量化模型契合度**：  
   ncnn 探測顯示 B580 為 `fp16-cm=8x16x16`、`int8-cm=8x16x32`、`bf16-cm=0`、`fp8-cm=0`、`rebar=1`。B580 最適合執行 **常駐 12 GB VRAM 內的 GGUF / FP16 / INT8 中小型模型**，而不是把 118 GB 巨模拿來當日常生圖或反覆試錯工具。
5. **現有程式碼實質缺陷（已逐行對照源碼核實）**：
   - `crates/h3-runner/src/manager.rs`（L505, L536）將每行 log 解析成 `parsed_events: Vec<EngineEvent>` 無上限累積，但 `classify_exit`（`parse.rs:363`）只取最後一個 `Error`。
   - `crates/h3-runner/src/manager.rs`（L203–204, L451, L475, L622）使用 `let _ =` 靜默吞掉寫檔／刪檔錯誤，且在持有 `self.inner.lock().await` 期間執行同步 `sync_all()` 與 `delete_job_dir`。
   - `crates/h3-runner/src/utf8_engine.rs`（L56–82）使用無 PID/隨機數的單一 `{name}.partial` 暫存檔，並發執行「估算記憶體 + 執行任務」時會競態失敗，且舊版副本永不清理。
   - `src-tauri/src/commands.rs`（L367–386）`reveal_in_explorer` 與 `open_in_default_player` 以目前 `settings.output_dir` 檢查路徑；變更輸出目錄後，先前成功的歷史任務無法開啟。
   - `ui/src/lib/stores/jobs.svelte.ts`（L152–165）`remove()` 未清除 `logsByJob[id]`。
   - `JobSpec::default()` 預設為 `832×480×124`、無 LoRA、`scheduler_points: null`（未加 LoRA 時執行 50 步預估 >14.6 小時；雖已有 R-25 警告，但 `EngineSettings` 無法持久化常用加速 LoRA 與步數預設）。
   - *勘誤修正*：根目錄 `Cargo.toml:38` 的 `sysinfo = "0.35"` **實際正在 `crates/h3-runner/tests/runner_fake.rs:8,34-43` 使用**，不可刪除。

---

## 2. 目標與非目標

### 2.1 目標（Goals）

1. **補齊高速生圖主力並打通「生圖 → FL2VA 首尾幀」工作流**：整合單一純 C++/Vulkan 生圖引擎（`stable-diffusion.cpp`），在 B580 上實現十秒～半分鐘級生圖與一鍵送入 H3 FL2VA 首／尾幀。
2. **用同模型試鏡與顯存隔離加速 H3 影音產出**：新增「H3 快速試鏡（`512×288 × 39` 幀 + `pi-H3 2-step -l 3`）→ 一鍵升級終稿」與「Video Token 二次方懸崖警示（>6,000 tokens）」；評估透過 UHD 770 隔離 WebView2 UI 與 DXGI 動態 VRAM 探測榨出安全顯存餘裕。
3. **修復已驗證的 Rust / Tauri / Svelte 穩定性與並發缺陷**：O(1) 錯誤追蹤、並發安全的 `utf8_engine`、換目錄後仍可開啟歷史合法媒體檔、加速 LoRA 預設持久化、以及前端 log 記憶體釋放。
4. **量化品質門檻**：維持 [00-requirements.md](../00-requirements.md) 測試覆蓋率要求（`h3-core ≥ 90%`、整體 Rust ≥ 75%、前端 ≥ 70%）與 `scripts/verify.ps1` 全綠。

### 2.2 非目標（Non-Goals）

- **不納入 `EngineKind::H3Image`（`h3image-ncnn-vulkan`）**：權重達 94 GB、在 B580 上仍須重度分頁且耗時數分鐘，與「快速生圖迭代」目標背道而馳（YAGNI）。
- **不納入 `sd-cli` 影片生成（Wan / LTX）**：`sd-cli` 原生輸出 MJPG `.avi`／animated `.webp`（須 FFmpeg 轉碼，WebView2 無法播 `.avi`），且 Wan/LTX 提示詞與物理動態不可遷移至 MiniMax-H3。
- **不內建 Python / PyTorch XPU / ComfyUI 執行期**，亦不自動下載大型權重或隨 App 打包 `ffmpeg.exe`。

---

## 3. GitHub Vulkan 開源生態全面評估（針對 B580 影音／圖片產出）

針對本機 **非 CUDA、12 GB VRAM（B580）+ 64 GB RAM** 的特性，盤點 GitHub 上主流 Vulkan / Intel Arc 開源專案與架構路線：

### 3.1 推論引擎層（Inference Engines）

| GitHub 專案 | 定位與後端 | B580 適配性評估 | 採用決策 |
|---|---|---|---|
| **[leejet/stable-diffusion.cpp](https://github.com/leejet/stable-diffusion.cpp)**（`sd-cli` / `sd-server`） | 純 C++/GGML Vulkan 計算後端，原生支援 SDXL、FLUX.1/2、Z-Image Turbo、GGUF 量化與 `--clip-on-cpu` / `--offload-to-cpu` / `-b N` 批次生成。 | 零 Python 依賴、支援 GGUF Q4–Q8 避開 12 GB 爆顯存，可直接以 `GGML_VK_VISIBLE_DEVICES` 鎖定 B580。須留意 `ggml-vulkan` 首次跑新解析度會有 10–60 秒 SPIR-V shader 編譯冷啟動，且部分 Windows 發行版相依同目錄 `ggml-vulkan.dll`。 | **採用為主力生圖引擎**（先整合 `sd-cli` + `-b N` 多 seed 批次；Stage 0 驗證後再決定是否延伸 `sd-server` 消除重複載入）。 |
| **[nihui/h3-ncnn-vulkan](https://github.com/nihui/h3-ncnn-vulkan)** | MiniMax-H3 原生 ncnn + Vulkan，支援 T2VA / FL2VA / Ref2VA 與立體聲音訊同步輸出。 | 唯一能在 B580 上免 PyTorch 穩定跑出「音視同步」影片的引擎；支援 RAM↔VRAM 自動分頁，在 64 GB RAM 機器可達到 `disk 0 MiB`。 | **保留為主力有聲影片引擎**（搭配快速試鏡、多段 FL2VA 拆分與預設加速 LoRA）。 |
| **[nihui/h3image-ncnn-vulkan](https://github.com/nihui/h3image-ncnn-vulkan)** | MiniMax-H3-Image ncnn + Vulkan，支援生圖與多圖參考編輯。 | 需 ~94 GB 磁碟空間、BF16 為主（B580 `bf16-cm=0`），單張仍需大量 RAM↔VRAM 搬移、耗時數分鐘。 | **暫不整合**（僅建議使用者若有特定多圖參考一致性需求時於外部 CLI 使用）。 |

### 3.2 影片與圖片後處理層（Post-Processing：放大與補幀）

> **關鍵架構洞察**：H3 在 `640×352` 僅需 ~8 分鐘，但在 `832×480` 暴增至 80 分鐘（二次方 token 膨脹）。若先在 `640×352` 出片、再用輕量 Vulkan 超解析模型放大 2× 到 `1280×704`，可在不增加 H3 計算量的前提下獲得高解析度輸出。

| GitHub 專案 | 定位與後端 | B580 適配性評估 | 採用決策 |
|---|---|---|---|
| **[k4yt3x/video2x](https://github.com/k4yt3x/video2x)**（v6.x） | C++ 重寫版影片放大與補幀框架，內建 ncnn + Vulkan 執行 Real-ESRGAN、Real-CUGAN、Anime4K 與 RIFE。 | 直接串流處理影片畫格（不落地成數千張 `.png` 佔滿硬碟），極適合把 H3 的 `640×352` 24 fps 放大至 `1280×704` 或補幀至 48/60 fps。 | **列入 Stage 3 選用後處理候選 RFC**（作為獨立後處理步驟，遠比讓 H3 原生算大圖划算）。 |
| **[nihui/realsrgan-ncnn-vulkan](https://github.com/nihui/realsrgan-ncnn-vulkan)** / **[nihui/rife-ncnn-vulkan](https://github.com/nihui/rife-ncnn-vulkan)** | 單幀超解析與 RIFE 光流補幀獨立 CLI（ncnn + Vulkan）。 | 工具極輕量穩定，但處理影片時必須由外部抽幀再重新封裝（依賴 FFmpeg）。 | **不直接串接於影片管線**（影片優先用 `video2x` v6；若僅做單張圖片放大可另考慮）。 |
| **[upscayl/upscayl](https://github.com/upscayl/upscayl)**（`upscayl-ncnn`） | 基於 ncnn + Vulkan 的開源桌面圖片放大器。 | 成熟易用，但屬完整獨立桌面 App（Electron），無須重包進本專案。 | **不整合**（供使用者外部圖片精修）。 |

### 3.3 現有桌面整合 GUI 與非 Vulkan 替代方案比較（The Alternatives Rule）

| 專案／技術方案 | 評估結論與取捨理由 |
|---|---|
| **[MrLukezy/image-gen-app](https://github.com/MrLukezy/image-gen-app)**（Tauri 2 + React）與 **[Junpapapo/Local-AI-Image-Generator](https://github.com/Junpapapo/Local-AI-Image-Generator)** | 驗證了「Tauri 2 + Rust 託管 `sd.cpp` Vulkan sidecar」在 Windows Intel Arc 的可行性；但這類專案僅做純生圖、不支援 MiniMax-H3 影音同步與 FL2VA 關鍵幀管線，無法取代 H3 Studio，僅供 CLI 參數整合參考。 |
| **[chaiNNer-org/chaiNNer](https://github.com/chaiNNer-org/chaiNNer)** / **[Anil-matcha/Open-Generative-AI](https://github.com/Anil-matcha/Open-Generative-AI)** / **ComfyUI (PyTorch XPU)** | 節點／全能生態豐富，但需綁定 6–10 GB Python/Node/PyTorch runtime，且社群影片節點（如 Wan wrapper）在 Windows Intel XPU 上常遇 `fp64` 缺漏與 work-group kernel 失敗；與 H3 Studio「3 MB 原生輕量單一 GPU 排程」定位衝突，**拒絕內嵌**。 |
| **OpenVINO（Intel Arc 原生 XMX）與 ONNX Runtime + DirectML** | 在 Intel Arc B580 上，OpenVINO 可直接調用 XMX 矩陣加速；但模型需預先轉成 OpenVINO IR / ONNX 格式，社群新權重（Z-Image Turbo / FLUX LoRA GGUF）生態與維護成本遠不如直接下載即跑的 `sd.cpp` GGUF。保留為長期後端選項，**本階段拒絕**。 |
| **`sd-cli`（單次行程）vs `sd-server`（常駐 HTTP Daemon）** | `sd-cli` 可直接複用現有 `TokioEngineRunner` + Windows Job Object + stdout/stderr 解析，支援 `-b N` 一次出多張圖；缺點是每次呼叫重載權重。`sd-server` 可實現連續單張 <10 s 出圖，但必須額外實作 localhost HTTP 用戶端、健康檢查與在 H3 任務出列前強制驅逐 `sd-server` 釋放 100% VRAM。**決策**：Stage 2 先以 `sd-cli`（含 `-b N`）落地；僅當實測單張冷啟動成為痛點時，才在後續階段以 ephemeral `sd-server` 替換執行器。 |

---

## 4. 模型選型矩陣與目標架構設計

### 4.1 針對 B580（12 GB VRAM + 64 GB RAM）的務實模型配置

| 用途 | 引擎與模型 | B580 關鍵參數與顯存實況 | 注意事項 |
|---|---|---|---|
| **日常生圖 / FL2VA 首幀** | `sd-cli` (Vulkan) + **Z-Image Turbo**（GGUF Q6_K 或 Q8_0）+ **Qwen3-4B（Q4_K_M）** | **強制開啟 `--clip-on-cpu`（或 `--offload-to-cpu`）**；Q8_0 DiT (~7.22 GB) + 1024² activations (~1.5–2 GB) 才不會在加上 Text Encoder 後爆過 11 GB。 | 須經 Stage 0 實機驗證真實耗時與顯存峰值，再寫入 UI 預設表。 |
| **風格 LoRA / 寫實生圖** | `sd-cli` (Vulkan) + **FLUX.1 Schnell / Dev（GGUF Q4_K_M~Q5_K_M）** | 強制 `--clip-on-cpu`（T5-XXL 放 64 GB DDR5 RAM）+ `--vae-tiling`。 | 適合需要豐富社群 LoRA 的靜態首幀製作。 |
| **快速試鏡有聲草稿** | `h3-ncnn-vulkan` + `pi-H3 2-step (-l 3)` | `512×288`（或 `640×352`）× `39` 幀（1.63 s），`--vram-budget 9216`。 | 測試真實 MiniMax-H3 提示詞理解、動態與原生聲音對位。 |
| **高品質有聲終稿** | `h3-ncnn-vulkan` + `pi-H3 4-step (-l 5)`（多段 FL2VA） | 單段建議 ≤ 6,000 video tokens（如 `640×352 × 73`）；需長片時以多段 FL2VA 接續。 | 預設 `--vram-budget 9216`；若 Stage 0 實證 WebView2 綁定 UHD 770 可騰出 >400 MiB，再評估自動動態計算上限。 |

### 4.2 架構優化要點

1. **核心型別隔離：真正的 Tagged Enum + 舊版 JSON Shim**  
   捨棄扁平 God Struct，將任務規格設計為引擎專屬的 Tagged Enum（在 `h3-core::spec` 以 `#[serde(tag = "engine")]` 表示 `EngineSpec::H3Video(H3VideoSpec)` 與 `EngineSpec::SdCpp(SdCppSpec)`），並以薄型反序列化 wrapper（先嘗試含 `engine` 欄位之新格式，失敗則以舊版 `JobSpec` 解析並轉為 `EngineSpec::H3Video`）保證 **100% 向下相容 v0.1.0 的 `job.json` 與 `settings.json`**。每個任務直接保存「當時使用的模型路徑快照」，不依賴可被修改刪除的 `sd_model_profile_id` 外鍵。`EngineSettings` 移除 `Eq` derive（因 `LoraRef.scale: f32` 與 `cfg_scale: f32` 不支援 `Eq`）。
2. **多 GPU 隔離與 DLL 安全的 `utf8_engine`**  
   - `CommandPlan` 新增 `use_utf8_wrapper: bool` 與 `prepend_exe_dir_to_path: bool`：對 `H3Video` 維持 `use_utf8_wrapper = true`；對 `SdCpp` 依 Stage 0 實測決定是否需要 manifest 副本，若需要則強制把原 `sd-cli.exe` 所在資料夾加到子行程 `PATH` 最前面，徹底杜絕 `STATUS_DLL_NOT_FOUND`。
   - `SdCpp` 命令必須明確設定 `GGML_VK_VISIBLE_DEVICES`（對應 B580 裝置索引）避免誤跑 UHD 770 內顯。
3. **鎖安全且無過度設計的持久化（修正 Phase A 競態）**  
   - **不拆鎖放任競態寫檔**：`enqueue` 的 `choose_unique_output` 必須在 `self.inner.lock()` 內完成路徑預約（檢查已存在與 `reserved`），避免雙擊撞名。
   - **序列化寫檔與 `spawn_blocking`**：移除 `sysinfo` 誤刪計畫（保留給 `runner_fake.rs` 測試）；將 `parsed_events: Vec<EngineEvent>` 精簡為單一 `last_error: Option<(ErrorKind, String)>`（O(1) 記憶體）；`delete_job_dir`、`save_settings`、`read_log_tail` 包裝為 `tokio::task::spawn_blocking` 執行（保留既有 `BufReader + VecDeque` 實作，不做易切斷 UTF-8 的反向 64 KiB seek 與多餘的 `mpsc LogWriter`）。`save_job` 錯誤改為明確記錄並回傳/標記，不以 `let _ =` 無聲吞錯。
4. **安全邊界強化與多引擎 IPC 契約**  
   - `reveal_in_explorer` / `open_in_default_player`：抽取共用路徑驗證函式，當 `output_dir` 未設定、無效或目標不在目前 `output_dir` 時，檢查規範化後的路徑是否等於任一 `JobState::Succeeded` 任務的 `output_path`，**且必須通過 `is_file()` 與副檔名白名單（`.webm`, `.mkv`, `.png`, `.jpg`, `.webp`）**才允許呼叫 `open_in_default_player`。
   - `EnvReport` 分離回報 H3 與 `sd-cli` 就緒狀態；`isSettingsComplete` 允許只設定任一有效引擎（搭配 `output_dir`）即可進入生圖或生影；`estimate_memory` 對 `SdCpp` 回傳明確 `unsupported_for_engine` 錯誤且前端隱藏按鈕；`QueueView` / `HistoryView` 依媒體類型呈現縮圖與解析度（圖片不顯示無意義的 `22f`）。
   - 影片尾幀擷取（`save_extracted_frame`）移至 Stage 3 經 CORS/VP9 Spike 驗證後執行，且強制採用 `app: tauri::AppHandle<R>`、`^[A-Za-z0-9_-]{1,64}$` 檢查 `job_id` 與 `frame_tag`，並透過 **Tauri v2 raw binary IPC（`tauri::ipc::Request` / `ArrayBuffer`）** 傳輸 PNG，禁止 JSON `Vec<u8>` 膨脹。

---

## 5. 實施階段與詳細執行計畫（Detailed Implementation Plan）

為確保每個階段皆可獨立建置且通過 `scripts/verify.ps1`，本計畫分為 **Stage 0（前置實機檢核）→ Stage 1（可立即動工的精簡修補，Zero-Decision）→ Stage 2（`sd-cli` 生圖整合）→ Stage 3（尾幀擷取與後處理 RFC）**。

### Target Scope & File Boundary

> 依 Stage 嚴格限制寫入範圍；未列出之檔案不得擅自修改。

- **Stage 1（立即可執行之穩定性與 UX 修補）允許修改／新增**：
  - `crates/h3-core/src/lib.rs`
  - `crates/h3-core/src/spec.rs`
  - `crates/h3-core/src/validate.rs`
  - `crates/h3-core/src/parse.rs`
  - `crates/h3-core/src/bindings.rs`
  - `crates/h3-core/tests/p2_jobspec.rs`
  - `crates/h3-core/tests/compat_v010.rs`（新增）
  - `crates/h3-runner/src/runner.rs`
  - `crates/h3-runner/src/utf8_engine.rs`
  - `crates/h3-runner/src/manager.rs`
  - `crates/h3-runner/tests/utf8_engine.rs`
  - `crates/h3-runner/tests/manager.rs`
  - `src-tauri/src/commands.rs`
  - `src-tauri/tests/ipc.rs`
  - `ui/src/App.svelte`
  - `ui/src/components/SettingsView.svelte`
  - `ui/src/components/JobFormView.svelte`
  - `ui/src/lib/stores/settings.svelte.ts`
  - `ui/src/lib/stores/form.svelte.ts`
  - `ui/src/lib/stores/jobs.svelte.ts`
  - `ui/src/lib/stores/stores.test.ts`
  - `ui/src/components/views.test.ts`
  - `ui/src/lib/i18n/zh-TW.ts`
  - `ui/src/lib/bindings/*.ts`（由 `scripts/gen-bindings.ps1` 自動更新）
- **Stage 2（須待 Stage 0 實機 fixture 鎖定後執行）額外允許**：
  - `crates/h3-core/src/sd_cpp.rs`（新增）
  - `crates/h3-core/tests/sd_cpp.rs`（新增）
  - `crates/h3-core/tests/fixtures/real/sd_cli_help.txt`（新增）
  - `crates/h3-core/tests/fixtures/real/sd_cli_zimage_run.stderr.txt`（新增）
  - `crates/h3-core/src/command.rs`
  - `crates/h3-runner/src/store.rs`
  - `crates/h3-runner/src/bin/fake-h3.rs`
  - `src-tauri/src/events.rs`
  - `ui/src/components/QueueView.svelte`
  - `ui/src/components/HistoryView.svelte`
  - `ui/src/components/JobDetailView.svelte`
  - `ui/src/lib/utils/format.ts`
  - `ui/src/lib/api/index.ts`

---

### Stage 0：前置實機基準 Gate（零程式碼修改，約 30 分鐘）

> **目的**：在寫入任何 `sd_cpp.rs` 或效能調優程式碼前，先取得本機 B580 真實數據，消除所有猜測。

1. **H3 載入瓶頸 Profiling & WebView2 隔離實驗**：
   - 使用現有 `h3-ncnn-vulkan.exe` 測試將 `G:\h3\h3-ncnn-vulkan-20261201-windows\models\h3` 加入 Windows Defender 排除清單後的 `conditioning` / `DiT load` 秒數；並單獨比較一份複製到 `B:`（Intel RAID 0）的冷啟動時間。
   - 以 Windows「圖形設定」將 `H3 Studio` / `msedgewebview2.exe` 指定使用 **Intel UHD Graphics 770**（省電 GPU），實測 B580 桌面 idle VRAM 佔用是否下降，並記錄於 `docs/PROGRESS.md`。
2. **`sd-cli.exe`（Vulkan）B580 實機檢核**：
   - 下載 `leejet/stable-diffusion.cpp` 最新 Windows Vulkan release 與一組 **Z-Image Turbo GGUF（Q6_K/Q8_0）+ Qwen3-4B（Q4_K_M）**。
   - 確認並記錄以下 6 項硬事實（存入 `crates/h3-core/tests/fixtures/real/`）：
     1. 同目錄是否附帶 `.dll` 檔。
     2. `sd-cli.exe -h` 完整輸出（鎖定 `--diffusion-model`、`--llm`、`--vae`、`--clip-on-cpu`、`--offload-to-cpu`、`--vae-tiling`、`-b` 等真實旗標）。
     3. 設定 `GGML_VK_VISIBLE_DEVICES=0` 與 `1` 時哪一個對應 `Arc B580`。
     4. 帶中文提示詞 `-p "台灣河堤夕陽"` 直接執行 `sd-cli.exe` 是否無須 `utf8_engine` 即可正常讀入。
     5. 實測 `1024×1024`（`--clip-on-cpu` 開 vs 關）VRAM 峰值與實際出圖秒數。
     6. 寬高最小對齊倍數（16 或 32 或 64）與完整 stderr 進度格式。

---

### Stage 1：精簡版程式碼穩定性與 H3 UX 修補（100% Zero-Decision，可立即實作）

> 本階段不改動多引擎結構，不改變 `JobSpec::default()` 以免破壞既有 4 個 `insta` 快照，專注消滅已確認的 Bug 與提升 H3 使用體驗。

#### Actionable Steps

1. **`crates/h3-core/src/parse.rs` & `crates/h3-core/src/lib.rs`**：
   - 新增純函式：
     ```rust
     pub fn classify_exit_last_error(
         code: Option<i32>,
         last_error: Option<&(ErrorKind, String)>,
         output_exists: bool,
     ) -> JobOutcome
     ```
     當 `code == Some(0)` 時依 `output_exists` 回傳 `Succeeded` 或 `Failed(FailureReason::OutputMissing)`；否則若有 `last_error` 回傳 `Failed(FailureReason::EngineError { kind: last_error.0, message: last_error.1.clone() })`，否則依 `code` 回傳 `ExitCode(c)` / `Terminated`。
   - 原有 `classify_exit` 保留簽名不變，內部改為找出 `events` 最後一筆 `EngineEvent::Error` 後直接委派給 `classify_exit_last_error`。於 `crates/h3-core/src/lib.rs` re-export `classify_exit_last_error`。
2. **`crates/h3-core/src/spec.rs` & `crates/h3-core/src/validate.rs`**：
   - `EngineSettings` **移除 `Eq` derive**（改為 `#[derive(Serialize, Deserialize, TS, Clone, Debug, PartialEq)]`），並於結尾新增兩欄：
     ```rust
     #[serde(default)]
     pub default_loras: Vec<LoraRef>,
     #[serde(default)]
     pub default_scheduler_points: Option<u32>,
     ```
     同步更新 `EngineSettings::default()`（兩欄分別為 `Vec::new()` 與 `None`）。
   - `JobSpec::default()` 維持 `width: 832, height: 480, frames: 124` 不變（確保 `p2_jobspec` 與 `ipc.rs` 既有測試與快照全數維持穩定）。
   - `IssueCode` 新增 `VideoTokenCliffWarning`（在 `validate.rs` 檢查單段近似 token 數：`(width / 16) * (height / 16) * ((normalized_frames - 1) / 4 + 1) > 6000`，大於 `6000` 時於 `segments.{idx}.frames` 發出 `Severity::Warning`：「目前解析度與幀數運算量極高，B580 單段推論可能超過 30 分鐘；建議先用快速試鏡，或改用多段 FL2VA 接續」）。
3. **`crates/h3-runner/src/utf8_engine.rs` & `crates/h3-runner/src/runner.rs`**：
   - `prepare_utf8_engine` 暫存檔名改為 `format!("{}.{:08x}-{:08x}.partial", target_name, std::process::id(), rand::random::<u32>())`。
   - `std::fs::rename(&tmp, &target)` 回傳 `Err` 時，若 `target.is_file()` 為 `true`，移除 `tmp` 並回傳 `Ok(target)`。
   - 成功發布 `target` 後，掃描 `cache_dir` 內以 `{stem}-utf8-` 開頭、`.exe` 結尾且檔名不等於 `target` 檔名的舊版檔案並呼叫 `let _ = std::fs::remove_file(...)` 清理。
   - `TokioEngineRunner::start` 將 `self.program_for(&plan)` 包在 `tokio::task::spawn_blocking` 中執行，避免複製大型 exe 阻塞 Tokio runtime。
4. **`crates/h3-runner/src/manager.rs`**：
   - `run_single_job` 移除 `parsed_events: Vec<EngineEvent>`，改為 `let mut last_error: Option<(ErrorKind, String)> = None;`，遇到 `EngineEvent::Error { kind, message }` 即更新 `last_error = Some((kind, message))`，結束時呼叫 `classify_exit_last_error(code, last_error.as_ref(), output_exists)`。
   - 保留所有狀態修改、`choose_unique_output` 與 `reserved` 檢查於 `self.inner.lock().await` 內（**不拆鎖**，維護既有 `審查 #4` 不變量）。
   - `JobManager::log_tail` 改為 `let store = self.store.clone(); tokio::task::spawn_blocking(move || store.read_log_tail(&id, n)).await.unwrap_or_default()`。
   - `JobManager::delete` 先在 `self.inner.lock().await` 檢查非 `Running` 並移除記憶體狀態，釋放鎖後於 `tokio::task::spawn_blocking` 執行 `store.delete_job_dir(&id)` 與刪除輸出檔。
   - `flush_logs` 與 `save_job` 不再靜默使用 `let _ =` 忽略失敗：失敗時明確透過 `eprintln!("[h3-runner] ...")` 寫入錯誤紀錄，且 `enqueue` / `cancel` 若 `save_job` 失敗維持既有 `Err` 回傳（不改動 `ManagerEvent` enum 避免破壞 `events.rs`）。
5. **`src-tauri/src/commands.rs`**：
   - `save_settings` 改以 `tokio::task::spawn_blocking` 呼叫 `store.save_settings(&settings)`。
   - 抽取共用函式 `resolve_allowed_media_path(state: &AppState, target: &Path, require_media_ext: bool) -> Result<PathBuf, CommandError>`：
     1. 先驗證 `target` 存在且 `dunce::canonicalize(target)` 成功（否則回 `path_not_found`）。
     2. 若 `require_media_ext` 為 `true`，檢查副檔名（不分大小寫）必須屬於 `["webm", "mkv", "png", "jpg", "jpeg", "webp"]` 且 `canon_target.is_file()`，否則回 `path_forbidden`。
     3. 若 `settings.output_dir` 非空且可 `canonicalize`，且 `canon_target.starts_with(&canon_root)`，回傳 `Ok(canon_target)`。
     4. 否則查詢 `state.manager.list().await`，若存在任一 `j.state == JobState::Succeeded` 且 `dunce::canonicalize(&j.output_path).ok().as_ref() == Some(&canon_target)`，回傳 `Ok(canon_target)`；否則回傳 `path_forbidden`。
   - `reveal_in_explorer` 呼叫 `resolve_allowed_media_path(&state, Path::new(&path), false)`；`open_in_default_player` 呼叫 `resolve_allowed_media_path(&state, Path::new(&path), true)`。
6. **前端與預設值（`ui/src/`）**：
   - `ui/src/lib/stores/settings.svelte.ts`：`defaultSettings()` 補入 `default_loras: []`、`default_scheduler_points: null`。
   - `ui/src/lib/stores/form.svelte.ts`：新增 `applyDefaultAcceleration(settings: EngineSettings, force?: boolean)`（僅在表單仍為初始空白且未觸碰過 LoRA/步數時套用 `settings.default_loras` 與 `settings.default_scheduler_points`），以及 `applyFastAuditionPreset()`（將尺寸設為 `512×288`、幀數 `39`，若有設定 `default_loras` 則套用 `-l 3`，或依表單既有 LoRA 設 `-l 3`）與 `promoteToFinalPreset()`（將尺寸設為 `640×352`、幀數 `73`、`-l 5`，保留既有 `prompt`、`seed`、`keyframes`、`loras`）。
   - `ui/src/App.svelte`：在 `onMount` 呼叫 `await settingsStore.load()` 後執行 `formStore.applyDefaultAcceleration(settingsStore.settings)`。
   - `ui/src/components/SettingsView.svelte`：新增「預設加速 LoRA 與步數」設定區塊（允許選擇常用 LoRA 檔、強度與預設 `-l` 點數並隨設定存檔）。
   - `ui/src/components/JobFormView.svelte`：頂部新增 **「快速試鏡預設（512×288 · 1.6 秒）」** 與 **「終稿建議預設（640×352 · 3.0 秒）」** 一鍵按鈕，保留 `prompt` / `seed` / `keyframes`。
   - `ui/src/lib/stores/jobs.svelte.ts`：`remove(id)` 成功後同步移除 `logsByJob[id]`（建立不含 `id` key 的新物件）。
7. **型別同步與完整驗證（Stage 1 收尾 Gate）**：
   - 更新所有既有 exhaustive `EngineSettings` struct literals（`crates/h3-core/tests/p2_jobspec.rs`、`crates/h3-runner/tests/manager.rs`、`src-tauri/tests/ipc.rs`、`ui/src/components/views.test.ts`）。
   - 執行 `.\scripts\gen-bindings.ps1` 更新 `ui/src/lib/bindings/*.ts`，並執行 `.\scripts\verify.ps1` 確認全數通過。

#### Stage 1 Test Plan

- `crates/h3-core/tests/compat_v010.rs`（新增）：以 v0.1.0 舊版（不含 `default_loras` / `default_scheduler_points`）的 `settings.json` 與 `job.json` 字串測試反序列化成功且不觸發 `.corrupt`。
- `crates/h3-core/src/parse.rs` & `validate.rs` 單元測試：`classify_exit_last_error` 覆蓋 Exit 0 + missing、ErrorKind 提取、ExitCode；`VideoTokenCliffWarning` 測試 `832×480×124` 觸發警告、`512×288×39` 不觸發。
- `crates/h3-runner/tests/utf8_engine.rs`：8 執行緒並發呼叫 `prepare_utf8_engine` 全數成功且無殘留 `.partial` 檔；不同 mtime 新檔建立後舊副本被清除。
- `crates/h3-runner/tests/manager.rs`：保留並驗證 20 萬行壓測（不再累積 `parsed_events`）。
- `src-tauri/tests/ipc.rs`：變更或清空 `output_dir` 後，對既有 `Succeeded` 任務呼叫 `resolve_allowed_media_path(..., true)` 仍允許 `.webm`/`.png`，對 `.exe`/`.bat` 或非任務檔一律拒絕。
- `ui/src/lib/stores/stores.test.ts` & `ui/src/components/views.test.ts`：驗證 `jobsStore.remove` 清除 `logsByJob[id]`；驗證 `applyDefaultAcceleration` 不覆蓋已載入之歷史參數（`loadSpec`）；驗證「快速試鏡」與「終稿建議」按鈕更新正確欄位並保留 `prompt` / `seed`。

---

### Stage 2：`sd-cli`（Vulkan）生圖引擎整合 + 「生圖 → FL2VA」閉環

> **進入條件**：必須先完成 **Stage 0**，將 `sd_cli_help.txt`、`sd_cli_zimage_run.stderr.txt` 與實測對齊倍數／GPU 編號寫入本節後才開始實作。

1. **`h3-core` Tagged Enum 擴充**：
   - `EngineKind { #[default] H3Video, SdCpp }`（含 `#[ts(export)]` 並於 `bindings.rs` 註冊）。
   - `JobSpec` 以Tagged Enum 封裝引擎差異（或明確區分 `H3VideoSpec` 與 `SdCppSpec`，並提供 legacy v0.1.0 flat `JobSpec` serde fallback shim），`SdCppSpec` 直接內嵌使用當下的模型路徑快照（`diffusion_model`、`vae`、`llm_or_clip`、`t5xxl`、`clip_l`、`steps`、`cfg_scale`、`clip_on_cpu`、`vae_tiling`、`offload_to_cpu`、`batch_count`）以免日後修改設定檔導致歷史任務失效。
   - `OutputFormat` 新增 `Png`、`Jpg`、`Webp`（`H3Video` 嚴格拒絕圖片格式，`SdCpp` 嚴格拒絕影片格式）。
   - `CommandPlan` 新增 `use_utf8_wrapper: bool` 與 `prepend_exe_dir: bool`；`SdCpp` 透過 `GGML_VK_VISIBLE_DEVICES` 明確綁定 B580。
2. **多引擎 IPC 與佇列調度**：
   - `EnvReport` 新增 `sd_cli_exists` 與 `sd_vulkan_devices`；`isSettingsComplete` 只要「H3Video 就緒」或「`sd_cli_path` + `output_dir` 就緒」任一成立即開放進入工作區。
   - `build_estimate_command` 與 `estimate_memory` 對 `SdCpp` 回傳 `unsupported_for_engine`，前端於生圖模式隱藏「估算記憶體」按鈕。
   - `JobSummary` 新增 `engine: EngineKind` 與 `output_format: OutputFormat`（由 `JobDetail::to_summary` 填寫；`SdCpp` 的 `frames` 設 `0`，`QueueView.svelte` 與 `HistoryView.svelte` 改為依 `output_format` 顯示圖片縮圖 `<img>` 或影片 `<video>`）。
   - 單 GPU worker 佇列升級為「短任務快車道 + 同引擎親和排程」（未開始的 `SdCpp` 生圖優先於排隊中的 `H3Video`，並設老化計數器防止 `H3Video` 飢餓）。
3. **「生圖 → FL2VA 首尾幀」一鍵串聯**：
   - `JobDetailView.svelte` 對成功圖片渲染 `<img>`（顯示實測解析度），並提供 **「設為 FL2VA 首幀」** 與 **「設為 FL2VA 尾幀」** 按鈕，呼叫 `FormStore::loadAsFl2vaKeyframe` 切換回 `H3Video / Fl2va`、自動將 `output_format` 重設為 `Webm`、並將寬高向下對齊 32 倍數（預設夾在建議安全範圍並若超過 640×352 給予提示）。
   - `SettingsView.svelte` 與 `JobFormView.svelte` 支援 Z-Image Turbo / FLUX GGUF B580 預設範本與 `-b N` 多 seed 批次出圖，所有解析度預設一律為 64 倍數（`1024×1024`、`832×448`、`640×384` 或 H3 專用 `832×480` / `640×352`；**不使用非 32/64 倍數的 `1280×720`**）。

---

### Stage 3：影片尾幀擷取閉環與 `video2x` 後處理（獨立 Spike 後立項）

1. **WebView2 CORS / Rust 原生 VP9 抽尾幀 Spike**：
   - 實測 WebView2 對 `http://asset.localhost` `<video>` 使用 `requestVideoFrameCallback` + `<canvas>.toBlob` 是否觸發跨來源 `SecurityError`；若通過，`save_extracted_frame` 必須使用泛型 `app: tauri::AppHandle<R>`、對 `job_id` 與 `frame_tag` 同採 `^[A-Za-z0-9_-]{1,64}$` 驗證、並以 **Tauri v2 raw binary IPC（`tauri::ipc::Request` / `ArrayBuffer`）** 傳輸；同時處理 `readyState < 2`、`duration` NaN 與 `already-at-target` 不觸發 `seeked` 等邊界案例，並保存至已追蹤的暫存資產紀錄以支援重啟後載入。
   - 若 WebView2 CORS 受阻或需要支援無損 `.mkv` 抽幀，則改採 Rust 原生 VP9 解碼最後一個 keyframe GOP 方案（零 FFmpeg 體積）。
2. **`k4yt3x/video2x`（v6.x Vulkan）後處理選用整合 RFC**：
   - 若使用者有 1080p/720p 輸出需求，獨立評估將 `video2x`（ncnn + Vulkan Real-ESRGAN / RIFE）作為任務完成後的「一鍵放大／補幀」後處理器，取代讓 MiniMax-H3 原生跑高解析度。
