# H3 Studio — EGM v2 自我辯論總結報告（Self-Debate Conclusion）

> **辯論對象**：[2026-12-06-optimization-proposal.md](file:///c:/Users/Ivan/Documents/SideProject/h3image/docs/review/2026-12-06-optimization-proposal.md)（v2，含 GitHub Vulkan 開源生態評估）  
> **基準對照**：[2026-12-06-egm-consolidated-review.md](file:///c:/Users/Ivan/Documents/SideProject/h3image/docs/review/2026-12-06-egm-consolidated-review.md)（v1 審查）  
> **參與辯論角色**：`egm-zoom-out`（PASS WITH NITS）、`egm-design`（FAIL — 1 條 Stage 1 數學／測試回歸 + Stage 2 缺口）、`egm-implementation-readiness`（FAIL — 4 條 Stage 1 實作細節阻斷）  
> **辯論結論**：v2 在**高層架構、YAGNI 範圍控制與 GitHub Vulkan 生態選型**已達成共識；僅餘 **Stage 1 動工前 4 處精確程式碼勘誤**須修正後即可直接開工（Stage 0 與 Stage 1 可並行或先跑 Stage 0）。

---

## 1. v1 → v2 收斂驗證（Blockers 解決進度）

| v1 審查重點 | v2 處置結果 | v2 自我辯論複核結果 |
|---|---|---|
| **A-01** YAGNI（砍 `H3Image` / `ImageToImage` / `sd-cli` video） | 已全部移出核心設計與 Stage 1–2 | ✅ **已關閉**（`zoom-out` 與 `design` 一致認可） |
| **A-02** Stage 0 實機驗證 Gate | 已獨立為前置無碼階段 | ⚠️ **部分關閉**：須在 Stage 0 補測 **FLUX.1 GGUF（`--t5xxl`/`--clip_l`）** 與 **`sd-cli -b N` 批次實測 VRAM** |
| **A-03** `sd-cli` B580 GPU 鎖定 | 已規定 `GGML_VK_VISIBLE_DEVICES` | ⚠️ **Stage 2 補齊**：`EngineSettings` 須區分 H3 `-g` 與 `sd-cli` GPU 索引（因 `ncnn` 與 `ggml-vulkan` 列舉順序可能不同） |
| **A-04** `utf8_engine` DLL 閃退風險 | 已加入 `use_utf8_wrapper` 與 `prepend_exe_dir_to_path` | ⚠️ **實作陷阱抓出**：`CommandPlan.env` 不可直接設 `("PATH", dir)` 覆蓋整個 Windows `PATH`，必須在 `runner.rs` 用 `std::env::var_os("PATH")` + `join_paths` 前置拼接 |
| **A-05** Tagged Enum + 移除 `Eq` + 快照 | 已採 `EngineSpec` Tagged Enum + 移除 `Eq` | ✅ **已關閉**（Stage 2 須確認 `ts-rs` 對 tuple variant tagged enum 之輸出） |
| **A-06 / A-07** 鎖內預約 + 保留 `sysinfo` | 已撤回拆鎖、`read_log_tail_chunked`、`mpsc LogWriter`；保留 `sysinfo` | ✅ **已關閉**（`manager.rs:402-404` 原本即在釋放鎖後 `delete_job_dir`） |
| **A-08 / Stage 1** 編譯、公式與既有測試 | Stage 1 保留 `JobSpec::default()` 但新增 `VideoTokenCliffWarning` | ❌ **新抓出 4 項 Stage 1 必改勘誤**（見第 3 節） |
| **A-09** 安全邊界 & Binary IPC | 已改為 `resolve_allowed_media_path` + Stage 3 `tauri::ipc::Request` | ✅ **方向關閉**（Stage 3 實作時須以 `request.headers()` 讀 `job_id`/`frame_tag`、≤32 MiB、PNG magic、重啟後回復 scope） |
| **A-10** File Boundary | Stage 1 已補齊大多數檔案 | ⚠️ **補齊細節**：Stage 1 須允許修改 `p2_jobspec.rs`；Stage 2 須補入 `runner_fake.rs:22` 與 `crates/h3-core/tests/snapshots/` |
| **A-11** 自包含術語與分段記憶體算術 | §1.1–1.2 完整定義 | ✅ **已關閉** |

---

## 2. 四大核心戰略議題自我辯論結論（Elephant vs. Goldfish）

### 議題 1：`sd-cli` vs `sd-server` vs OpenVINO（生圖主力選型）
- **正方（Elephant）**：以 `leejet/stable-diffusion.cpp` 的 **`sd-cli`** 作為 Stage 2 起點，直接複用現有 `TokioEngineRunner` + `JobObjectGuard`，配合 `-b N` 批次出圖攤提冷啟動。
- **反方挑戰（Goldfish）**：
  1. OpenVINO 雖能吃 B580 XMX，但須轉檔 IR 且欠缺 day-1 Z-Image/FLUX GGUF 與 LoRA 生態，維持拒絕正確。
  2. **`-b N` 在 12 GB B580 有爆顯存陷阱**：Z-Image Turbo Q8_0 DiT（~7.22 GB）+ `1024×1024` 激活值（~1.5–2 GB）在 `-b 2` / `-b 4` 時會倍增 latent 與 VAE 記憶體，極可能觸發 `VK_ERROR_OUT_OF_DEVICE_MEMORY`。
  3. **H3 與 `sd-cli` 互相洗掉 OS Page Cache**：H3 每次跑完 39.3 GiB + 33.9 GiB 會把 `sd.cpp` GGUF 權重全部踢出 64 GB 系統快取，下一次生圖必然承受冷載入。
- **最終共識**：Stage 2 **仍先做 `sd-cli`**（開發風險最低、保證 100% 釋放 VRAM 給 H3），**不可寄望 `-b N` 取代常駐加速**；在 Stage 0 實測單圖冷載入耗時與 `-b 2` 顯存後，若單張重載超過 15 秒，後續才以「閒置逾時／H3 出列前強制驅逐」的短生命週期 **`sd-server`** 替換。另外，Stage 2 佇列捨棄容易矛盾的「同引擎親和」邏輯，僅保留明確規則：**最多連續插隊 N=3 筆 `SdCpp` 短任務到未開始的 `H3Video` 之前**。

### 議題 2：`k4yt3x/video2x`（v6.x Vulkan）640×352 → 2× 放大 vs 原生高解析度 H3
- **正方（Elephant）**：H3 跑 `640×352×73` 僅 ~16.5 分鐘，而 `832×480×124` 暴增到 ~80 分鐘；用 `video2x`（ncnn + Vulkan Real-ESRGAN / RIFE）串流放大 2× 到 `1280×704` 算力經濟性極高。
- **反方挑戰（Goldfish）**：
  1. `video2x` v6 授權為 **AGPLv3**（H3 Studio 為 MIT），不可把二進位打包進 NSIS 安裝檔，只能作為使用者外部下載設定的獨立 CLI。
  2. `h3-ncnn-vulkan` 的 `.webm` 是**有損 VP9 4:2:0**，直接做空間 2× 超解析會放大壓縮塊與閃爍（shimmering）。
  3. 雙 GPU 主機上未指定 GPU 旗標時，`video2x` 可能誤用 UHD 770。
- **最終共識**：**維持將 `video2x` 隔離為 Stage 3 選用外部後處理 RFC（不進 Stage 1–2 核心）**；若未來整合，標準高畫質管線應為 **`H3 輸出無損 .mkv → video2x（明確指定 B580）→ 封裝有損 .webm`**，並驗證 Opus 音軌直通 WebView2 播放。

### 議題 3：UHD 770 WebView2 隔離 + DXGI 動態 VRAM 探測
- **正方（Elephant）**：利用本機閒置的 UHD 770 內顯承載 H3 Studio 視窗，可騰出 B580 ~0.3–0.5 GiB VRAM，並以 DXGI 動態探測可用顯存。
- **反方挑戰（Goldfish）**：
  1. `msedgewebview2.exe` 在 Windows 上是所有 WebView2 App（Teams、Widgets 等）共用的版本化路徑，不應全域設定 `msedgewebview2.exe`，須在 Stage 0 驗證**僅在 Windows 圖形設定指定 `h3-studio.exe` 用 UHD 770** 是否能連帶導引其子 WebView2 GPU 行程。
  2. `h3-ncnn-vulkan` 在 `--vram-budget 9216` 下實測峰值為 `9,567 MiB`（約 +351 MiB Vulkan 開銷），因此即使做 DXGI 動態探測，仍必須保留至少 **1,024–1,400 MiB 安全保留區**，不可貼滿。
- **最終共識**：保留 `--vram-budget 9216` 作為安全預設，在 Stage 0 先實測「僅指定 `h3-studio.exe` 至 UHD 770」的實際 VRAM 釋放效果，再決定是否引入 DXGI 探測。

### 議題 4：Stage 1 能否「零決策」直接開工？
- **審查結論**：Stage 1 整體範圍非常乾淨，但 `egm-design` 與 `egm-implementation-readiness` 透過對照實碼抓出 **4 項實作前必須先修的精確錯誤**（否則照著寫會直接編譯失敗或測試爆炸）：
  1. **`VideoTokenCliffWarning` 公式差了 4 倍且打爆既有測試**：H3 真實 fixture（`832×480×124` = `14430 video` = `26×15×37`；`640×352×73` = `5060 video` = `20×11×23`）證明 H3 空間除數是 **`/ 32`**（不是 `/ 16`），時間分塊為 `5 * ((F - 5) / 17) + 2`（以 `u64` 計算防溢位）。原 v2 寫 `/ 16` 會把建議終稿 `640×352×73` 算成 `16,720 > 6000` 而誤報警告！同時必須明確在 Stage 1 更新 `p2_jobspec.rs:124-132`（`validate_valid_default_has_no_errors`）與 `:180`（`IssueCode` 窮舉 match）。
  2. **`JobFormView.svelte:221-225, 324-328` 過濾掉了警告**：兩處皆寫 `.filter((i) => i.severity === 'Error')`，會導致 `VideoTokenCliffWarning` 在介面上完全隱形；須改為 `.filter((i) => i.code !== 'FramesWillBeAdjusted')` 並依 `severity` 切換樣式。
  3. **跨 crate 測試歸位**：`JobDetail` 與 `Store::load_all_jobs`（產生 `.corrupt`）位於 `h3-runner`，不在 `h3-core`；故 `h3-core/tests/compat_v010.rs` 測 v0.1.0 `EngineSettings`/`JobSpec` 反序列化，而 `job.json` 不觸發 `.corrupt` 測在 `crates/h3-runner/tests/manager.rs`。
  4. **Stage 1 實作細節鎖死（Zero-Decision）**：
     - `applyFastAuditionPreset(settings)` / `promoteToFinalPreset(settings)`：若 `spec.loras` 為空且 `settings.default_loras` 非空，複製 `default_loras` 並分別設 `-l 3` / `-l 5`；若兩者皆空，只改解析度與幀數並維持 `scheduler_points = null`（避免在無加速 LoRA 下跑 2~4 步輸出純雜訊）。
     - `FormStore` 以 `accelerationTouched` 旗標防止覆蓋使用者編輯或 `loadSpec`；`SettingsView.svelte` 明確給出多列 `default_loras`（同表單列）+ `default_scheduler_points` 選配 UI。
     - `manager.rs::log_tail` 先 `let id = id.to_string();` 再以 `.await.ok().and_then(Result::ok).unwrap_or_default()` 處理雙層 `Result`；`runner.rs::start` 改為靜態函式 `resolve_program(utf8_cache, program, args)` 傳入 `spawn_blocking`；移除 `commands.rs` 已淘汰的 `validate_path_within_output_dir` 並使用 `resolve_allowed_media_path`；`jobsStore.remove` 用 `delete next[id]` 通過 TS `noUnusedLocals`。

---

## 3. 最終拍板推薦組合（Intel Arc B580 12 GB + i9-13900K + 64 GB RAM）

| 產出需求 | 推薦引擎與模型 | 關鍵實戰設定 |
|---|---|---|
| **高速生圖 & FL2VA 首幀** | `leejet/stable-diffusion.cpp` (`sd-cli` Vulkan) + **Z-Image Turbo（GGUF Q6_K/Q8_0）** 或 **FLUX.1 GGUF（Q4_K_M~Q5_K_M）** | 強制 `--clip-on-cpu`（利用 64 GB DDR5 + 13900K）、明確鎖定 `GGML_VK_VISIBLE_DEVICES` 至 B580、勿用 `-b N` 硬撐大圖防爆 12 GB |
| **有聲影片試鏡草稿** | `nihui/h3-ncnn-vulkan` + **pi-H3 2-step（`-l 3`）** | `512×288 × 39` 幀（1.63 s），`--vram-budget 9216`，數分鐘內驗證動態與聲音 |
| **有聲影片終稿** | `nihui/h3-ncnn-vulkan` + **pi-H3 4-step（`-l 5`）**（分段 FL2VA） | 單段控制於 `≤ 6,000` video tokens（如 `640×352 × 73` 約 16 分鐘），長片採多段 FL2VA 接續 |
| **高解析度放大 / 補幀（選用外部後處理）** | `k4yt3x/video2x` v6.x（ncnn + Vulkan，AGPLv3 外部呼叫） | H3 輸出無損 `.mkv` → `video2x` 2× 放大至 `1280×704` → 轉存 `.webm` |

**建議立即執行順序**：
1. 先執行 **Stage 0（30 分鐘零寫碼實測）**：實測 `sd-cli.exe`（Z-Image Turbo + FLUX.1 GGUF + `-b 2`）、H3 Defender 排除與 `B:` RAID 0 冷啟動對比、以及 `h3-studio.exe` 指定 UHD 770 效果。
2. 同時（或緊接）將上述 **4 項 Stage 1 勘誤**補入程式碼並執行 **Stage 1（穩定性與快速試鏡修補）**。
3. 取得 Stage 0 真實 fixture 後執行 **Stage 2（`sd-cli` 生圖整合 + 一鍵送入 FL2VA）**。
