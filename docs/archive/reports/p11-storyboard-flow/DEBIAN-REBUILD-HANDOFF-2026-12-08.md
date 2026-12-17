# Debian 重灌與模型重建交接文件（2026-12-08）

> **用途**：本機準備重灌為 **Debian（建議 Debian 13 Trixie，Kernel ≥ 6.12）**，資料可能全部清空。本文件記錄「重灌前必備份項目」、「所有模型檔完整清單（含精確檔名、大小與用途）」、「Debian Arc B580 環境重建步驟」與「重建後的測試驗收順序」。  
> **搭配文件**：[TEST-HANDOFF-2026-12-08.md](file:///c:/Users/Ivan/Documents/SideProject/h3image/docs/reports/p11-storyboard-flow/TEST-HANDOFF-2026-12-08.md)

---

## 1. 重灌前務必先備份（否則會遺失）

1. **H3 Studio 專案原始碼（最高優先）**
   - 路徑：`c:\Users\Ivan\Documents\SideProject\h3image`
   - ⚠️ **本機目前沒有 `git`**，所有最新修補都在工作區檔案裡！請務必整包壓縮（可排除 `target/` 與 `ui/node_modules/`）存到外接硬碟、雲端或推上 GitHub。
2. **（可大幅省時間）模型資料夾**
   - 路徑：`G:\comfy-models\`（總容量約 **105 GB**）。若 `G:` 是獨立硬碟／分割區且重灌時不格式化，或有外接硬碟可先複製，重灌後直接掛載就能省下重抓時間；若全洗掉則照下方第 2 節清單重抓。
3. **（選配）測試中的分鏡專案**
   - 路徑：`C:\Users\Ivan\AppData\Roaming\com.h3studio.app\storyboards\sb_1796722097763`（`小狗爬樹`，已有 7 鏡完成與腳本）。

---

## 2. 模型重抓完整清單（對應原 `G:\comfy-models\` 目錄結構）

重灌後請在 Linux 建立一個模型根目錄（例如 `~/comfy-models/`），並維持下方子資料夾結構：

### A. 必抓：MiniMax-H3 主力影片套餐

| 優先度 | 相對路徑與精確檔名 | 大小 | 用途與備註 |
| :---: | :--- | ---: | :--- |
| **必抓** | `diffusion_models/minimax_h3_fl2va_pruned-Q4_K.gguf` | 10.64 GB | MiniMax-H3 影片擴散主模型（主力） |
| **必抓** | `vae/minimax_h3_video_vae_fp16.safetensors` | 4.85 GB | MiniMax-H3 視訊 VAE |
| **必抓** | `vae/minimax_h3_audio_vae_fp32.safetensors` | 0.56 GB | MiniMax-H3 音訊 VAE |
| **必抓** | `loras/minimax_h3_fl2v_turbo_4step_v1.0_768p_comfyui_bf16.safetensors` | 1.82 GB | **4 步加速 LoRA**（預設 scale `1.0`） |
| **必抓** | `loras/MysticXXX_MMH3-V5.safetensors` | 0.28 GB | 主力風格 LoRA（預設 scale `0.65`），來源：`Serenak/chilloutmix`（Hugging Face） |
| **必抓（FL2VA）** | `text_encoders/qwen3vl_32b_minimax_h3-Q4_K_M.gguf` | 16.97 GB | **含視覺塔（Vision Tower）**，有開預覽圖或 `Continue` 圖生影片時必備 |
| **必抓（本次欲測）** | `text_encoders/Sakura-MiniMax-H3-TextEncoder-Uncensored-Q4_K_M-14.05GiB.gguf` | 14.05 GB | **優先測試的無審查 T2VA 文字編碼器**（比 Q5 省 ~2.5 GB） |
| 選抓（對照組） | `text_encoders/qwen3-vl-32b-ultra-heretic-minimax-h3-q5_k_m.gguf` | 16.58 GB | 原預設 T2VA 無審查編碼器；若 `Sakura` 實測沒問題可省略此檔 |
| 選抓 | `loras/MysticXXX_MMH3-V4.safetensors` | 0.14 GB | 備用 V4，來源：`matheus58457/minimax-h3-loras`（Hugging Face） |
| 選抓 | `loras/pi_h3_4step_adapter.safetensors` | 0.47 GB | 另一款 4 步加速適配器 |
| 選抓 | `loras/AfterMidnight_ref2va_h3_sexytime_rank64-v1.2.safetensors` | 1.11 GB | 備用 LoRA（僅 Ref2VA / 實驗用） |

---

### B. 必抓：分鏡腳本生成 LLM（①② 企劃與劇本步驟）

| 優先度 | 相對路徑與精確檔名 | 大小 | 用途與備註 |
| :---: | :--- | ---: | :--- |
| **必抓** | `llm/gemma-4-12B-it-heretic-Q4_K_M.gguf` | 6.87 GB | 供 `llama-server`（Vulkan）撰寫故事大綱、分鏡中文與英文提示詞 |

---

### C. 選抓：LTX-2.5 穩定備援套餐（已實測 B580 60 鏡 / 10 分鐘 0 OOM）

> 若 MiniMax-H3 在長片壓力過大，或想要更快產片（~97 秒/鏡、無審查免 LoRA），建議把這 4 個一併抓下來：

| 優先度 | 相對路徑與精確檔名 | 大小 | 用途與備註 |
| :---: | :--- | ---: | :--- |
| 選抓（推薦） | `diffusion_models/ltx25_uncensored_v1.1-Q4_K_M.gguf` | 13.21 GB | LTX-2.5 無審查主模型 |
| 選抓（推薦） | `text_encoders/gemma4_12b_ltx25_uncensored-Q4_K_M.gguf` | 6.99 GB | LTX-2.5 文字編碼器（僅 7 GB，記憶體最省） |
| 選抓（推薦） | `vae/ltx25_uncensored_video_vae.safetensors` | 1.37 GB | LTX-2.5 視訊 VAE |
| 選抓（推薦） | `vae/ltx25_uncensored_audio_vae.safetensors` | 0.34 GB | LTX-2.5 音訊 VAE |

---

### D. 選抓：MiniMax 圖片生成與實驗性 VAE

| 優先度 | 相對路徑與精確檔名 | 大小 | 用途與備註 |
| :---: | :--- | ---: | :--- |
| 選抓 | `diffusion_models/minimax_h3_image_pruned-Q4_K_M.gguf` | 10.64 GB | MiniMax 靜態生圖模型（T2I / 預覽用） |
| 選抓 | `vae/minimax_h3_image_vae_fp16.safetensors` | 1.09 GB | MiniMax 靜態圖片 VAE |
| 選抓 | `vae/MiniMaxH3/minimax_h3_video_vae_int8_convrot.safetensors` | 2.62 GB | INT8 量化視訊 VAE（實驗性省顯存用） |

---

## 3. Debian 13 (Trixie) 環境重建步驟（Arc B580）

### 步驟 1：作業系統與驅動檢查
1. **安裝 Debian 13 (Trixie)**（⚠️ 不要裝 Debian 12，Kernel 6.1 不支援 Battlemage B580；需 **Kernel ≥ 6.12** 啟用 `xe` 核心驅動）。
2. BIOS 確認開啟 **Resizable BAR** 與 **Above 4G Decoding**。
3. 安裝 Intel 顯卡韌體與計算執行期（Compute Runtime / Level Zero / Vulkan）：
   - 啟用 Debian `non-free-firmware` 套件源，安裝 `firmware-intel-graphics`、`mesa-vulkan-drivers`、`vulkan-tools`、`libze1` 與 Intel Compute Runtime（`intel-level-zero-gpu` / `intel-opencl-icd`）。
   - 將使用者加入 `render` 與 `video` 群組：`sudo usermod -aG render,video $USER`（重新登入生效）。
4. **驗收硬體辨識**：
   ```bash
   lspci -nn | grep -iE 'vga|display|e20b'   # 應看到 Intel Arc B580 [8086:e20b]
   vulkaninfo --summary | grep -iE 'deviceName|Arc'
   ```

### 步驟 2：重建 ComfyUI + Intel Arc XPU（Wildersa OmniXPU）環境
```bash
mkdir -p ~/xpu-opt && cd ~/xpu-opt

# 1. 建立 Python venv（建議 Python 3.12 或 3.13）
python3 -m venv venv-wildersa
source venv-wildersa/bin/activate

# 2. 安裝 PyTorch XPU + PyAV（供 H3 Studio 合成 MP4）
pip install --upgrade pip
pip install torch torchvision torchaudio --index-url https://download.pytorch.org/whl/xpu
pip install av

# 3. 驗證 PyTorch XPU 抓到 B580
python -c "import torch; print(torch.xpu.is_available(), torch.xpu.get_device_name(0), [round(x/1024**3,2) for x in torch.xpu.mem_get_info()])"

# 4. Clone ComfyUI 與兩個必備 Custom Nodes
git clone https://github.com/comfyanonymous/ComfyUI.git ComfyUI-wildersa
pip install -r ComfyUI-wildersa/requirements.txt

cd ComfyUI-wildersa/custom_nodes
git clone https://github.com/city96/ComfyUI-GGUF.git
pip install -r ComfyUI-GGUF/requirements.txt

git clone https://github.com/wildersa/ComfyUI-Intel-Arc-XPU.git
```

### 步驟 3：安裝 `llama.cpp`（Vulkan）供 Gemma-4 12B 腳本生成
- 從 `https://github.com/ggml-org/llama.cpp` 編譯（`-DGGML_VULKAN=ON`）或下載 Linux Vulkan 版 `llama-server`。

### 步驟 4：H3 Studio Linux 版適配（交接給下一位 Agent）
從備份還原 `h3image` 原始碼後，需先做以下 3 項小幅跨平台調整再執行 `tauri build`：
1. **路徑與執行檔偵測**：[comfy_sidecar.rs](file:///c:/Users/Ivan/Documents/SideProject/h3image/crates/h3-runner/src/comfy_sidecar.rs)、[media.rs](file:///c:/Users/Ivan/Documents/SideProject/h3image/crates/h3-runner/src/media.rs)、[llm_runner.rs](file:///c:/Users/Ivan/Documents/SideProject/h3image/crates/h3-runner/src/llm_runner.rs) 補上 Linux 路徑規則（`venv-wildersa/bin/python`、`llama-server`、`~/comfy-models`）。
2. **Linux 子進程清理**：補上非 Windows 的子進程隨主程式結束清理（例如 process group kill）。
3. **補上 GPU 裝置防呆**：啟動 ComfyUI 前檢查 `torch.xpu.get_device_name(0)`，避免抓到 `UHD Graphics` 內顯空轉。

---

## 4. 重灌完成後的測試驗收順序

環境與模型就位後，請依序執行（詳細標準見 [TEST-HANDOFF-2026-12-08.md](file:///c:/Users/Ivan/Documents/SideProject/h3image/docs/reports/p11-storyboard-flow/TEST-HANDOFF-2026-12-08.md)）：
1. **Test 0**：確認 `torch.xpu.get_device_name(0)` 為 `Intel(R) Arc(TM) B580 Graphics`（約 11.x GB VRAM）。
2. **Test 1（P0）**：以 MiniMax-H3 Q4_K + Turbo 4-step + `MysticXXX_MMH3-V5` + `--reserve-vram 3` + 每 5 鏡重啟 Worker，跑 2 分鐘分鏡（跳過預覽直接算片），驗證 `0` 掉卡並自動匯出 2 分鐘 MP4。
3. **Test 2（P1）**：切換 Text Encoder 為 `Sakura-MiniMax-H3-TextEncoder-Uncensored-Q4_K_M-14.05GiB.gguf`，實測 T2VA 速度／顯存／畫質，以及 FL2VA 自動切回 `qwen3vl_32b_minimax_h3-Q4_K_M.gguf` 防呆是否正常。
4. **Test 3（條件備案）**：若 241 幀仍有顯存壓力，優先改測每鏡 `121f`（5 秒）或切至 LTX-2.5 套餐。
