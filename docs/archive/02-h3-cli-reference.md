# 02 — h3-ncnn-vulkan CLI 參考

> 資料來源：[nihui/h3-ncnn-vulkan README](https://github.com/nihui/h3-ncnn-vulkan)（2026-12-04 讀取）。
> **標示「⚠ 待驗證」的條目必須在 P0 以實測結果確認**，並把結論寫回本檔。

## 1. 參數表

| 參數 | 說明 | GUI 對應 | 驗證規則 |
|---|---|---|---|
| `-p TEXT` | 提示詞；FL2VA 多段時每段一個（也可只給一個共用） | 提示詞欄位 / 每段提示詞 | 不可空白；T2VA 一段；FL2VA 每段一個（2026-12-06 起支援多段） |
| `-o PATH` | 輸出檔，副檔名決定格式：`.webm`（VP9 4:2:0 + Opus 48 kHz，有損）或 `.mkv`（VP9 RGB 4:4:4 + FP32 PCM 32 kHz，無損）。預設 `output.webm` | 由輸出目錄 + 檔名自動組成 | 目錄必須存在、可寫入 |
| `-i PATH` | FL2VA 關鍵幀，或 Ref2VA 圖片參考；可重複，**順序有意義** | 首幀圖片 | FL2VA 至少 1 張；檔案存在；副檔名 png/jpg/jpeg/webp ⚠ 待驗證支援格式 |
| `--last-image PATH` | FL2VA 選用的結尾關鍵幀 | 尾幀圖片 | 只有 FL2VA 可用；檔案存在 |
| `-s W,H` | 輸出尺寸 | 寬、高 | 各自為 32 的倍數，範圍 32～4096 |
| `-f N` | 幀數（24 fps），會無條件進位到 17n+5；FL2VA 多段時每段一個 | 幀數 / 秒數 | 對齊後在 22～345（約 0.9～14.4 秒） |
| `-l N` | scheduler 點數（含最後的 0）。預設 50 點 = 49 次 DiT forward；LoRA 預設值可能不同 | 步數 | ≥ 2；UI 顯示「forward 次數 = N − 1」 |
| `-r N` | seed，預設 42 | seed + 隨機按鈕 | u64 ⚠ 待驗證實際接受的範圍（可能只到 u32） |
| `-m DIR` | 模型目錄，預設 `models/h3` | 設定頁 | 目錄存在，且含所選模式需要的檔案 |
| `-g N` | Vulkan 裝置編號，預設自動 | 設定頁 | 開發機有 B580 + UHD 770 兩張 Vulkan 裝置，**必須明確指定** |
| `-t TYPE` | `t2va`（預設）、`fl2va`、`ref2va` | 模式切換 | MVP 只開放 t2va / fl2va |
| `--reference-video PATH` | Ref2VA 影片參考（含音訊），WebM/MKV | 後續 | 最多 3 段 |
| `--reference-audio PATH` | WAV 或 WebM/MKV 音訊參考（FL2VA 實驗性 1 段；Ref2VA 最多 3 段） | 進階選項 | 檔案存在 |
| `--reference-short-edge N` | Ref2VA 圖片短邊，預設 2048 | 後續 | — |
| `--reference-video-short-edge N` | Ref2VA 影片短邊，預設 768 | 後續 | — |
| `--lora PATH` | LoRA 檔，可重複 | LoRA 清單 | 檔案存在 |
| `--lora-scale VALUE` | 強度，**依 `--lora` 的順序**對應，預設 1 | LoRA 強度 | 數量必須與 `--lora` 相同 ⚠ 待驗證：是重複參數還是逗號分隔 |
| `--rough-mode 0~3` | K/V 重用：0 精確（預設）、1 快取文字、2 快取文字 + 參考、3 只在第一步更新 | 進階選項 | 0～3 |
| `--kv-cache-mib N` | K/V 快取上限，預設 6144 | 進階選項 | ≥ 0 |
| `--ram-budget MiB` | RAM 預算，0 = 自動 | 設定頁 | ≥ 0 |
| `--vram-budget MiB` | VRAM 預算，0 = 自動 | 設定頁 | ≥ 0；建議 B580 不超過 11,264 |
| `--estimate-memory` | 只印出記憶體計畫，不推論 | 「估算記憶體」按鈕 | — |
| `--bake-modulations TYPE` | 只產生 modulation bank | **不在 GUI 提供** | — |
| `-h` | 說明 | 環境檢查用 | — |

環境變數：

| 變數 | 說明 |
|---|---|
| `H3_WEIGHT_TMPDIR` | 權重分頁到磁碟時使用的暫存目錄，需數十 GiB 可用空間。**不是 `TMPDIR`**。 |

### FL2VA 多段（2026-12-06 以 `--estimate-memory` 實測 20261201）

| 輸入 | 結果 |
|---|---|
| `-f 362` 或更多 | `a segment supports up to 345 frames. Use intermediate FL2VA keyframes for longer videos` |
| 2 個 `-p`、2 個 `-f`、1～2 張 `-i` | `repeat -p and -f only for FL2VA with intermediate keyframes` |
| 2 個 `-p`、1 個 `-f`、3 張 `-i` | `fl2va requires one -f per pair of adjacent keyframes` |
| 2 `-p`、2 `-f`、3 `-i` | ✅ 2 段 |
| 1 `-p`、2 `-f`、3 `-i` | ✅ 2 段，共用提示詞 |
| 2 `-p`、2 `-f`、2 `-i` + `--last-image` | ✅ 2 段（`--last-image` 算最後一張關鍵幀） |
| 1 `-p`、1 `-f`、2 `-i` | ✅ 1 段，等同首幀 + 尾幀 |

規則：關鍵幀（含 `--last-image`）N 張 → N − 1 段；`-f` 必須剛好 N − 1 個；`-p` 為 1 個或 N − 1 個。GUI 送出：`-i` = 首幀 + 前 N − 2 個接點，最後一段結尾用 `--last-image`，每段各一個 `-p`、`-f`。

## 2. 幀數對齊規則

`normalize_frames(n)`：取不小於 `n` 的最小 `17k + 5`，再夾在 `[22, 345]`。

| 輸入 | 對齊後 | 秒數（÷24） |
|---|---|---|
| 1 | 22 | 0.92 |
| 22 | 22 | 0.92 |
| 23 | 39 | 1.63 |
| 120 | 124 | 5.17 |
| 124 | 124 | 5.17 |
| 345 | 345 | 14.38 |
| 400 | 345 | 14.38 |

⚠ 待驗證：引擎是否接受未對齊的值並自動進位，或直接報錯。GUI 一律送出**對齊後**的值。

## 3. 各模式所需模型檔（用於環境檢查）

| 模式 | 需要的檔案（相對 `-m` 目錄） |
|---|---|
| T2VA | `processor/`、`text_encoder/`、video VAE 與 audio VAE decoder、FL2VA transformer core、`fixed-build` modulation 檔、BF16 50-step `none` bank |
| FL2VA | T2VA 全部 + `vision/`、`vae/encoder_spatial.ncnn.*`、50-step `video` bank |
| Ref2VA | `vision/`、`vae/encoder_spatial.ncnn.*`、`audio_vae/encoder.ncnn.*`、Ref2VA transformer core 與 `fixed-build`、`both` bank；影片參考另需 `vae/encoder_temporal.ncnn.*` |

⚠ 待驗證：P0 下載後，用 `Get-ChildItem -Recurse models\h3` 列出實際檔名，把每個模式「必要檔案」的**精確 glob 清單**寫進本節，`check_environment` 依此實作。

下載來源（由使用者執行）：Hugging Face `nihui-szyl/h3-ncnn`、ModelScope `nihuisyzl/h3-ncnn`。

## 4. B580 記憶體規劃參考（README 預估值，開啟磁碟串流）

| 解析度 | 幀數 | RAM MiB | VRAM MiB | B580（約 11 GB 可用） |
|---|---|---|---|---|
| 640×352 | 56 / 124 / 243 | 1408 | 1408 / 2304 / 3712 | ✅ |
| 832×480 | 56 / 124 / 243 | 1408 | 2048 / 3584 / 5760 | ✅ |
| 1024×1024 | 124 | 1664 | 7424 | ✅ |
| 1280×736 | 56 / 124 / 243 | 1664 | 3584 / 6784 / 12416 | ✅ / ✅ / ❌ |
| 1920×1088 | 56 / 124 / 243 | 3072～3200 | 6784 / 13952 / 26496 | ✅ / ❌ / ❌ |

GUI 規則：`estimate_memory` 結果的 VRAM 超過 `B580_USABLE_VRAM_MIB = 11264` 時顯示 Warning（不擋送出，因為使用者可能接受更多串流）。

## 5. 加速 LoRA 預設（GUI 的「套用建議步數」）

| LoRA | 模式 | 建議 `-l` |
|---|---|---|
| pi-H3 2-step | T2VA / FL2VA | 3（2 次 forward）⚠ 待驗證 |
| pi-H3 4-step | T2VA / FL2VA | 5（4 次 forward）⚠ 待驗證 |
| Pika H3 Flex Turbo | T2VA / FL2VA | 3 / 5 / 9（2 / 4 / 8 次 forward），**必須保留原始檔名** |
| Larry H3 Turbo V4 | T2VA / FL2VA | 7（6 次 forward） |
| 360 Orbit | FL2VA | 29 |

README 說明 LoRA 預設值「可能會改變預設步數」，⚠ 待驗證：不帶 `-l` 時引擎是否會依 LoRA 自動套用。若會，GUI 的步數欄位應允許「自動」。

## 6. 待 P0 實測的輸出格式（解析器依據）

README **沒有**記錄主控台輸出格式。P0 必須擷取以下真實輸出並存成 fixture：

| Fixture 檔名 | 擷取方式 | 用途 |
|---|---|---|
| `help.txt` | `h3-ncnn-vulkan.exe -h` | 環境檢查、確認參數清單 |
| `estimate_832x480x124.txt` | `--estimate-memory -s 832,480 -f 124 -g <B580>` | `parse_memory_estimate` |
| `estimate_1280x736x243.txt` | 同上，超過顯存的案例 | 警告邏輯 |
| `run_t2va_small.stdout.txt` / `.stderr.txt` | 640×352、22 幀、`-l 3` 的完整執行 | `parse_line`、`ProgressTracker` |
| `run_fl2va_small.*.txt` | FL2VA 最小執行 | 同上 |
| `err_missing_model.*.txt` | `-m` 指向空資料夾 | 錯誤分類 |
| `err_bad_size.*.txt` | `-s 100,100` | 錯誤分類 |
| `err_bad_gpu.*.txt` | `-g 9` | 錯誤分類 |
| `exitcodes.md` | 上列每次執行的結束碼 | 成功 / 失敗判定 |

擷取時**分開存 stdout 與 stderr**，保留原始位元組（含 `\r`），不要經過 PowerShell 的字串轉換：

```powershell
$p = Start-Process -FilePath .\h3-ncnn-vulkan.exe -ArgumentList '-h' -RedirectStandardOutput help.stdout.txt -RedirectStandardError help.stderr.txt -NoNewWindow -Wait -PassThru; $p.ExitCode
```

需要從輸出中確認並記錄：
- [ ] 進度行的格式（例如是否有 `step 3/49`、百分比、每步秒數）
- [ ] 是否使用 `\r` 原地刷新
- [ ] 各階段名稱（載入權重、文字編碼、DiT、VAE 解碼、音訊、封裝）
- [ ] 啟動時是否印出所選 Vulkan 裝置名稱（用來顯示「正在使用 B580」）
- [ ] 錯誤訊息的固定前綴或關鍵字
- [ ] 成功與各種失敗的結束碼
- [ ] 輸出是 UTF-8 還是系統代碼頁
