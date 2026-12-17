# H3 Studio 測試交接文件（2026-12-08）

> **建立時間**：2026-12-08 21:38（UTC+8）  
> **工作區**：`c:\Users\Ivan\Documents\SideProject\h3image`  
> **目標硬體**：Intel Arc B580（12 GB VRAM）、Intel i9-13900K、64 GB DDR5  
> **已安裝測試版本**：`C:\Users\Ivan\AppData\Local\H3 Studio\h3-studio.exe`（已包含最新補丁，透過 NSIS 安裝完成）  
> **前序脈絡**：[HANDOFF-2026-12-08.md](file:///c:/Users/Ivan/Documents/SideProject/h3image/docs/reports/p11-storyboard-flow/HANDOFF-2026-12-08.md)、[ISSUES.md](file:///c:/Users/Ivan/Documents/SideProject/h3image/docs/reports/p11-storyboard-flow/ISSUES.md)

---

## 1. 目前狀態摘要

### 已完成並打包進安裝版的修補（單元測試全綠）
1. **UI 預設與 Plan B 專屬**：移除方案 A / 外部按鈕；啟動預設 ComfyUI（Wildersa 方案 B）+ `minimax_h3_fl2va_pruned-Q4_K.gguf` + 自動掛載 `minimax_h3_fl2v_turbo_4step_v1.0_768p_comfyui_bf16.safetensors`（1.0）與 `MysticXXX_MMH3-V5.safetensors`（0.65）。
2. **「跳過預覽直接算片」功能**：④ 一鍵產出新增勾選框 `[data-testid="skip-previews-toggle"]`，可跳過分鏡預覽直接以 T2VA 產片。
3. **Windows 斷管修復（`OSError: [Errno 22]`）**：[comfy_sidecar.rs](file:///c:/Users/Ivan/Documents/SideProject/h3image/crates/h3-runner/src/comfy_sidecar.rs) 改用 `spawn_lossy_pipe_drain()` 並注入 `PYTHONUTF8=1`、`PYTHONIOENCODING=utf-8:replace`（已在 7 鏡實測確認 0 發生）。
4. **B580 長跑防呆與自動恢復補丁**（**待真卡驗證**）：
   - `--reserve-vram` 從 `2` 調升至 `3` GB（[comfy_sidecar.rs](file:///c:/Users/Ivan/Documents/SideProject/h3image/crates/h3-runner/src/comfy_sidecar.rs#L377-L379)）
   - `WORKER_RECYCLE_INTERVAL` 從 `15` 降為 `5`（每 5 鏡重啟 ComfyUI 清 SYCL 碎片，[storyboard_commands.rs](file:///c:/Users/Ivan/Documents/SideProject/h3image/src-tauri/src/storyboard_commands.rs#L26)）
   - 單鏡 ComfyUI 逾時保護（15 分鐘 `COMFY_SHOT_TIMEOUT_SECS = 900`）
   - 單鏡失敗／`DEVICE_LOST`／逾時後，自動 `comfy_sidecar.stop()` → 冷卻 3 秒 → 重啟 Sidecar 重試（最多重試 2 次）
5. **其他已修問題**：LTX 空白 negative 改 `ConditioningZeroOut`（省 ~45 秒/鏡）、`fresh_seed()` JS 安全整數遮罩（`2^53 - 1`）、MiniMax FL2VA 編碼器自動切回 `qwen3vl_32b_minimax_h3-Q4_K_M.gguf`。

### 為何上一輪續跑失敗（尚未完成真卡驗證）
- `18:13:54` 舊版在 Shot `#8` 發生 `UR_RESULT_ERROR_DEVICE_LOST` 後未重啟 Sidecar，導致 Shot `#9` 卡死並觸發系統意外關機（Event 6008）。
- 之後電腦進入 Modern Standby（`19:06–20:33`），喚醒後 **Intel Arc B580 處於 `CM_PROB_PHANTOM`（PCIe 脫落失聯）**。
- `20:39` 新版續跑測試實際誤跑在 CPU 內顯 **`Intel(R) UHD Graphics 770`** 上，導致 5 鏡皆在 6–13 秒內噴 `UR_RESULT_ERROR_INVALID_ARGUMENT`。**新版補丁尚未真正在 B580 上驗證過。**

---

## 2. 待測項目清單（依執行順序）

### Test 0（前置必檢）：確認 Arc B580 已恢復上線
> **目標**：確認完全關機斷電重開後，B580 已正常掛載且 PyTorch XPU 抓到的是 B580 而非內顯。

**執行指令（PowerShell）**：
```powershell
Get-PnpDevice -Class Display | Select-Object Status, FriendlyName, Problem | Format-Table -AutoSize
& 'G:\SwarmUI\xpu-opt\venv-wildersa-py313\Scripts\python.exe' -c "import torch; print('avail=', torch.xpu.is_available(), 'dev=', torch.xpu.get_device_name(0), 'mem_gb=', [round(x/1024**3,2) for x in torch.xpu.mem_get_info()]); x=torch.randn(64,64,device='xpu'); print('matmul=', (x@x).sum().item())"
```

**通過標準**：
- `Intel(R) Arc(TM) B580 Graphics` 顯示 `Status = OK`、`Problem = CM_PROB_NONE`。
- `torch.xpu.get_device_name(0)` 必須顯示 **`Intel(R) Arc(TM) B580 Graphics`**，且可用 VRAM 約 `11.x GB`（**絕對不可是 `Intel(R) UHD Graphics 770`**）。
- 建議同步檢查 Windows「設定 → 系統 → 電源」，將接電時自動睡眠設為「永不」，避免測試途中進 Modern Standby 再次掉卡。

**若未通過**：
- 若仍為 `CM_PROB_PHANTOM`，請**完全關機並斷電 10–15 秒**（含外接顯卡盒電源，若有）再開機；若重開後依然無 B580 或開機後立刻出現 `GSCx64 disabled` 警告，再以 DDU 乾淨重裝 Intel Arc 驅動（目前版本 `32.0.101.9033`）。

---

### Test 1（P0 核心驗證）：MiniMax-H3 Q4_K + 新補丁續跑 2 分鐘分鏡（`#8–#12`）
> **目標**：驗證 `--reserve-vram 3` + 每 5 鏡重啟 Worker + 掉卡自動重啟補丁，能否穩定跑完 241 幀（10 秒/鏡）並自動匯出 2 分鐘 MP4。

**測試標的**：
- 既有分鏡專案：`%APPDATA%\com.h3studio.app\storyboards\sb_1796722097763\project.json`（`小狗爬樹`，12 鏡 × 241 幀，目前 `#1–#7` Done、`#8–#12` Failed）
- 模型配置：`minimax_h3_fl2va_pruned-Q4_K.gguf` + `qwen3-vl-32b-ultra-heretic-minimax-h3-q5_k_m.gguf` + Turbo 4-step (`1.0`) + `MysticXXX_MMH3-V5` (`0.65`)、`640×352`、`241f`、勾選「跳過預覽直接算片」

**執行指令（PowerShell，自動化 CDP 續跑）**：
```powershell
Get-Process h3-studio -ErrorAction SilentlyContinue | Stop-Process -Force
$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = '--remote-debugging-port=9222'
$app = Start-Process -FilePath "$env:LOCALAPPDATA\H3 Studio\h3-studio.exe" -PassThru
Start-Sleep -Seconds 4
node scripts/e2e/p11-skip-preview-2min.mjs --resume sb_1796722097763
Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
```
> 亦可直接開啟桌面捷徑 `H3 Studio`，打開 `小狗爬樹`，確認勾選「跳過預覽直接算片」後按「一鍵產出」。

**通過標準**：
- `sb_1796722097763` 達成 **`12/12 Done`**（`#8–#12` 皆成功），單鏡耗時預期約 **3–4 分鐘**（5 鏡總計約 18–25 分鐘）。
- 預覽圖數量為 **`0`**（確認跳過預覽生效）。
- `0` 次 `OSError: [Errno 22]`、`0` 次系統重開；若偶發 `DEVICE_LOST`，需確認自動重啟 Sidecar 重試能救回。
- 自動匯出最終 2 分鐘 MP4（檢查 `docs/reports/p11-skip-preview-2min/result.json` 與 `project.json` 的 `exported_video_path`，驗證總時長約 120 秒且含視訊＋音訊軌）。

---

### Test 2（P1 使用者指定）：測試 `Sakura-MiniMax-H3-TextEncoder-Uncensored-Q4_K_M-14.05GiB.gguf`
> **目標**：驗證將 Text Encoder 層從 `qwen3-vl-32b-ultra-heretic-minimax-h3-q5_k_m.gguf`（16.58 GB）換成 `Sakura`（14.05 GB，省 ~2.5 GB）後，在 T2VA 與 FL2VA 的相容性、速度與畫質表現。

**模型檔案確認**：
- `G:\comfy-models\text_encoders\Sakura-MiniMax-H3-TextEncoder-Uncensored-Q4_K_M-14.05GiB.gguf`（已存在於磁碟）

**子測項**：
1. **Test 2A（T2VA 純文字生影片 — 實際走 `Sakura`）**：
   - 在單支生成或分鏡設定（跳過預覽 + `Cut`）將文字編碼器改選 `Sakura-MiniMax-H3-TextEncoder-Uncensored-Q4_K_M-14.05GiB.gguf`。
   - 實測 1–2 鏡（建議先測 `121f` 或 `241f`，`640×352`，掛 Turbo 4-step + `MysticXXX_MMH3-V5`）。
   - **檢查點**：
     - ComfyUI `CLIPLoaderGGUF` 與 `MiniMaxH3ImageToVideo` 是否正常通過（無 GGUF 載入錯誤或 tensor shape 錯誤）。
     - 記錄編碼耗時、總耗時、工作管理員「專用／共用 GPU 記憶體」峰值，與 Test 1 的 `ultra-heretic Q5` 對照。
     - 目視檢查生成影片的提示詞遵從度與畫質。
2. **Test 2B（FL2VA 圖生影片防呆回歸）**：
   - 保持設定為 `Sakura`，但執行 1 鏡有首幀圖的任務（有預覽圖或 `Continue` 延續上一鏡）。
   - **檢查點**：確認後端 `maybe_swap_minimax_fl2va_encoder`（[storyboard_commands.rs](file:///c:/Users/Ivan/Documents/SideProject/h3image/src-tauri/src/storyboard_commands.rs#L200-L231)）有自動把該鏡切回 `qwen3vl_32b_minimax_h3-Q4_K_M.gguf`，不會在 `qwen3vl.py` 爆 `mat1 and mat2 shapes cannot be multiplied`。
3. **後續決策**：若 Test 2A 穩跑且畫質不輸 `ultra-heretic Q5`，可考慮把 [form.svelte.ts](file:///c:/Users/Ivan/Documents/SideProject/h3image/ui/src/lib/stores/form.svelte.ts) 與 [modelPairing.ts](file:///c:/Users/Ivan/Documents/SideProject/h3image/ui/src/lib/stores/modelPairing.ts) 的預設 Text Encoder 改為 `Sakura`。

---

### Test 3（P2 條件觸發）：若 Test 1 在 241 幀仍遇 `DEVICE_LOST`
> **觸發條件**：僅在 Test 1 確認跑在 Arc B580 上、套用 `--reserve-vram 3` + 每 5 鏡重啟後，241 幀仍頻繁觸發 `DEVICE_LOST` 時執行。

1. **方案 A（降單鏡幀數，維持 MiniMax-H3 + MysticXXX LoRA）**：
   - 將每鏡預設幀數從 `241f`（10 秒）改為 **`121f`（5 秒）**，測試 2 分鐘短片（24 鏡 × 121f，跳過預覽），確認 VRAM 峰值下降後是否 0 掉卡。
2. **方案 B（切換至 LTX-2.5 輕量 TE 方案）**：
   - 切換主模型為 `ltx25_uncensored_v1.1-Q4_K_M.gguf` + `gemma4_12b_ltx25_uncensored-Q4_K_M.gguf`（TE 僅 6.99 GB），驗證「跳過預覽」以及 `ConditioningZeroOut` 修正後每鏡是否減少 ~45 秒。

---

### Test 4（P2 建議補做的小防呆）
- **開工前 GPU 裝置檢查**：在 `ComfySidecar` 啟動或算圖前，若偵測到系統只有 `UHD Graphics` 而無獨立 Arc GPU（`CM_PROB_PHANTOM`），直接回傳清楚的中文提示（「偵測不到 Intel Arc B580，請完全關機斷電重開機後再試」），避免誤用 CPU 內顯空轉報錯。

---

## 3. 接手注意事項

- **本機沒有 `git`**：改動紀錄請直接比對檔案或參考交接文件。
- **算圖進行中勿改 Rust 原始碼**：勿在 App 算圖時修改 `crates/` 或 `src-tauri/` 或重跑 `tauri build`。
- **勿刪除外部依賴目錄**：`G:\SwarmUI\xpu-opt\`（ComfyUI Wildersa + PyAV 環境）與 `G:\comfy-models\`（模型與 LoRA）皆為執行期依賴。
- **查詢單鏡失敗詳情**：任務日誌位於 `%APPDATA%\com.h3studio.app\jobs\<job_id>\engine.log` 與 `job.json`。
