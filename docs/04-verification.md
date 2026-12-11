# 04 — 驗證與驗收

## 1. 品質關卡：`scripts/verify.ps1`

P1 建立此腳本，之後**每個 Phase 結束前都必須全綠**。任一步失敗就停止並以非零結束碼離開。

| # | 檢查 | 指令 |
|---|---|---|
| 1 | Rust 格式 | `cargo fmt --all -- --check` |
| 2 | Rust lint | `cargo clippy --workspace --all-targets -- -D warnings` |
| 3 | Rust 測試 | `cargo test --workspace` |
| 4 | TS 型別同步 | `cargo test -p h3-core export_bindings` 後 `git diff --exit-code -- ui/src/lib/bindings` |
| 5 | 前端型別檢查 | `npm --prefix ui run check`（`svelte-check`） |
| 6 | 前端 lint | `npm --prefix ui run lint`（ESLint + Prettier check） |
| 7 | 前端測試 | `npm --prefix ui run test -- --run` |
| 8 | 建置 | `npm --prefix ui run build` 與 `cargo build -p h3-studio` |

選用參數：
- `-Coverage`：另跑 `cargo llvm-cov --workspace --fail-under-lines 75` 與 `npm --prefix ui run test -- --run --coverage`，並檢查 `03-tdd-strategy.md` 第 7 節的各別門檻。
- `-E2E`：設定 `$env:H3_E2E = '1'` 後跑 `cargo test -p h3-runner --test real_engine -- --ignored --test-threads=1`（需要真模型，見 P8）。

## 2. 每個 Phase 的驗證方式

| Phase | 自動驗證 | 人工驗證 |
|---|---|---|
| P0 | — | fixture 檔案齊全、`02-h3-cli-reference.md` 待驗證項目已填寫 |
| P1 | `verify.ps1` 全綠；在專案根目錄執行 `.\ui\node_modules\.bin\tauri.cmd dev` 能開出視窗且不 panic | 截圖附在 PROGRESS.md |
| P2 | `verify.ps1`；`h3-core` 覆蓋率 ≥ 90% | 審閱 `insta` 快照中的指令是否與 `02` 文件一致 |
| P3 | `verify.ps1`；所有 real fixture 都有解析快照 | 檢查快照中進度事件數量是否等於實際步數 |
| P4 | `verify.ps1`；殭屍行程測試通過 | 用工作管理員確認強制結束測試程式後沒有殘留 `fake-h3.exe` |
| P5 | `verify.ps1` | 手動刪壞 `job.json` 後啟動不崩潰 |
| P6 | `verify.ps1`；bindings 無差異 | — |
| P7 | `verify.ps1`；前端覆蓋率 ≥ 70% | 以 fake-h3 當引擎，在 `tauri dev` 中走過第 4 節的 UI 檢查清單 |
| P8 | `verify.ps1 -E2E` | 第 3 節 B580 實機驗收全部通過 |
| P9 | 安裝檔在乾淨使用者帳號下可安裝、啟動、移除 | 第 5 節發佈檢查清單 |

## 3. B580 實機驗收（P8）

### 3.1 前置條件

- [ ] Intel Arc 驅動版本已記錄（開發機目前為 101.9033）
- [ ] `vulkaninfo --summary` 中 B580 的裝置編號已記錄，且與 h3 的 `-g` 編號一致（P0 確認）
- [ ] 模型放在 NVMe，路徑與磁碟型號、介面（PCIe 3.0 / 4.0）已記錄
- [ ] `H3_WEIGHT_TMPDIR` 指向 NVMe，剩餘空間 ≥ 60 GB
- [ ] 系統 RAM 容量已記錄
- [ ] 其他吃 GPU 的程式（瀏覽器硬體加速影片、遊戲）已關閉

### 3.2 功能驗收

| # | 測試 | 通過條件 |
|---|---|---|
| A1 | 環境檢查頁 | 正確顯示 exe 版本、B580 名稱、T2VA / FL2VA 模型完整、暫存碟剩餘空間 |
| A2 | GPU 指定 | 將 GPU 設為 UHD 770 的編號 → 任務能啟動但極慢或報錯；設回 B580 → 正常。用工作管理員「效能 → GPU」確認實際負載在 B580 |
| A3 | 估算記憶體 832×480×124 | 顯示的數字與 `02` 文件表格同量級；無警告 |
| A4 | 估算記憶體 1280×736×243 | 顯示 VRAM 警告 |
| A5 | T2VA 最小任務（640×352、22 幀、`-l 3`） | 成功；App 內播放有畫面有聲音 |
| A6 | T2VA + 4-step 加速 LoRA，832×480、124 幀 | 成功；進度條步數正確；ETA 合理 |
| A7 | FL2VA 首幀 + 尾幀，832×480、124 幀，加速 LoRA | 成功；影片首尾畫面與輸入圖片一致 |
| A8 | 中文提示詞 | Log 中顯示的提示詞沒有亂碼；影片內容符合描述 |
| A9 | 取消執行中任務 | 5 秒內狀態變為 Cancelled；工作管理員中沒有 `h3-ncnn-vulkan.exe`；GPU 專用記憶體回落；不完整輸出檔已刪除 |
| A10 | 佇列 3 個任務後取消第 2 個 | 第 1、3 個依序完成，第 2 個為 Cancelled 且從未啟動 |
| A11 | 任務執行中從工作管理員強制結束 H3 Studio | `h3-ncnn-vulkan.exe` 隨即消失；重開 App 後該任務顯示 Failed（interrupted） |
| A12 | 從歷史紀錄重跑 A6 | 參數完全相同；相同 seed 的結果一致或極接近 |
| A13 | 暫存碟空間不足（設定指向剩餘空間小的磁碟） | 送出前顯示警告 |
| A14 | `.mkv` 輸出 | 成功；「用外部播放器開啟」可正常開啟 |
| A15 | 長時間執行（50 步、832×480、124 幀，不加速） | 完成且 UI 全程不卡頓；記錄總時間 |

### 3.3 效能紀錄表（填入 PROGRESS.md）

| 測試 | 解析度 | 幀數 | `-l` | LoRA | rough | 每步秒數 | 總時間 | 峰值 VRAM | 峰值 RAM | 備註 |
|---|---|---|---|---|---|---|---|---|---|---|
| A5 | 640×352 | 22 | 3 | — | 0 | | | | | |
| A6 | 832×480 | 124 | 5 | pi-H3 4-step | 0 | | | | | |
| A6b | 832×480 | 124 | 5 | pi-H3 4-step | 3 | | | | | |
| A7 | 832×480 | 124 | 5 | pi-H3 4-step | 0 | | | | | FL2VA |
| A15 | 832×480 | 124 | 50 | — | 0 | | | | | |
| 選做 | 1280×736 | 124 | 5 | pi-H3 4-step | 0 | | | | | |

參考基準（官方，非 B580）：RX 9060 XT 在 832×480、124 幀約 51 秒 / 步。

## 4. UI 檢查清單（P7，用 fake-h3）

- [ ] 寬度輸入 100 → 欄位旁顯示錯誤，送出按鈕停用
- [ ] 幀數輸入 120 → 顯示「將對齊為 124 幀（5.17 秒）」
- [ ] 切到 FL2VA 未選首幀 → 送出按鈕停用
- [ ] 「預覽指令」顯示的字串可直接貼到 PowerShell 執行
- [ ] 送出後切到佇列頁，進度條隨 fake-h3 腳本前進
- [ ] Log 面板自動捲動；手動往上捲時停止自動捲動
- [ ] 取消後狀態立即更新
- [ ] 完成後影片播放器出現（fake-h3 用一個小的範例 `.webm`）
- [ ] 視窗縮到 1280×720 時版面不破
- [ ] 歷史紀錄「載入參數」能完整還原表單

## 5. 發佈檢查清單（P9）

- [ ] `verify.ps1 -Coverage` 全綠
- [ ] P8 實機驗收全部通過且已記錄
- [ ] `tauri.conf.json` 版本號已更新；`CHANGELOG.md` 已更新
- [ ] 安裝檔在另一個 Windows 使用者帳號下安裝、首次啟動設定、執行 A5、解除安裝都正常
- [ ] 解除安裝後不刪除使用者的輸出影片
- [ ] README 註明：本程式不含模型權重；MiniMax-H3 權重適用 MiniMax H3 Community License（含地區與商用限制），使用者需自行確認
