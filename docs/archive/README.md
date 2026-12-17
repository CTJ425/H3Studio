> **封存文件**：這個資料夾是 H3 Studio 早期（Windows + Rust／Tauri 桌面版，以及 Linux 改寫前的規劃）的規格、進度、審查與測試報告，已不反映目前的架構，只留作歷史紀錄。目前的專案說明見 [根目錄 README](../../README.md)，仍有效的文件見 [docs/README.md](../README.md)。

# H3 Studio — 開發文件索引

H3 Studio 是一個以 **Rust（Tauri v2）** 開發的 Windows 桌面 GUI，用來操作 [nihui/h3-ncnn-vulkan](https://github.com/nihui/h3-ncnn-vulkan)（MiniMax-H3 影音同步生成的 Vulkan 推論引擎），目標硬體為 **Intel Arc B580（12 GB）**。

本資料夾是交給**執行 agent** 的完整施工規格。請依序閱讀並照做。

---

## 給執行 agent 的工作守則（必讀）

1. **閱讀順序**：`00-requirements.md` → `01-architecture.md` → `02-h3-cli-reference.md` → `03-tdd-strategy.md` → `04-verification.md` → `phases/` 依編號執行。
2. **一次只做一個 Phase**。每個 Phase 檔案都有「目標 / 任務 / 測試清單（先寫）/ 完成定義（DoD）/ 驗證指令」。DoD 全部打勾、`scripts/verify.ps1` 全綠，才能進下一個 Phase。
3. **嚴格 TDD**：每個行為先寫會失敗的測試（Red）→ 最小實作讓它通過（Green）→ 重構（Refactor）。規則見 `03-tdd-strategy.md`。不得先寫實作再補測試。
4. **進度回報**：每完成一個 Phase，更新 `PROGRESS.md`（勾選項目、填寫日期、記錄偏離規格之處與原因），並以 `P<n>: <摘要>` 為訊息 commit 一次。
5. **規格與現實不符時**：h3-ncnn-vulkan 的實際輸出格式、參數行為以 **P0 實測結果為準**。在 `02-h3-cli-reference.md` 的「待驗證」條目填入實測結論，並在 `PROGRESS.md` 的「偏離紀錄」寫明。不要憑猜測寫解析器。
6. **需要使用者介入的動作，停下來請使用者處理**，不可自行執行：
   - 下載 h3-ncnn-vulkan 執行檔與模型權重（約 130 GB 以上）
   - 安裝系統層級軟體（Vulkan SDK、驅動、WebView2 等）
   - 任何需要密碼、Token 的操作
7. **不得為了讓測試通過而刪除或弱化測試**。真的需要改測試時，要在 commit 訊息說明原因。
8. 所有程式碼識別字、commit 訊息用英文；文件與 UI 文字可用繁體中文。

---

## 文件清單

| 檔案 | 內容 |
|---|---|
| **[LINUX-HANDOFF-2026-12-09.md](../LINUX-HANDOFF-2026-12-09.md)** | **最新**：Debian 13 + Docker ComfyUI 實際環境、實測結論、已知問題、建議事項 |
| [LINUX-REWRITE-PLAN.md](LINUX-REWRITE-PLAN.md) | Linux Rust 重寫計畫（暫緩；部分決策已由上列交接文件修正） |
| [MASTER-HANDOFF-DEBIAN-REBUILD.md](MASTER-HANDOFF-DEBIAN-REBUILD.md) | Windows 時期踩坑總整理與模型清單 |
| [00-requirements.md](00-requirements.md) | 需求、使用情境、MVP 範圍與非目標、環境事實 |
| [01-architecture.md](01-architecture.md) | 架構、目錄結構、資料模型、IPC 契約、技術決策 |
| [02-h3-cli-reference.md](02-h3-cli-reference.md) | h3-ncnn-vulkan CLI 參數、限制條件、待實測事項 |
| [03-tdd-strategy.md](03-tdd-strategy.md) | 測試金字塔、TDD 流程、fake-h3 測試替身、fixture 規範 |
| [04-verification.md](04-verification.md) | 品質關卡、驗證腳本、B580 實機驗收清單 |
| [PROGRESS.md](PROGRESS.md) | 進度追蹤與偏離紀錄（執行 agent 負責更新） |
| [user-guide/index.html](user-guide/index.html) | 給使用者的 HTML 使用說明（安裝、下載模型、設定、生成、疑難排解、B580 實測時間） |
| [phases/](phases/) | P0～P9 施作階段 |

## 施作階段總覽

| Phase | 名稱 | 需要 GPU / 模型 | 產出 |
|---|---|---|---|
| [P0](phases/P0-environment-spike.md) | 環境確認與 CLI 實測 | ✅（需使用者先下載） | 真實輸出 fixture、CLI 實測結論 |
| [P1](phases/P1-scaffold.md) | 專案骨架與驗證腳本 | ❌ | Cargo workspace、Tauri + Svelte 骨架、`verify.ps1` |
| [P2](phases/P2-core-jobspec.md) | 任務規格、驗證與指令組裝 | ❌ | `h3-core`：`JobSpec`、`validate`、`build_command` |
| [P3](phases/P3-core-parser.md) | 輸出解析與進度追蹤 | ❌（使用 P0 fixture） | `h3-core`：`parse_line`、`ProgressTracker`、記憶體估算解析 |
| [P4](phases/P4-runner.md) | 子行程執行器 | ❌（使用 fake-h3） | `h3-runner`：啟動、串流、取消、Job Object |
| [P5](phases/P5-queue-persistence.md) | 任務佇列與持久化 | ❌ | `JobManager`、設定與歷史紀錄 |
| [P6](phases/P6-tauri-backend.md) | Tauri 後端命令與事件 | ❌ | IPC 命令、事件、TS 型別產生 |
| [P7](phases/P7-frontend.md) | 前端介面 | ❌ | 表單、佇列、Log、影片播放 |
| [P8](phases/P8-real-engine-acceptance.md) | 真引擎整合與 B580 驗收 | ✅ | 實機驗收報告 |
| [P9](phases/P9-packaging.md) | 打包與發佈 | ❌ | Windows 安裝檔 |

P1～P7 都不需要 GPU，可以在模型下載期間進行。P0 若尚未拿到模型，可先完成 P0 的「無模型部分」，P3 先用合成 fixture，等 P0 補齊後再用真實 fixture 回歸。
