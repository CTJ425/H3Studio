# P0 — 環境確認與 CLI 實測

## 目標

在寫任何產品程式碼前，用真實的 h3-ncnn-vulkan 搞清楚它的實際行為，產出後續解析器與測試替身依據的 **real fixture**。

## 前置（由使用者執行，agent 不可自行下載）

1. 從 [Releases](https://github.com/nihui/h3-ncnn-vulkan/releases) 下載 Windows x86-64 zip，解壓到例如 `D:\h3\h3-ncnn-vulkan\`。
2. 用 `hf download` 下載 **T2VA + FL2VA** 檔案（約 131 GB）到 `D:\h3\h3-ncnn-vulkan\models\h3\`，下載指令照 README。
3. 選用：下載一個 4-step 加速 LoRA（pi-H3 4-step 或 Pika H3 Flex Turbo）。
4. 告訴 agent：exe 路徑、模型路徑、LoRA 路徑、可用的 NVMe 暫存目錄。

> 若模型尚未就緒：先完成下方「無模型任務」，在 PROGRESS.md 標記 P0 為「部分完成」，直接進 P1。模型就緒後回來補完。

## 任務

### 無模型任務

- [ ] T0.1 執行 `vulkaninfo --summary`，記錄每個 GPU 的編號與名稱
- [ ] T0.2 擷取 `-h` 輸出（stdout / stderr 分開、記錄結束碼）→ `help.*.txt`
- [ ] T0.3 用空資料夾當 `-m` 跑一次 → `err_missing_model.*`
- [ ] T0.4 `-s 100,100` → `err_bad_size.*`（若引擎在載入模型前就檢查）
- [ ] T0.5 `-g 9` → `err_bad_gpu.*`
- [ ] T0.6 中文提示詞 + `-m` 空資料夾，確認錯誤訊息或回顯中的中文編碼
- [ ] T0.7 確認 `-h` 中的參數清單和 `02-h3-cli-reference.md` 一致，有差異就更新文件

### 有模型任務

- [ ] T0.8 `--estimate-memory`：832×480×124、1280×736×243、640×352×22，各存一個 fixture
- [ ] T0.9 依序嘗試 `-g 0`、`-g 1` 跑 T0.10 的任務，用工作管理員確認哪個編號是 B580；記錄 h3 是否在輸出中印出裝置名稱
- [ ] T0.10 T2VA 最小執行：`-s 640,352 -f 22 -l 3 -g <B580>`，設定 `H3_WEIGHT_TMPDIR` → `run_t2va_small.*`
- [ ] T0.11 FL2VA 最小執行（首幀用任意 640×352 圖片）→ `run_fl2va_small.*`
- [ ] T0.12 跑到一半手動 Ctrl+C 或結束行程，記錄是否留下不完整輸出檔
- [ ] T0.13 帶加速 LoRA、不帶 `-l`，記錄引擎實際跑了幾步（驗證「LoRA 會改預設步數」）
- [ ] T0.14 `--lora-scale` 寫法：先試「每個 LoRA 各一次 `--lora-scale`」，失敗再試逗號分隔；記錄結論
- [ ] T0.15 `-f 23`（未對齊）是否被接受並自動進位
- [ ] T0.16 `-r` 傳入 `4294967296`（超過 u32）是否被接受
- [ ] T0.17 用 `Get-ChildItem -Recurse models\h3 | Select FullName, Length` 列出實際檔案，整理成 `02` 文件第 3 節的必要檔案清單

## 產出

- `crates/h3-core/tests/fixtures/real/*.txt` 與每個檔案的 `.meta.md`（擷取指令、日期、引擎 release tag、驅動版本、GPU 編號）
- `crates/h3-core/tests/fixtures/real/exitcodes.md`
- 更新 `02-h3-cli-reference.md`：所有「⚠ 待驗證」改成實測結論（保留原文，加上「✅ 實測：...」）
- PROGRESS.md 填入 B580 的 GPU 編號

> P0 時還沒有 Cargo workspace，先把 fixture 放在 `fixtures-staging/`，P1 建好 crate 後移到正確位置。

## 擷取指令範本

```powershell
$exe = 'D:\h3\h3-ncnn-vulkan\h3-ncnn-vulkan.exe'
$out = '.\fixtures-staging'
$env:H3_WEIGHT_TMPDIR = 'D:\h3\tmp'
$p = Start-Process -FilePath $exe -ArgumentList @('-p','"a red fox running in snow"','-s','640,352','-f','22','-l','3','-g','0','-o','D:\h3\out\fixture_t2va.webm') -RedirectStandardOutput "$out\run_t2va_small.stdout.txt" -RedirectStandardError "$out\run_t2va_small.stderr.txt" -NoNewWindow -Wait -PassThru
$p.ExitCode
```

## 完成定義（DoD）

- [ ] 無模型任務全部完成
- [ ] 有模型任務全部完成（或明確標記為延後，並在 PROGRESS.md 說明）
- [ ] `02-h3-cli-reference.md` 第 6 節的檢核項目全部填寫
- [ ] 已知 B580 的 `-g` 編號
