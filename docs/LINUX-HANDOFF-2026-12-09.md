# H3 Studio — Linux（Debian 13）環境交接文件（2026-12-09）

> **定位**：記錄 Windows → Debian 13 重建後的**實際狀態、實測結論、已知問題與建議事項**。  
> 與舊文件的關係：[`archive/MASTER-HANDOFF-DEBIAN-REBUILD.md`](archive/MASTER-HANDOFF-DEBIAN-REBUILD.md)（Windows 時期的踩坑與模型清單）仍有效，但「建置步驟」以本文件為準；[`archive/LINUX-REWRITE-PLAN.md`](archive/LINUX-REWRITE-PLAN.md)（Rust 重寫計畫）暫緩，部分決策已被本文件取代（見 §7）。

---

## 0. 一頁摘要

- **MiniMax-H3 在 Linux + Docker（`intel/llm-scaler-omni`）上已可正式使用**：文生影片（T2VA）、圖生影片（FL2VA）、LoRA、連續多鏡全部通過。
- **同設定下比 Windows 快約 2.5 倍**（241 幀：Windows 214–254 秒 → Linux 87–95 秒），且連續 8 鏡零掉卡、每步耗時不漂移。
- 需要一個**自製修補**才能載入 MiniMax-H3 的 GGUF（image 內的 GGUF loader 太舊），已用唯讀掛載方式套用，image 本身未改。
- **LTX-2.5 能跑但不會照提示詞生成**，原因未解（疑似 Gemma4 GGUF 文字編碼器與 ComfyUI 0.45 的對應問題）。暫不建議使用。
- **GPU 出錯後 ComfyUI 會卡死**，必須重啟容器——自動化流程一定要處理。
- 目前操作方式：瀏覽器經 Tailscale 開 ComfyUI（`http://100.111.96.126:8188`），使用已做好的 workflow。Rust 長片自動化 App 暫緩。

---

## 1. 目前環境

### 1.1 主機

| 項目 | 值 |
|---|---|
| 機器 | NUC13SBBi9（i9-13900K、64 GB DDR5），**遠端主機**（勿做需要實體操作或重開機的變更） |
| OS / Kernel | Debian 13（Trixie），kernel `7.3.4+deb13-amd64`（backports）；6.12 舊 kernel 仍保留可回退 |
| 獨顯 | Intel Arc B580 12 GB，PCI `0000:03:00.0`，`/dev/dri/card1`、`renderD129`，驅動 `xe` |
| 內顯 | UHD 770，`card0`、`renderD128`（**不傳進容器**） |
| 韌體 | `firmware-intel-graphics` 20260916（bpo）；GuC 70.72.1、HuC 8.2.10、DMC 2.6 |
| 主機套件 | `docker.io` 26.1.5、`docker-compose` 2.26、`vulkan-tools`、`ffmpeg`、`intel-gpu-tools`、`python3-venv` |
| 使用者群組 | `ivan` 已加入 `render`、`docker`、`video`（SSH 重新登入後免 sudo 用 docker） |
| 休眠 | `sleep/suspend/hibernate/hybrid-sleep.target` 已 mask |
| 遠端存取 | Tailscale，主機 IP `100.111.96.126` |
| 磁碟 | 根目錄 ext4（LVM）443 GB；原 NTFS 碟（`nvme0n1p1`）資料已全數搬出，可格式化 |

### 1.2 ComfyUI（Docker）

| 項目 | 值 |
|---|---|
| Image | `intel/llm-scaler-omni:0.2.0-b3`（ComfyUI 0.45.0、Torch 2.14.0+xpu、omni_xpu_kernel 0.2.0b3+torch214.bmg、Kitchen 0.2.41、AIMDO 0.6.0） |
| 設定檔 | `deploy/comfyui/docker-compose.yml`（容器名 `h3-comfyui`，`restart: unless-stopped`，開機自動啟動） |
| GPU | 只傳入 B580（`card1`、`renderD129`）→ 容器內看不到內顯，根除「靜默退回 UHD 770」地雷 |
| 網路 | `--listen 127.0.0.1,100.111.96.126`：只開本機與 Tailscale，**不對外**（ComfyUI 無登入機制） |
| 記憶體設定 | DynamicVRAM 開啟（官方 entrypoint 預設）、`OMNI_COMFYUI_RESERVE_VRAM_GB=3`、`MONO_DECODE_XPU=0`（關掉會搶 VRAM 的 Qwen3.5-9B 提示詞增強） |
| 注意力後端 | `OMNI_ATTN_BACKEND=${OMNI_ATTN_BACKEND:-auto}`（auto＝CUTE kernel；可臨時 `OMNI_ATTN_BACKEND=torch docker compose up -d`） |
| GGUF 修補 | `deploy/comfyui/patches/loader.py` 唯讀掛到 `custom_nodes/ComfyUI-GGUF-XPU/loader.py`（§2） |
| B580 kernel profile | OmniXPU 偵測為 `b580-v1`（官方標示 **experimental**，功能正常） |

### 1.3 目錄

```text
/home/ivan/Project/h3-studio/
├─ models/                 # 全部模型（113 GB，已逐檔 checksum 驗證），唯讀掛進容器 /models/host
├─ comfy-data/
│  ├─ input/               # LoadImage 用（例：puppy_last.png）
│  ├─ output/              # 產出影片（test/、bench/、compare_te/、attn_torch/、ltx_debug/）
│  └─ user/default/workflows/  # ComfyUI 網頁「工作流程」清單
├─ deploy/comfyui/
│  ├─ docker-compose.yml
│  ├─ patches/{loader.py, gguf-xpu-loader-minimax.patch}
│  └─ tests/               # 測試腳本與 results/suite-results.jsonl
└─ docs/
/home/ivan/ntfs-backup/{SteamLibrary,TMP}   # 原 NTFS 碟其他資料（已驗證）
```

### 1.4 ComfyUI 內可用的 workflow

| 名稱 | 內容 | 狀態 |
|---|---|---|
| `H3 MiniMax T2VA (文生影片 5s)` | 640×352、124 幀、4 步、Turbo 4-step 1.0 + MysticXXX V5 0.65、qwen3vl_32b TE | ✅ 可用 |
| `H3 MiniMax FL2VA (圖生影片 5s)` | 同上 + `LoadImage` 首幀 | ✅ 可用 |
| `H3 LTX-2.5 T2V (5s)` | 640×384、121 幀、8 步 ManualSigmas、CFG 1 + ConditioningZeroOut | ⚠️ **不照提示詞**（§5.1），勿用 |
| `minimax_h3_*_gguf`（3 個） | 舊 Windows 時期的官方範本 | 參考用 |

workflow 由 `tests/make_ui_workflows.py` 在真實 ComfyUI 前端產生，並逐項驗證「API 設定 ↔ UI workflow」來回轉換一致。

---

## 2. 必要修補：GGUF loader

- **問題**：image 內 `ComfyUI-GGUF-XPU`（2026-07 版）不支援：
  1. MiniMax-H3 擴散模型（無 `general.architecture` 標記，需依 tensor 名稱 `adaln_t_table` / `audio_patch_proj.*` 判定）
  2. 無架構標記但含視覺塔的文字編碼器（`qwen3vl_32b_minimax_h3`、`Sakura`）→ `comfy_native` 模式
  3. `gemma4` 架構（LTX-2.5 文字編碼器）
- **症狀**：`This gguf file is incompatible with llama.cpp!`；或 MiniMax TE 被誤走 Flux 路徑，報 `the JSON object must be str, bytes or bytearray, not NoneType`。
- **修法**：從 Windows 版 `ComfyUI-GGUF/loader.py` 移植上述三處（其餘與 image 版相同），存成 `deploy/comfyui/patches/loader.py`，唯讀掛載。diff 見 `gguf-xpu-loader-minimax.patch`。
- **⚠️ 升級 image 時**：先比對新版 `loader.py` 是否已內建；若無，以 patch 重新套用到新版檔案（不要直接沿用舊檔覆蓋新版）。

---

## 3. 實測結果

所有原始數據：`deploy/comfyui/tests/results/suite-results.jsonl` 與 `/tmp` 測試 log（已整理於下）。MiniMax 一律：Q4_K 主模型、4 步、`res_multistep`、Turbo 4-step 1.0 + MysticXXX V5 0.65。

### 3.1 功能測試（全部通過）

| 測試 | 設定 | 結果 | 總耗時 | 每步 |
|---|---|---|---:|---:|
| MiniMax T2VA（冷啟動） | qwen3vl_32b、640×352×124 | ✅ 畫面切題、有音軌 | 89 秒 | 9.5 秒 |
| MiniMax FL2VA | 首幀＝上一支影片最後一幀 | ✅ 第 0 幀與首幀一致，可無縫接續 | 60 秒 | 9.86 秒 |
| Sakura T2VA | 同 seed 對照 | ✅ | 100 秒（含換 TE 重載） | 9.5 秒 |
| **Sakura FL2VA** | Sakura + 首幀 | ✅ **成功**（Windows 上會 `mat1 and mat2` 崩潰） | 55 秒 | 9.85 秒 |
| 連續 8 鏡 | 8 個不同場景，不重啟 | ✅ 8/8、零 `DEVICE_LOST` | 第 1 鏡 90 秒，之後每鏡 **55 秒** | 9.50–9.53 秒（無漂移） |

記憶體行為（DynamicVRAM）：qwen3vl_32b TE 8.0 GB 在 VRAM／9.4 GB 卸到 RAM；MiniMax DiT 5.0 GB 在 VRAM／6.2 GB 卸到 RAM。主機 RAM 64 GB 足夠。

### 3.2 Sakura vs qwen3vl_32b（4 組同 seed）

人像、動作（滑板）、風景（梯田）、FL2VA 四組：**構圖、細節、畫質幾乎一致**；熱啟動速度相同（51–52 秒）。Sakura 檔案小約 3 GB（14.05 vs 16.97 GB）且無審查。

### 3.3 Linux vs Windows（同設定）

| 項目 | Windows（舊紀錄） | Linux | 倍數 |
|---|---:|---:|---:|
| MiniMax 640×352×241 幀（實際 243），每鏡 | 214–254 秒 | 87–95 秒 | **≈2.5×** |
| MiniMax 241 幀，每步 | — | 17.6 秒 | — |
| LTX 640×384×121，每步 | 7.0 秒 | 2.8 秒 | **≈2.5×** |
| LTX 121 幀，每鏡（熱） | 96–100 秒 | 52–61 秒 | ≈1.7× |
| LTX 640×384×241，每鏡 | 436 秒 | 81 秒（每步 4.5 秒） | ≈5× |

Windows 來源：`reports/p10-ascii-progress/e2e/*/result.json`、`reports/p11-storyboard-flow/evidence/t2v-fast_*.engine.log`、`report_10min_storyboard.html`。

### 3.4 注意力後端實驗（CUTE vs PyTorch）

OmniXPU 的 `OMNI_ATTN_BACKEND`：**Windows 預設 `torch`，Linux 預設 `auto`（使用 Intel CUTE kernel）**。

| 項目 | auto（CUTE） | torch | 差異 |
|---|---:|---:|---:|
| MiniMax 124 幀，每步 | 9.50 秒 | 9.86 秒 | CUTE 快 ~4% |
| MiniMax 241 幀，每步 | 17.6 秒 | 19.15 秒 | CUTE 快 ~8% |
| MiniMax 241 幀，每鏡（熱） | 87 秒 | 102 秒 | CUTE 快 ~15% |
| LTX 121 幀，每步 | 2.8 秒 | 2.84 秒 | 相同 |
| LTX VAE 解碼（tile 512/64/64/16） | ✅ | ❌ `OUT_OF_RESOURCES` | torch 模式需改小 tile（256/32/32/8）才過 |

---

## 4. 速度差異的原因分析

**不是推理引擎不同**：兩邊都是 ComfyUI + PyTorch XPU + OmniXPU。CUTE kernel 只貢獻 4–15%；即使 Linux 改用與 Windows 相同的 torch 注意力，仍快 2 倍以上。

其餘差距的可能來源（推論，Windows 環境已不存在，無法逐項證實）：

1. **顯存管理**：Windows（WDDM）顯存不足時由 OS 換到「共用 GPU 記憶體」，代價高；P11 ISSUES 記錄的「越跑越慢、共用 GPU 記憶體上升」即此現象。Linux 由 DynamicVRAM（AIMDO `native_hook` allocator）明確決定權重放 VRAM 或 RAM。
2. **可用顯存**：Windows 桌面 + WebView2 約佔 1.4 GB VRAM；Linux 上 B580 幾乎全空（11.93 GiB 可用），需卸載的權重較少。
3. **加速元件**：Linux 是 llm-scaler 的主要平台，GGUF 解量化（Kitchen `dequantize_gguf`）、量化矩陣乘、norm 等 OmniXPU adapter 全開；Windows 上 LTX 甚至必須 `OMNIXPU_ENABLE=0`。
4. **版本**：Torch 2.13 → 2.14、Kitchen/AIMDO Linux provider。
5. **流程**（只影響每鏡總時間）：舊 App 每鏡完都 `/free` 卸載模型；本次測試模型常駐。

---

## 5. 已知問題

### 5.1 LTX-2.5 不照提示詞生成（未解）

- 現象：「紅色跑車沿海岸公路」→ 產出男子對鏡頭說話；「小狗跑過草地」→ 草地空拍。畫面乾淨、無 Windows 時期的泥沙破圖。
- 已排除：注意力 kernel（CUTE 與 torch 同 seed 結果相同）；提示詞「完全沒送進去」（同 seed 換提示詞，畫面會變）。
- 推測：`gemma4_12b_ltx25_uncensored-Q4_K_M.gguf` 經修補 loader 的 `gemma4` 分支載入後，與 ComfyUI 0.45 的 LTX 文字編碼器對應不正確（該修補原本搭配 Windows 舊版 ComfyUI）。
- 其他差異：官方範本為兩段式（含 latent 2× upscaler，本機無此模型）且使用 `gemma4-12b-with-proj-ltx-2.5` safetensors TE。

### 5.2 GPU 出錯後 ComfyUI 卡死

- 實例：torch 模式 LTX VAE 解碼 `OUT_OF_RESOURCES` 後，下一個任務卡在「Requested to load LTXAVTEModel_」，GPU 閒置約 28 分鐘、佇列顯示執行中。
- 與 Windows 交接文件的規則一致：**任何 GPU 錯誤後不可再送下一個任務**，必須 `docker compose restart`（或 `up -d --force-recreate`）。

### 5.3 B580 省電（未解，需實體／BIOS）

- 待機功耗約 35 W。CPU PEG 根埠 `00:01.0` 回報 `ASPM not supported`，Linux 無法開啟。
- 6.12 kernel 時期曾因 runtime PM 喚醒造成 xe 錯誤（`DC state mismatch`、`MMIO unreliable`），目前以 `/etc/udev/rules.d/99-arc-no-runtime-pm.rules` 關閉 B580 runtime PM（穩定優先）。
- D3cold：驅動回報此平台不支援。

### 5.4 其他

- `docker logs` 啟動時的 `Could not autodetect AIMDO implementation, assuming Nvidia`、`Torch already imported` 為無害警告。
- MiniMax 幀數需為 17n+5（124＝5.17 秒、243≈10 秒）；LTX 為 8n+1（121、241）。

---

## 6. 建議事項

### 6.1 立即可做

1. **預設文字編碼器改用 Sakura**：畫質與速度和 qwen3vl_32b 相同，且 T2VA／FL2VA 都能用、檔案小 3 GB、無審查。Windows 時期的「FL2VA 必須切回 qwen3vl_32b」防呆在 Linux 上**不再需要**（仍建議保留 qwen3vl_32b 作為備援）。
2. **維持 `OMNI_ATTN_BACKEND=auto`**：較快，且 torch 模式的 LTX VAE 會爆顯存。
3. **日常長度可用到 241/243 幀（約 10 秒）**：每鏡約 90 秒、未見不穩；Windows 時期「建議縮到 121 幀」的限制可放寬，但仍需更長時間的連續測試確認。
4. **`git init` 整個 `h3-studio`**（排除 `models/`、`comfy-data/output/`）並推到私有遠端；另外備份 `comfy-data/user/`（workflow）。這次資料遺失就是沒有版控。
5. **升級 image 的檢查清單**：拉新 tag → 跑官方 `validate_comfyui_image.sh` → 檢查 GGUF loader 修補（§2）→ 跑 `tests/mmh3_t2va_smoke.py` → 跑 `tests/suite.py stability`。

### 6.2 LTX-2.5（二擇一，或暫停）

- **A. 改用官方 safetensors 模型**（建議）：下載官方 LTX-2.5 distilled transformer、`gemma4-12b-with-proj` TE、VAE（約 20–30 GB），用 image 內建的 `video_ltx2_5_t2v` 範本（需另抓 latent upscaler）。ComfyUI 0.45 原生支援，成功率高；但 uncensored 版本不可用。
- **B. 除錯 GGUF 對應**：比對 Windows 舊版 ComfyUI 與 0.45 的 LTX TE key 對應、tokenizer 處理；耗時且不保證成功。
- MiniMax-H3 已足以應付主要需求，LTX 可列為次要。

### 6.3 自動化（未來 Rust 長片 App 或腳本）必須遵守

1. **錯誤即重啟**：任何 `execution_error`（特別是 `OUT_OF_RESOURCES`、`DEVICE_LOST`）→ 停止送單 → 重啟容器 → 等 `/system_stats` 可用 → 重試該鏡。
2. **單鏡逾時**：MiniMax 124 幀熱啟動約 55 秒、243 幀約 90 秒；逾時建議設 10 分鐘，逾時同樣走重啟流程。
3. **定期回收**：8 鏡內未見碎片化；Windows 時期「每 5 鏡重啟」可放寬，建議先設每 20 鏡重啟一次，再以長測（≥60 鏡）決定。
4. **模型常駐**：連續算片時不要每鏡 `/free`（冷載約多 35 秒）；只在切換模型家族（MiniMax ↔ LTX）或換 TE 時才卸載。
5. **LLM 與 ComfyUI 互斥**：寫分鏡的 LLM（未來的 Docker 容器）與 ComfyUI 不可同時佔 VRAM，切換時停掉另一方。
6. 進度可直接用 ComfyUI API：`POST /prompt`、`GET /history/<id>`、`POST /interrupt`、WebSocket 進度事件；參考實作見 `deploy/comfyui/tests/suite.py`。

### 6.4 硬體

- 方便到現場時進 BIOS：開啟 **Native ASPM** 與 **PEG（PCIe x16）ASPM**，並檢查是否有新版 BIOS（目前 `SBRPL579.0066`）；之後再評估移除 runtime PM 停用規則（§5.3）。

---

## 7. 對 `LINUX-REWRITE-PLAN.md` 的修正

| 原計畫 | 現況／修正 |
|---|---|
| L-D2 ComfyUI 跑在 Docker llm-scaler-omni | ✅ 已完成並驗證 |
| L-D3 只傳 B580 進容器 | ✅ 已完成 |
| L-D6 LLM：主機編譯 llama.cpp | ❌ 改為 **LLM 也用 Docker**：優先 `intel/llm-scaler-vllm`（需 safetensors 模型、`sym_int4`、B580 屬實驗性），備案 llama.cpp 官方 Vulkan image；移除 AI Playground 相關 |
| L1 引擎實測 Spike | ✅ MiniMax 部分完成：API workflow 範本即 `tests/suite.py` 的 `mmh3()`；LTX 部分待 §6.2 |
| 每 5 鏡重啟、241 幀過重等 Windows 限制 | 依 §6.3 放寬，待長測確認 |
| 介面：無頭伺服器 + 瀏覽器 | 方向不變；目前先直接使用 ComfyUI 網頁 |

---

## 8. 常用指令

```bash
cd ~/Project/h3-studio/deploy/comfyui
docker compose ps                      # 狀態
docker compose logs -f                 # Log
docker compose restart                 # 出錯或變慢時重啟
docker compose up -d --force-recreate  # 改 compose 設定後套用
OMNI_ATTN_BACKEND=torch docker compose up -d   # 臨時改用 torch 注意力（測試用）

cd tests
python3 -I mmh3_t2va_smoke.py          # 單鏡冒煙測試（約 90 秒）
python3 -I suite.py stability          # 連續 8 鏡穩定度
python3 -I suite.py all                # 全部功能測試
python3 -I compare_te.py               # Sakura vs qwen3vl_32b
python3 -I bench_vs_windows.py         # 與 Windows 同設定對照
# 重新產生 ComfyUI workflow（需 Playwright venv）：
#   <venv>/bin/python make_ui_workflows.py [--sakura]
```
