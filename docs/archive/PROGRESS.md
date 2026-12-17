# 進度追蹤

> 由執行 agent 維護。每完成一個 Phase：勾選、填日期與 commit、補充偏離紀錄。

## 環境紀錄

| 項目 | 值 |
|---|---|
| h3-ncnn-vulkan release tag | `20261201` |
| exe 路徑 | `G:\h3\h3-ncnn-vulkan-20261201-windows\h3-ncnn-vulkan.exe` |
| 模型目錄 | `G:\h3\h3-ncnn-vulkan-20261201-windows\models\h3`（118.83 GiB，2026-12-05 下載完成） |
| 已下載的模型組（T2VA / FL2VA / Ref2VA） | T2VA（`transformer\fl2va` 核心 + text encoder + video/audio VAE）；FL2VA / Ref2VA 專用檔未下載 |
| 加速 LoRA 檔案 | `G:\h3\loras\pi-H3\pi_h3_4step_adapter\diffusion_pytorch_model.safetensors`（pi-H3 4-step，搭配 `-l 5`） |
| B580 的 `-g` 編號 | `0`（真引擎確認：`[0 Intel(R) Arc(TM) B580 Graphics]`、`[1 Intel(R) UHD Graphics 770]`） |
| `H3_WEIGHT_TMPDIR` 路徑 / 所在磁碟 / 介面 | `G:\h3\tmp`（G: 槽） |
| Intel 驅動版本 | 101.9033（2026-12-04） |
| 系統 RAM | 64 GB（63.58 GB 可用） |

## Phase 狀態

| Phase | 狀態 | 完成日期 | Commit | 備註 |
|---|---|---|---|---|
| P0 環境確認與 CLI 實測 | ☑ 完成（T2VA） | 2026-12-05 | — | 引擎 20261201 + T2VA 模型組 + pi-H3 LoRA 已下載；`-h`、`--estimate-memory`、完整生成、VRAM 不足失敗都已實測，真實輸出收在 `crates/h3-core/tests/fixtures/real/`；FL2VA 於 2026-12-06 補下載並實測成功（R-23） |
| P1 專案骨架 | ☑ 完成 | 2026-12-04 | — | `verify.ps1` 全綠（`git` 未安裝，略過 `git init` 與 commit） |
| P2 任務規格與指令組裝 | ☑ 完成 | 2026-12-04 | — | 55 項測試全過、`insta` 快照已審閱、`h3-core` 無 I/O/async 依賴、`verify.ps1` 全綠 |
| P3 輸出解析 | ☑ 完成 | 2026-12-04 | — | 24 項解析/進度/記憶體/分類測試全過（暫以 synthetic fixture 開發並標註 `PROVISIONAL`，待 P0 補齊真實 fixture 回歸） |
| P4 子行程執行器 | ☑ 完成 | 2026-12-04 | — | `runner_fake` 連跑 5 次全過（含 Job Object drop 與硬結束測試、20 萬行壓測）；無殘留 `fake-h3` |
| P5 佇列與持久化 | ☑ 完成 | 2026-12-04 | — | 26 項測試連跑 5 次全過（狀態機、原子寫入、損毀 JSON、FIFO、取消、批次 Log、啟動復原與暫停佇列、端到端 fake-h3） |
| P6 Tauri 後端 | ☑ 完成 | 2026-12-04 | — | 全部 16 個 IPC 命令與 3 個事件橋接實作完成、`mock_builder` 測試 7/7 全過、TS bindings 全同步、`verify.ps1` 全綠 |
| P7 前端 | ☑ 完成 | 2026-12-05 | — | 在 `tauri dev` 以真引擎走完設定 → 檢查環境 → 填表 → 估算記憶體 → 預覽指令 → 加入佇列 → 佇列進度 → 歷史 → 詳情播放 → 載入參數再生成；截圖收在 `docs/user-guide/img/`。Vitest 23 項全過 |
| P8 實機驗收 | ☑ 完成 | 2026-12-05 | — | 透過 App 用真引擎 + B580 成功生成 640×352×22、640×352×39（pi-H3 4-step）；進度條、中文階段、ETA 倒數、Log、內嵌播放、App 重啟後任務標記中斷且無殘留引擎行程皆確認；832×480×124 以 CLI 生成成功 |
| P9 打包 | ☑ 完成 | 2026-12-05 | — | `tauri build` 產出 `H3 Studio_0.1.0_x64-setup.exe`（2.69 MiB）；`/S` 靜默安裝結束碼 0，安裝到 `%LOCALAPPDATA%\H3 Studio`（含 `uninstall.exe`、開始功能表捷徑），安裝版可啟動並開出 H3 Studio 視窗（安裝版畫面因 computer-use 存取未獲回應而未截圖） |

狀態值：☐ 未開始 ／ ◐ 進行中 ／ ◑ 部分完成（說明缺什麼）／ ☑ 完成

## 偏離紀錄

| 日期 | Phase | 原規格 | 實際做法 | 原因 |
|---|---|---|---|---|
| 2026-12-04 | P1 | `rust-toolchain.toml` 指定 `channel = "1.98.1"` | 指定 `channel = "stable"` | 本機 `stable` 工具鏈已為 `1.98.1`（`stable-x86_64-pc-windows-gnullvm`），避免 rustup 重複下載 |
| 2026-12-04 | P1 | `git init` 與每 Phase commit、`verify.ps1` 用 `git diff` | 略過 `git` 操作；`verify.ps1` 改以目錄 SHA-256 比對（有 `git` 時仍優先用 `git diff`） | 本機未安裝 `git`，且工作守則禁止自行安裝系統軟體 |
| 2026-12-04 | P1 | `verify.ps1` 直接呼叫 `npm` | 呼叫 `npm.cmd` | Windows 預設 PowerShell ExecutionPolicy 封鎖 `npm.ps1` |

| 2026-12-04 | P5 | 預設輸出檔名 `h3_<yyyyMMdd-HHmmss>_<seed>` | `h3_<job-id>_<seed>`，撞名時加 `_2`、`_3`… | 審查 #4：同一秒、相同 seed 的任務會互相覆蓋 |
| 2026-12-04 | P5 / P6 | 輸出目錄整個加入 asset scope | 只逐檔開放 Succeeded 任務的輸出檔 | 審查 #14：避免換目錄後舊目錄、或目錄裡其他檔案被 webview 讀取 |
| 2026-12-04 | P4 | `fake-h3` 輸出假 EBML 標頭 | 內嵌 `fake-scripts/sample.webm`（真的可播放） | 審查 #11 |
| 2026-12-05 | P5 / P7 | `vram_budget_mib` 預設 `0`（auto） | 預設 `9216`（`h3_core::DEFAULT_VRAM_BUDGET_MIB`，前端 `DEFAULT_VRAM_BUDGET_MIB` 同步）；`0` 仍代表 auto | B580 實測：auto 規劃 11306 MiB，桌面程式佔約 1.4 GiB 時在 text encoder 階段顯存不足失敗；9216 可成功生成 |
| 2026-12-05 | P3 | 真實 fixture 依 `02-h3-cli-reference.md` 命名（`run_t2va_small` 640×352×22、`-l 3`） | `fixtures/real/run_t2va_832x480x124_lora4.*`（實際跑的 832×480×124、pi-H3 `-l 5`）；`err_vram_fell_below_auto_budget.stderr.txt` 由失敗那次的實際輸出行重建（原 log 被重跑覆蓋，內容僅保留真實出現過的行）；synthetic fixture 保留作相容測試 | 只有這次真實執行的輸出可用；小尺寸 fixture 需另跑 |
| 2026-12-05 | P2 | 模型檢查以目錄為單位（`processor`、`text_encoder`、`vae`、`audio_vae`、`vision`） | 以檔案為單位，清單取自引擎 README 的 `hf download --include`（T2VA 14 個檔、FL2VA/Ref2VA 再加 `vision` 與 `vae/encoder_spatial.ncnn.*`） | 舊清單在沒有 DiT 權重時也會判定就緒 |
| 2026-12-04 | P1 | `npm --prefix ui run tauri dev` | `.\ui\node_modules\.bin\tauri.cmd dev`（在專案根目錄執行） | 審查 #2：原寫法 Tauri CLI 找不到 `tauri.conf.json` |

## 已知問題

| # | 描述 | 影響 | 暫時處理 |
|---|---|---|---|
| — | 審查 #1～#14 已全部修正（見 `docs/review/2026-12-04-review.md`「修正狀態」） | — | — |
| R-15 | ~~NSIS 安裝程式未實測~~ **已驗證安裝（2026-12-05）**；解除安裝未測（保留安裝版供使用） | — | `%LOCALAPPDATA%\H3 Studio\uninstall.exe` |
| R-16 | ~~ETA 只有單元測試~~ **已用真引擎確認（2026-12-05）**：640×352×39 第 1 步（60.1 s）後顯示剩餘 2:23（= 3×60 s − 已過 37 s），10 秒後倒數為 2:09 | — | — |
| R-18 | **已修正（2026-12-05）**：模型檢查仍是目錄層級的暫定清單（T2VA 完全沒檢查 transformer；FL2VA 要求的 `vision` 以外漏了 `vae/encoder_spatial`）。改為引擎 README 的實際檔案清單，並新增 pi-H3 LoRA 缺 `transformer/pi-h3.safetensors` 的警告（`IssueCode::PiH3SharedWeightsMissing`） | — | — |
| R-19 | **已修正（2026-12-05）**：任務詳情「載入參數到表單」沒有反應——`structuredClone` 遇到 Svelte `$state` proxy 丟 `DataCloneError`。改用 `$state.snapshot`，新增會重現問題的測試 | — | — |
| R-20 | **已修正（2026-12-05）**：佇列的已用時間 / 預估剩餘只在引擎印新行時更新，DiT 一步可達 18 分鐘會整段凍結。改為每秒在前端外推（`liveTiming`），並把引擎階段名轉成中文（`formatStage`） | — | — |
| R-21 | **已修正（2026-12-05）**：新增 LoRA 空白列時顯示「找不到 LoRA 檔案：」（後面空白），改為「請選擇 LoRA 檔案，或移除這一列」；LoRA 列按鈕文字不再折行 | — | — |
| R-22 | 歷史紀錄裡仍有 2026-12-04 審查時用 fake-h3 產生的測試任務 | 只是雜訊 | 可在詳情頁「刪除紀錄」逐筆移除 |
| R-23 | **已解決（2026-12-06）**：下載 FL2VA 額外檔案（vision、`vae/encoder_spatial`、`steps50-video` 與 `pi-h3-4step-video` 調變檔）後，用安裝版 App 跑 FL2VA 640×352×73 + pi-H3 4-step，首幀取自 T2VA 河堤影片最後一幀，成功（988 s）。真實輸出收為 `fixtures/real/run_fl2va_640x352x73_lora4.*`，新增解析測試；FL2VA 的兩個新階段（vision、vae/encoder_spatial）加上中文名稱 | — | — |
| R-24 | **已修正（2026-12-06）**：從開始功能表再點一次 H3 Studio 會開出第二個實例，兩個實例共用同一份任務資料夾，可能同時在 B580 上跑兩個引擎。加上 `tauri-plugin-single-instance`，再次啟動只會把原視窗帶到前面 | — | — |
| R-25 | **已修正（2026-12-06）**：LoRA 清單為空時，表單仍顯示「pi-H3 4-step（-l 5）」下拉選單，看起來像已選好 LoRA；實際送出的任務沒有 LoRA，引擎跑完整 50 步（640×352×73 預估約 2 小時）。改為：沒有 LoRA 時隱藏步數預設並顯示警告「尚未加入 LoRA：引擎會跑完整 50 步…」；「新增 LoRA」直接開檔案選擇器，取消就不留空白列 | — | — |
| R-26 | **已修正（2026-12-06）**：中文提示詞失敗，引擎回報「the conditioning sequence must contain from 1 to 32768 tokens」。原因是引擎用 ANSI 碼頁讀參數（zh-TW 為 CP950/Big5），中文以 Big5 位元組送進 UTF-8 分詞器後全被丟掉；拉丁重音字也會被轉掉（é → e）。改為：參數含非 ASCII 字元時，runner 在 `%APPDATA%\com.h3studio.app\engine-utf8\` 建立一份引擎副本，把 `activeCodePage=UTF-8` 寫進它的 manifest 後再執行（原引擎檔不動，副本依大小與修改時間快取）。`crates/h3-runner/src/utf8_engine.rs`、`tests/utf8_engine.rs`；安裝版實測中文提示詞可正常生成 | — | — |
| R-27 | **新功能（2026-12-06）**：FL2VA 多段。引擎每段上限 345 幀，更長須用中間關鍵幀（規則見 `02-h3-cli-reference.md`）。表單在 FL2VA 改為「首幀 + 段落清單」，每段有提示詞、幀數、結尾圖片，可新增 / 移除；`validate` 檢查每個接點與最後一段結尾；`build_command` 每段送 `-p`、`-f`；佇列 / 歷史顯示「［N 段］」與總幀數。測試：`p2_jobspec.rs` 4 個、`stores.test.ts`、`views.test.ts` 各 1 個。**尚未用真實引擎跑完一支多段影片** | — | — |
| R-17 | ~~P3 解析器對不上真引擎輸出~~ **已修正（2026-12-05）**：新增 `tests/fixtures/real/`（真實 stderr/stdout、`--estimate-memory`、VRAM 不足錯誤），`parse_line` 支援 `DiT n/m <秒> s`、`loading <dir>/<file>`、`DiT load`→「DiT sampling」、`video VAE n/m`、裸輸出路徑、`available VRAM fell below`→OutOfMemory，並把 `key = value` 設定回顯一律當純文字（避免提示詞內容被誤判為錯誤）；`parse_memory_estimate` 優先讀 `Estimated selected peak` 行。新增 8 項測試，`verify.ps1` 全綠 | — | 仍待：透過 App 跑一次真任務目視確認進度條與 ETA（R-16） |

## B580 效能紀錄

| 日期 | 模式 | 尺寸 × 幀數 | 步數 / LoRA | VRAM budget | 前處理（text encoder） | DiT load | DiT 每步 | DiT 合計 | VAE + 封裝 | 總時間 | 峰值 VRAM（取樣） | 峰值 RAM（working set） | 結果 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 2026-12-05 | T2VA | 832×480 × 124（5.17 s） | `-l 5` / pi-H3 4-step | auto（11350） | — | — | — | — | — | 108 s | 10837 MiB | 37382 MiB | ❌ `available VRAM fell below the workspace required by Text encoder`（桌面其他程式佔用約 1.4 GiB） |
| 2026-12-05 | T2VA（App） | 640×352 × 22（0.92 s） | `-l 5` / pi-H3 4-step | 9216 | 99.4 s | 115.9 s | 28.2 s | 112.6 s | 26.5 s | 356.2 s（約 6 分） | — | — | ✅ `h3_20261205-130353-0a41_42.webm`（58 KB） |
| 2026-12-05 | T2VA（App） | 640×352 × 39（1.63 s） | `-l 5` / pi-H3 4-step | 9216 | 95.3 s | 114.8 s | 60.1 s | 240.4 s | 45.1 s | 497.4 s（約 8.3 分） | — | — | ✅ `h3_20261205-131234-34c8_42.webm`（142 KB） |
| 2026-12-05 | T2VA | 832×480 × 124（5.17 s） | `-l 5` / pi-H3 4-step | 9216 | 103.4 s | 119.2 s | 約 1077 s | 4309.3 s | 277.9 s | 4811.7 s（約 80 分） | 9567 MiB | 39127 MiB | ✅ `G:\h3\out\h3_japanese-woman-street_42.webm`（1.95 MB，有音軌） |

指令（CLI 直跑；`H3_WEIGHT_TMPDIR=G:\h3\tmp`）：
`h3-ncnn-vulkan.exe -m <models\h3> -g 0 -t t2va -s 832,480 -f 124 -l 5 -r 42 --vram-budget 9216 --lora <pi_h3_4step_adapter> -p "<prompt>" -o <out.webm>`

觀察：
- 預設 `--vram-budget 0`（auto）會把 B580 的 12 GB 幾乎排滿，桌面上有其他 GPU 程式時會在 text encoder 階段失敗；App 的 VRAM budget 預設已改為 9216 MiB。
- 引擎的進度與耗時都寫在 **stderr**（stdout 幾乎沒內容），解析器需涵蓋 stderr。
- DiT 每步約 18 分鐘，是總時間的 90%；權重分頁（paged）造成大量 RAM↔VRAM 搬移。
