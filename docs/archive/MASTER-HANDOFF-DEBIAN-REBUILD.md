# H3 Studio 總交接文件（Debian 全新重建・模型清單・避坑指南・測試驗收）

> **2026-12-09 更新**：Debian 13 已重建完成，實際環境、實測結論與修正後的建議（含本文件哪些限制可放寬）見 [LINUX-HANDOFF-2026-12-09.md](../LINUX-HANDOFF-2026-12-09.md)。第 3 節建置步驟已改為 Docker（`intel/llm-scaler-omni`），以新文件為準。

> **日期**：2026-12-08  
> **定位**：本文件為**單一完整交接總檔**。即使只備份本檔（或整個 `docs/` 資料夾）並將電腦全面清空重灌 **Debian**，仍可依據本文件直接重建環境、重抓模型、避開所有已踩過的坑並完成驗收。  
> **目標硬體**：Intel Arc B580（12 GB VRAM）、Intel i9-13900K、64 GB DDR5

---

## 1. 血淚踩坑注意事項總整理（重建時務必遵守）

以下是實測 Arc B580（12 GB）跑長片分鏡時踩過的所有致命問題與已驗證解法，重建系統或重寫程式時**直接照做即可避開**：

### A. 硬體、系統與驅動地雷
1. **Debian 版本選對才抓得到 B580**：
   - ❌ **不要裝 Debian 12（Bookworm）**（Kernel 6.1 不支援 Battlemage Arc B580）。
   - ✅ 請裝 **Debian 13（Trixie）**（需 **Linux Kernel ≥ 6.12** 啟用原生 `xe` 驅動；若想最省事也可用 **Ubuntu 24.04 LTS HWE**，Intel 官方 Compute Runtime 套件支援最完整）。
   - BIOS 務必開啟 **Resizable BAR** 與 **Above 4G Decoding**；Linux 端使用者需加入 `render` 與 `video` 群組。
2. **關閉自動休眠／掛起，避免掉卡**：
   - 休眠／Modern Standby 喚醒極易讓 B580 從 PCIe 脫落（`CM_PROB_PHANTOM`）。
   - Linux 安裝完成後直接停用系統自動休眠：`sudo systemctl mask sleep.target suspend.target hibernate.target hybrid-sleep.target`。
3. **算圖前必檢 GPU 裝置名稱（防誤跑內顯）**：
   - 啟動 ComfyUI 前必須檢查 `torch.xpu.get_device_name(0)` 是否為 **`Intel(R) Arc(TM) B580 Graphics`**。
   - 若 B580 異常未掛載，PyTorch XPU 會靜默退回 CPU 內顯 `Intel(R) UHD Graphics 770`，算圖會在 6 秒內噴 `UR_RESULT_ERROR_INVALID_ARGUMENT`。程式端建議做前置攔截並跳明確提示。

### B. VRAM 排程與長跑穩定度地雷
4. **LLM 與 ComfyUI 嚴格互斥（不可同時佔 VRAM）**：
   - 流程是先用 `llama-server`（Gemma-4 12B）產腳本，再換 ComfyUI 算片。
   - 跑 LLM 前必須先停掉 ComfyUI Sidecar；產完腳本必須先停掉 `llama-server` 再啟動 ComfyUI，避免 12 GB VRAM 互搶。
5. **ComfyUI 啟動參數與 OmniXPU 黃金設定**：
   - 必加 `--enable-dynamic-vram --reserve-vram 3`（實測 `--reserve-vram 2` 偏緊，連跑 7 鏡 241 幀後會在第 8 鏡觸發 `UR_RESULT_ERROR_DEVICE_LOST`）。
   - 環境變數：
     - **MiniMax-H3**：`OMNIXPU_ENABLE=1`、`OMNI_ATTN_BACKEND=torch`、`OMNIXPU_DYNAMIC_VRAM_INTER_TILE_RECLAIM=1`、`OMNIXPU_DYNAMIC_VRAM_TORCH_CACHE_TRIM=1`
     - **⚠️ LTX-2.5**：**必須設 `OMNIXPU_ENABLE=0`**！開啟 OmniXPU 會導致 LTX 畫面出現嚴重泥沙／黏土偽影。
       - **2026-12-09 Linux 更正**：真正原因是 **DynamicVRAM（aimdo）**，不是 OmniXPU 本身。開著時 LTX 幾乎不理提示詞（短提示詞只出「廚房女生」、長提示詞出泥沙／黏土畫面）。逐項排除後確認：關掉 OmniXPU 各子功能、改 torch 注意力都無效；只要 `--disable-dynamic-vram` 就正常。`deploy/comfyui/docker-compose.yml` 已預設關閉（`COMFY_DYNAMIC_VRAM`），H3 實測速度、畫面不變、無 OOM。
6. **SYCL 碎片回收與 `DEVICE_LOST` 自動恢復**：
   - 呼叫 ComfyUI `POST /free` 只會卸載模型，**不會**回收底層 SYCL 配置器碎片。
   - 批次算片必須**每 5 鏡強制重啟一次 ComfyUI Sidecar**（原本 15 鏡太長，第 8 鏡就會掉卡）。
   - 單鏡需設 **15 分鐘逾時保護**；一旦遇 `UR_RESULT_ERROR_DEVICE_LOST` 或失敗，**絕對不可繼續往壞掉的 Sidecar 送下一鏡**（會直接死鎖甚至把系統拖垮），必須先 `stop()` → 冷卻 3 秒 → 重啟 Sidecar 後再重試。
7. **單鏡幀數與 VRAM 的平衡**：
   - 241 幀（10 秒/鏡）對 12 GB VRAM 激活顯存壓力很大（實測 ~3.3 分鐘/鏡）。
   - 日常長片建議預設 **121 幀（5 秒）** 或 **73 幀（3 秒）**，穩定度大幅提升且剪輯節奏更好。

### C. 模型搭配與 Workflow 地雷
8. **只走方案 B（ComfyUI），不用方案 A（NCNN）**：
   - UI 與預設引擎全面鎖定 **ComfyUI（Wildersa OmniXPU）**，移除方案 A 與外部引擎切換。
9. **「跳過預覽直接算片」選項必備**：
   - 在 ④ 一鍵產出提供「跳過預覽直接算片」勾選框（預設讓使用者自選），避免 B580 每次都要先花時間算分鏡預覽圖。
10. **MiniMax-H3 FL2VA 編碼器視覺塔防呆（重大地雷）**：
    - **T2VA（純文字生影片，例如跳過預覽 + `Cut`）**：可使用 `Sakura`（14.05 GB）或 `ultra-heretic`（16.58 GB）。
    - **FL2VA（圖生影片，例如有開預覽圖或 `Continue` 延續上一鏡）**：**必須自動切換為含視覺塔的 `qwen3vl_32b_minimax_h3-Q4_K_M.gguf`**！若誤用純文字／無對應視覺塔的編碼器，會在 `qwen3vl.py` 噴 `mat1 and mat2 shapes cannot be multiplied (960x1152 and 3456x1152)`。
11. **MiniMax-H3 預設 LoRA 與加速組合**：
    - 解析度 `640×352`、`scheduler_points = 4`（4 步取樣）
    - LoRA 1：`minimax_h3_fl2v_turbo_4step_v1.0_768p_comfyui_bf16.safetensors`（scale `1.0`）
    - LoRA 2：`MysticXXX_MMH3-V5.safetensors`（scale `0.65`；備用 V4）
    - ❌ **不建議換 `HyperFlow H3 Flash`**：需裝額外客製節點、仍吃 32B Qwen3-VL TE，且**不相容 `MysticXXX_MMH3-V5`**。
12. **其他已踩過的程式細節**：
    - **LTX-2.5 空白 negative**：`cfg == 1.0` 時節點 `"6"` 必須改用 `ConditioningZeroOut`（接正條件輸出），不要用 `CLIPTextEncode { text: "" }`，每鏡可省 **~45 秒**。
    - **Seed 超過 JS 安全整數**：Rust 產生的 64-bit seed 需遮罩在 `(1u64 << 53) - 1` 內，避免前端 JSON 存檔四捨五入。
    - **子進程 Pipe 讀取**：讀取 ComfyUI stdout/stderr 務必用原始位元組 chunk 讀取 + lossy UTF-8 + 處理 `\r`（`tqdm` 進度條）+ 單行長度上限，並注入 `PYTHONUTF8=1`、`PYTHONIOENCODING=utf-8:replace`，防止 `tqdm` 噴斷管錯誤 `OSError: [Errno 22]`。

---

## 2. 模型重抓完整清單（放置於 `~/comfy-models/`）

### A. 必抓：MiniMax-H3 主力影片套餐

| 優先度 | 相對路徑與精確檔名 | 大小 | 用途與來源備註 |
| :---: | :--- | ---: | :--- |
| **必抓** | `diffusion_models/minimax_h3_fl2va_pruned-Q4_K.gguf` | 10.64 GB | MiniMax-H3 影片擴散主模型（主力） |
| **必抓** | `vae/minimax_h3_video_vae_fp16.safetensors` | 4.85 GB | MiniMax-H3 視訊 VAE |
| **必抓** | `vae/minimax_h3_audio_vae_fp32.safetensors` | 0.56 GB | MiniMax-H3 音訊 VAE |
| **必抓** | `loras/minimax_h3_fl2v_turbo_4step_v1.0_768p_comfyui_bf16.safetensors` | 1.82 GB | 4 步加速 LoRA（scale `1.0`） |
| **必抓** | `loras/MysticXXX_MMH3-V5.safetensors` | 0.28 GB | 主力風格 LoRA（scale `0.65`），Hugging Face：`Serenak/chilloutmix` |
| **必抓（FL2VA）** | `text_encoders/qwen3vl_32b_minimax_h3-Q4_K_M.gguf` | 16.97 GB | **含視覺塔**，有預覽圖或 `Continue` 圖生影片時必備 |
| **必抓（優先測試）** | `text_encoders/Sakura-MiniMax-H3-TextEncoder-Uncensored-Q4_K_M-14.05GiB.gguf` | 14.05 GB | 無審查 T2VA 文字編碼器（比 Q5 省 ~2.5 GB） |
| 選抓（對照組） | `text_encoders/qwen3-vl-32b-ultra-heretic-minimax-h3-q5_k_m.gguf` | 16.58 GB | 原預設 T2VA 無審查編碼器；若 `Sakura` 實測滿意可免抓 |
| 選抓 | `loras/MysticXXX_MMH3-V4.safetensors` | 0.14 GB | 備用 V4，Hugging Face：`matheus58457/minimax-h3-loras` |
| 選抓 | `loras/pi_h3_4step_adapter.safetensors` | 0.47 GB | 備用 4 步加速適配器 |
| 選抓 | `loras/AfterMidnight_ref2va_h3_sexytime_rank64-v1.2.safetensors` | 1.11 GB | 備用 Ref2VA LoRA |

### B. 必抓：分鏡腳本生成 LLM（①② 企劃與劇本）

| 優先度 | 相對路徑與精確檔名 | 大小 | 用途 |
| :---: | :--- | ---: | :--- |
| **必抓** | `llm/gemma-4-12B-it-heretic-Q4_K_M.gguf` | 6.87 GB | 供 `llama-server`（Vulkan）產大綱、分鏡中文與英文提示詞 |

### C. 強烈推薦選抓：LTX-2.5 穩定備援套餐（已實測 B580 60 鏡 / 10 分鐘 0 OOM、~97 秒/鏡）

| 優先度 | 相對路徑與精確檔名 | 大小 | 用途 |
| :---: | :--- | ---: | :--- |
| 推薦選抓 | `diffusion_models/ltx25_uncensored_v1.1-Q4_K_M.gguf` | 13.21 GB | LTX-2.5 無審查主模型 |
| 推薦選抓 | `text_encoders/gemma4_12b_ltx25_uncensored-Q4_K_M.gguf` | 6.99 GB | LTX-2.5 文字編碼器（僅 7 GB，最省記憶體） |
| 推薦選抓 | `vae/ltx25_uncensored_video_vae.safetensors` | 1.37 GB | LTX-2.5 視訊 VAE |
| 推薦選抓 | `vae/ltx25_uncensored_audio_vae.safetensors` | 0.34 GB | LTX-2.5 音訊 VAE |

### D. 選抓：MiniMax 靜態生圖與實驗性 VAE

| 優先度 | 相對路徑與精確檔名 | 大小 | 用途 |
| :---: | :--- | ---: | :--- |
| 選抓 | `diffusion_models/minimax_h3_image_pruned-Q4_K_M.gguf` | 10.64 GB | MiniMax 靜態生圖模型（T2I） |
| 選抓 | `vae/minimax_h3_image_vae_fp16.safetensors` | 1.09 GB | MiniMax 靜態圖片 VAE |
| 選抓 | `vae/MiniMaxH3/minimax_h3_video_vae_int8_convrot.safetensors` | 2.62 GB | 實驗性 INT8 視訊 VAE |

---

## 3. Debian 13 (Trixie) 從零建置步驟

### Step 1：安裝系統與 Intel Arc B580 驅動
```bash
# 確認核心 >= 6.12 且抓到 Arc B580 (8086:e20b)
uname -r
lspci -nn | grep -iE 'vga|display|e20b'

# 啟用 non-free-firmware 後安裝韌體與 Vulkan / Level Zero 驅動
sudo apt update
sudo apt install -y firmware-intel-graphics mesa-vulkan-drivers vulkan-tools libze1 intel-opencl-icd git python3-venv build-essential cmake pkg-config

# 加入 GPU 群組（需重新登入）並關閉休眠
sudo usermod -aG render,video $USER
sudo systemctl mask sleep.target suspend.target hibernate.target hybrid-sleep.target
```
> 若 Debian 內建套件版本抓不到 XPU，請依 Intel 官方 Linux Compute Runtime 指南安裝新版 `intel-level-zero-gpu` `.deb` 套件。

### Step 2：建置 ComfyUI + Wildersa OmniXPU 環境
```bash
mkdir -p ~/xpu-opt ~/comfy-models/{diffusion_models,text_encoders,vae,loras,llm}
cd ~/xpu-opt

python3 -m venv venv-wildersa
source venv-wildersa/bin/activate

pip install --upgrade pip
pip install torch torchvision torchaudio --index-url https://download.pytorch.org/whl/xpu
pip install av

# 必做驗收：必須印出 Intel(R) Arc(TM) B580 Graphics 與 ~11.x GB
python -c "import torch; print(torch.xpu.is_available(), torch.xpu.get_device_name(0), [round(x/1024**3,2) for x in torch.xpu.mem_get_info()])"

git clone https://github.com/comfyanonymous/ComfyUI.git ComfyUI-wildersa
pip install -r ComfyUI-wildersa/requirements.txt

cd ComfyUI-wildersa/custom_nodes
git clone https://github.com/city96/ComfyUI-GGUF.git
pip install -r ComfyUI-GGUF/requirements.txt
git clone https://github.com/wildersa/ComfyUI-Intel-Arc-XPU.git
```

### Step 3：建置 `llama.cpp`（Vulkan 後端，供 Gemma-4 12B 寫腳本）
```bash
cd ~/xpu-opt
git clone https://github.com/ggml-org/llama.cpp.git
cd llama.cpp
cmake -B build -DGGML_VULKAN=ON
cmake --build build --config Release -j $(nproc) --target llama-server
```

---

## 4. 重建完成後的驗收測試順序

1. **Test 0（硬體確認）**：`torch.xpu.get_device_name(0)` 必須為 `Intel(R) Arc(TM) B580 Graphics`（不可是 UHD 770），且簡易矩陣乘法通過。
2. **Test 1（MiniMax-H3 主力套餐 2 分鐘 E2E）**：
   - 使用 `minimax_h3_fl2va_pruned-Q4_K.gguf` + Turbo 4-step (`1.0`) + `MysticXXX_MMH3-V5` (`0.65`)、`640×352`、`--reserve-vram 3`、每 5 鏡重啟 ComfyUI、**跳過預覽直接算片**。
   - 驗證 2 分鐘（12 鏡 × 241f，或先以 24 鏡 × 121f 驗穩）全數成功、`0` 掉卡，並自動合成含音軌的 2 分鐘 MP4。
3. **Test 2（`Sakura` 14.05 GB Text Encoder 實測）**：
   - **2A（T2VA）**：套用 `Sakura-MiniMax-H3-TextEncoder-Uncensored-Q4_K_M-14.05GiB.gguf` 跑 1–2 鏡，確認編碼無報錯、記錄耗時／顯存峰值與畫質。
   - **2B（FL2VA 防呆）**：保持選 `Sakura` 但跑 1 鏡圖生影片（有首幀圖／`Continue`），確認系統自動切回 `qwen3vl_32b_minimax_h3-Q4_K_M.gguf` 不報矩陣形狀錯誤。
4. **Test 3（LTX-2.5 備援對照）**：若 MiniMax-H3 241f 壓力仍高，改測 `121f` 或切換 LTX-2.5（`OMNIXPU_ENABLE=0` + `ConditioningZeroOut`）。

---

## 5. `docs/` 目錄整理索引（備份整個 `docs/` 即可保留全部規格與紀錄）

- **核心交接總檔（本檔）**：`docs/MASTER-HANDOFF-DEBIAN-REBUILD.md`
- **架構與規格**：`docs/00-requirements.md`、`docs/01-architecture.md`、`docs/SPEC_WEB_UI.md`、`docs/ROADMAP.md`、`docs/PROGRESS.md`、`docs/b580-optimization-proposal.md`、`docs/architecture-workflow.html`
- **各階段設計文件**：`docs/phases/P0-*.md` ～ `docs/phases/P13-*.md`（核心簡化分鏡流程見 `docs/phases/P11-storyboard-simplified.md`）
- **測試範例腳本**：`docs/fixtures/p11-dog-kitten.md`
- **實測報告與細節**：`docs/reports/p11-storyboard-flow/ISSUES.md`、`TEST-HANDOFF-2026-12-08.md`、`DEBIAN-REBUILD-HANDOFF-2026-12-08.md`、`HANDOFF-2026-12-08.md`
- **架構審查紀錄**：`docs/review/*.md`
