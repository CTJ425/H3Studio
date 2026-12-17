# P11 — 分鏡流程簡化：企劃 → 分鏡腳本 → 截圖預覽 → 一鍵產出

> 狀態：**T11.1–T11.6 已實作，單元／元件測試全綠；T11.7 真機 E2E 因 LTX I2V 成片過慢（每鏡 15–31 分鐘）由使用者喊停**（2026-12-08）。問題與根因交接見 `docs/reports/p11-storyboard-flow/ISSUES.md`，報告見同目錄 `index.html`。
>
> T11.0 量測（`docs/phases/P11-tests/t11.0-measurement.json`）：LTX 9 幀預覽冷啟動 262 秒；由預覽當第一幀的 LTX I2V（25 幀）第一幀差 4.08（門檻 8 成立）；MiniMax 22 幀預覽冷啟動 142 秒。MiniMax I2V 量測首次失敗是量測腳本直接送 `enqueue_job`、沒有經過 `maybe_swap_minimax_fl2va_encoder`（Fl2va 必須換成 `qwen3vl_32b_minimax_h3` 視覺編碼器），與產品流程無關；產品路徑由 `build_shot_job_spec` 處理。熱啟動耗時改由 E2E 的預覽步驟實測。
>
> 實作補充：預覽檔名為 `previews/<shot_id>_<毫秒>.png`（避免 WebView 快取舊圖，舊檔會刪除）；重新產生腳本時整個 `previews/` 目錄一併清掉；`allow_storyboard_assets` 加入預覽圖。
> 使用者正在用目前的 app 產出作品；收到使用者的「OK」才開始實作。
> 實作前，Rust 測試放在 `docs/phases/P11-tests/rust/`：`tauri dev` 會監看 `crates/`，在那裡放檔案會讓 app 重新編譯並重啟，中斷使用者的工作。

## 目標

目前分鏡要依序按 1A → 1B → 1C → 算圖 → 匯出，而且只能看完整影片（一鏡 4–5 分鐘）才知道畫面對不對。改成四步：

| 步驟 | 使用者做什麼 | 系統做什麼 |
|---|---|---|
| ① 企劃 | 填大綱、角色與畫風；可貼結構化 Markdown 或匯入 `.md` | 與現在相同，另外支援 MD 預覽與匯入 |
| ② 分鏡腳本 | 按一次「AI 產生分鏡腳本」；之後逐鏡改中文或英文 | 內部依序跑場次藍圖 → 展開分鏡 → 補英文提示詞，只顯示一條進度條 |
| ③ 預覽 | 看每鏡一張截圖；不滿意就「換一張」或修改後重產 | 每鏡用最短幀數算圖，取第 0 幀當預覽圖 |
| ④ 一鍵產出 | 按「一鍵產出」 | 補齊缺少或過期的預覽 → 以預覽圖當第一幀算全部影片 → 合成 MP4 |

## 決策紀錄（2026-12-08 與使用者討論定案）

1. **Markdown**：大綱與角色欄位都支援**結構化 MD**（`#`／`##` 標題分段，例如一個角色一個 `##`），並可**匯入 `.md` 檔**。兩個欄位都有「編輯／預覽」切換。
2. **預覽圖用途**：確認後的預覽圖**當成片第一幀**（I2V），成片從使用者看過的畫面開始。兩個模型的 ComfyUI 流程都已支援第一幀（`__H3_FIRST_FRAME__`：LTX 走 `LTXVImgToVideoInplace`，MiniMax 走 `first_frame`）。
3. **轉場**：AI 產生的鏡頭**一律為 Cut**，每鏡都有預覽圖、都可單獨重算。進階區仍可手動改成 Continue；Continue 鏡頭沒有預覽圖，預覽格顯示「接續上一鏡」。
4. **中英同步**：改中文劇情後，英文提示詞與預覽圖都**標成「已過期」**，按「依中文重寫英文」或「重產預覽」才更新。**不會自動覆蓋**使用者手動改過的英文。
5. **大綱改了要重產腳本**：**全部重產**，按下前跳出確認，告知會丟掉幾個鎖定鏡頭。
6. **一鍵產出遇到缺少預覽的鏡頭**：**先自動補預覽**再算影片，所有鏡頭做法一致；按下前提示有幾鏡尚未確認。
7. **舊按鈕**：1A／1B／1C、分場檢視與「本場」按鈕收進可展開的「進階」區，10 分鐘以上的長片仍可分段控制。

## 調整方式（使用者問「分鏡不是我要的怎麼辦」）

由小到大，每一層只重做受影響的部分：

| 問題 | 操作 | 重做範圍 |
|---|---|---|
| 構圖可以，只是這張不好看 | 預覽格「換一張」（換 `preview_seed`） | 這一鏡的預覽 |
| 這一鏡內容不對 | 改中文 →「依中文重寫英文」；或直接改英文 | 這一鏡的英文與預覽 |
| 很多鏡錯在同一處（如毛色） | 改角色設定 → 出現提示「角色設定已變更：套用到 N 個未鎖定鏡頭」 | 未鎖定鏡頭的英文與預覽 |
| 故事本身不對 | 改大綱 → 出現提示「大綱已變更」→ 重新產生腳本（確認） | 全部鏡頭 |
| 成片後某鏡影片不好 | 該鏡「重算影片」（沿用同一張預覽圖當第一幀，換影片 seed） | 這一鏡的影片 |

「鎖定」表示「這鏡的內容 OK，AI 不要改它」：批次重寫英文、套用角色設定都會跳過鎖定鏡頭；唯一的例外是「重新產生腳本」（決策 5）。
鎖定**不會**讓一鍵產出跳過它：使用者常在預覽階段就鎖定滿意的鏡頭，這些鏡頭當然還要算影片。補預覽與算影片一律只看「影片是否已完成」，已完成的不論是否鎖定都不重算。
（注意：既有 `render_batch(only_incomplete=true)` 會跳過鎖定鏡頭，所以 `storyboard_produce` 不能直接呼叫它，要依 `plan_produce` 的清單逐鏡呼叫 `render_single_shot_inner`。）

## 資料模型（`crates/h3-core/src/storyboard.rs`）

新欄位全部 `#[serde(default)]`，舊專案 JSON 可直接讀入。

```rust
pub struct ShotSpec {
    // …既有欄位…
    /// 預覽圖（最短幀數算圖的第 0 幀），確認後當成片第一幀。
    #[serde(default)] pub preview_image_path: Option<PathBuf>,
    /// 產生預覽時的解析度；與目前軌道（Draft/Final）解析度不同就視為過期。
    #[serde(default)] pub preview_width: Option<u32>,
    #[serde(default)] pub preview_height: Option<u32>,
    #[serde(default)] #[ts(type = "number")] pub preview_seed: u64,
    /// 中文或英文改過、角色設定套用後，預覽圖不再代表目前內容。
    #[serde(default)] pub preview_stale: bool,
    /// 中文劇情改過，英文提示詞還沒依新中文重寫。
    #[serde(default)] pub prompt_stale: bool,
}

pub struct StoryboardProject {
    // …既有欄位…
    /// 產生分鏡腳本當下的大綱與角色設定快照；與目前欄位比對，顯示「已變更」提示。
    #[serde(default)] pub script_premise: Option<String>,
    #[serde(default)] pub script_bible: Option<String>,
}
```

### 純函式（h3-core，可單元測試）

全部放在 `h3_core::storyboard` 模組（測試以此路徑引用）。

```rust
/// 預覽用的最短幀數：與 command.rs / validate.rs 的 is_comfy_ltx 判斷一致
/// （backend == ComfyUi 且 diffusion_model 含 "ltx"，不分大小寫）→ 9；其他 → MIN_FRAMES (22)。
pub fn preview_frames(cfg: &StoryboardRenderConfig) -> u32;

/// 目前軌道的算圖解析度（Draft → draft_width/height，Final → width/height）。
pub fn tier_size(cfg: &StoryboardRenderConfig) -> (u32, u32);

/// 預覽圖可用：有路徑、未過期、解析度等於 tier_size。
pub fn preview_is_fresh(shot: &ShotSpec, size: (u32, u32)) -> bool;

/// 該鏡算影片時的第一幀，優先順序：
/// Continue → 上一鏡 last_frame_path；
/// Cut → 使用者指定的 anchor_image_path → 可用的預覽圖 → None（純 T2V）。
/// （檔案是否存在由呼叫端 build_shot_job_spec 檢查，維持現狀。）
pub fn first_frame_for(shots: &[ShotSpec], idx: usize, size: (u32, u32)) -> Option<PathBuf>;

/// 影片已完成：Done、有 video_path，且不是「目前 Final 但影片是 Draft 算的」。
/// （與 render_batch 的 already_satisfied 相同，但不檢查檔案是否存在，方便純函式測試；
///  指令層在執行前另外檢查檔案。）
pub fn video_satisfied(shot: &ShotSpec, tier: RenderTier) -> bool;

/// 需要產生預覽：Cut、沒有 anchor_image_path、預覽不可用、影片尚未完成。鎖定與否不影響。
pub fn needs_preview(shot: &ShotSpec, size: (u32, u32), tier: RenderTier) -> bool;

/// 一鍵產出的計畫，依序執行。鎖定與否都不影響（見「調整方式」）。
#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct ProducePlan {
    pub missing_prompts: Vec<usize>, // 英文提示詞空白 → 先補（鎖定的也補，否則無法算圖）
    pub previews: Vec<usize>,        // needs_preview 為真（含 missing_prompts 中的 Cut 鏡頭）
    pub renders: Vec<usize>,         // !video_satisfied
}
pub fn plan_produce(project: &StoryboardProject) -> ProducePlan;

/// 分鏡腳本產生後：所有未鎖定鏡頭改成 Cut（決策 3），並清掉預覽與過期旗標。
pub fn apply_script_defaults(shots: &mut [ShotSpec]);

/// 英文提示詞被（AI 或使用者）改寫後：prompt_stale = false、preview_stale = true（若有預覽），
/// 若影片已完成，則照既有 cascade_stale_from 標成 Stale。
pub fn mark_prompt_rewritten(shots: &mut [ShotSpec], idx: usize);
```

### Gemma 提示詞（`crates/h3-runner/src/prompt_expander.rs`）

- 把 `generate_scene_blueprint` 內的 `bible_block` 抽成純函式 `pub fn blueprint_bible_block(clean_bible: &str) -> String`。
- 角色設定含 `##` 標題（結構化 MD）時，要求**每個角色各輸出一行**「`Name: 25-45 字英文外觀描述`」並保留畫風段落，不再把所有角色壓成 50–80 字。這是 P10 E2E 中 LTX 把小貓畫成狗、丟掉毛色的原因之一。
- 不含 `##` 時，輸出與現在完全相同（回歸）。

## 後端指令（`src-tauri/src/storyboard_commands.rs`）

把 blueprint／expand／prompts 三個指令的主體抽成 `*_inner(&app, &state, …)`，既有指令改呼叫 inner，行為不變。

| 指令 | 參數 | 行為 |
|---|---|---|
| `storyboard_generate_script` **新增** | `project_id`, `force: bool` | `force` 或沒有場次 → 清空場次與鏡頭；依序跑 blueprint → expand（全部場次）→ prompts（空白的）→ `apply_script_defaults` → 寫入 `script_premise` / `script_bible`。各階段沿用既有的 progress phase（`blueprint` / `expand` / `prompts`），進度條不需新事件。 |
| `storyboard_render_previews` **新增** | `project_id`, `shot_ids: Option<Vec<String>>`, `reseed: bool` | 目標鏡頭：`shot_ids` 指定的鏡頭（Continue 鏡頭回錯誤 `continue_has_no_preview`），或全部 `needs_preview` 的鏡頭。每鏡：`reseed` 或 seed 為 0 → 新的 `preview_seed`；建立 T2va 任務（`preview_frames` 幀、`tier_size` 解析度、`preview_seed`）→ 排入佇列並等待 → `extract_frame(video, index 0)` 存到 `storyboards/<id>/previews/<shot_id>.png` → 寫入路徑、解析度、`preview_stale=false`。progress phase：`preview`，`current/total` 為鏡數。可用 `storyboard_cancel_batch` 停止。跟算圖共用 `storyboard_lock`。 |
| `storyboard_produce` **新增** | `project_id` | `plan_produce` → ① 缺英文的鏡頭先補（prompts inner，只針對這些鏡頭）→ ② 補預覽（previews inner）→ ③ 依 `renders` 逐鏡 `render_single_shot_inner`（失敗略過、繼續下一鏡，同 render_batch）→ ④ 全部成功時匯出 MP4（不論 `auto_export_mp4` 設定）。任一步取消即停止並保留已完成的部分。 |
| `storyboard_generate_prompts` 修改 | 不變 | 寫入英文後呼叫 `mark_prompt_rewritten`。 |
| `build_shot_job_spec` 修改 | 不變 | 第一幀改用 `first_frame_for`；有第一幀 → `Mode::Fl2va`。 |

媒體（`crates/h3-runner/src/media.rs`）：新增 `extract_frame(video, out_png, index: FrameIndex::{First, Last}, …)`，`extract_last_frame` 改成呼叫它（行為不變）。

## 前端

### 純函式 `ui/src/lib/utils/storyMarkdown.ts`

```ts
/** 匯入的 .md 依頂層標題拆成大綱與角色；沒有可辨識標題時整份當大綱。 */
export function parseStoryMarkdown(md: string): { premise: string; characterBible: string; structured: boolean };
/** 角色設定中所有 `##` 標題（去頭尾空白、去重、保留順序）。 */
export function listCharacters(bible: string): string[];
/** 最小 Markdown → HTML（#~###、- 清單、**粗體**、段落）；一律先跳脫 HTML。 */
export function renderMarkdown(md: string): string;
```

可辨識的頂層標題（`#` 開頭，不分大小寫、可帶冒號）：

- 大綱：`故事大綱`、`大綱`、`劇情`、`Story`、`Premise`、`Outline`
- 角色：`角色與畫風`、`角色設定`、`角色`、`畫風`、`Characters`、`Character Bible`、`Style`

多個角色標題的內容依序接在一起。

### 純函式 `ui/src/lib/utils/shotEdit.ts`

```ts
export type ShotTextField = 'beat_summary' | 'prompt' | 'title';
/** 回傳修改後的新鏡頭（不改原物件）：
 *  beat_summary 變更 → prompt_stale = true、有預覽則 preview_stale = true
 *  prompt 變更      → prompt_stale = false、有預覽則 preview_stale = true
 *  title 變更       → 只改標題
 *  值沒變 → 原樣回傳、旗標不動；影片已完成（Done）且內容變更 → status = 'Stale' */
export function applyShotEdit(shot: ShotSpec, field: ShotTextField, value: string): ShotSpec;
/** 與腳本快照比對（前後空白不計）；沒有快照（尚未產生腳本）時兩者皆 false。 */
export function scriptChanges(p: StoryboardProject): { premiseChanged: boolean; bibleChanged: boolean };
/** 「一鍵產出」確認框用：需補英文、需補或重產預覽、需算影片的鏡數。 */
export function produceSummary(p: StoryboardProject): { missingPrompts: number; previews: number; renders: number };
/** 預覽格狀態，畫面顯示用。順序：continue → anchor → missing → stale（旗標或解析度不符）→ fresh。 */
export function previewState(shot: ShotSpec, p: StoryboardProject): 'continue' | 'anchor' | 'missing' | 'stale' | 'fresh';
```

`produceSummary` 是 `plan_produce` 的前端鏡像，兩邊共用同一組測試案例（見測試清單）。

### API 包裝（`ui/src/lib/api/index.ts`）

```ts
storyboardGenerateScript(projectId, force)          // invoke('storyboard_generate_script', { projectId, force })
storyboardRenderPreviews(projectId, shotIds, reseed) // invoke('storyboard_render_previews', { projectId, shotIds, reseed })
storyboardProduce(projectId)                         // invoke('storyboard_produce', { projectId })
```

### Store（`storyboard.svelte.ts`）

- `busyKind` 新增 `'script' | 'preview' | 'produce'`。
- `generateScript(force = false)`：已有鏡頭且未傳 `force` 時不呼叫後端，回傳 `{ needsConfirm: true, lockedCount }`，由畫面跳確認框；確認後以 `force=true` 再呼叫。
- `editShot(shotId, field, value)`：`applyShotEdit` 後存檔。
- `rewriteShotPrompt(shotId, hint?)` → `storyboard_generate_prompts(shot_id, hint, force=true)`。
- `applyBibleToShots()` → 對所有未鎖定鏡頭 `storyboard_generate_prompts(force=true)`。
- `renderPreviews(shotIds: string[] | null, reseed = false)` → `storyboard_render_previews`。
- `produce()` → `storyboard_produce`。
- `importMarkdown(text)`：`parseStoryMarkdown` 後填入欄位並存檔；`structured=false` 時只填大綱。

### 畫面（`StoryboardView.svelte`）

- **① 企劃**：保留現有欄位。新增「匯入 .md」按鈕（`<input type="file" accept=".md,text/markdown">` + `FileReader`，不需新增 Tauri 外掛）；大綱與角色欄位各有「編輯／預覽」切換，預覽用 `renderMarkdown`；角色欄位下方顯示「已辨識角色：小狗、小貓」（`listCharacters`）。
- **② 分鏡腳本**：一顆「AI 產生分鏡腳本」（已有腳本時改名「重新產生分鏡腳本」）。
  - 大綱已變更時顯示提示列與按鈕；角色設定已變更時顯示「套用到 N 個未鎖定鏡頭」。
  - 鏡頭清單每鏡顯示：標題、中文劇情、英文提示詞、徽章（`英文已過期`、`預覽已過期`）、按鈕（依中文重寫英文、AI 重寫（附方向）、鎖定）。
- **③ 預覽**：縮圖方格，每格顯示預覽圖或狀態（尚未產生／已過期／接續上一鏡／產生中）。
  - 每格有「換一張」與「重產預覽」；全區有「產生全部預覽（N 鏡）」。
  - 點縮圖可放大檢視。
- **④ 一鍵產出**：「一鍵產出」→ 確認框寫明「將補 X 鏡英文、產生 Y 張預覽、算 Z 鏡影片」→ 進度條（沿用 P10 橫幅）→ 完成後顯示成片播放／開啟資料夾。
- **進階**（`<details>`，預設收合）：原本的 1A／1B／1C、分場檢視、本場按鈕、Draft/Final 軌道、轉場與幀數、單鏡試算、動態分鏡預覽。

### 測試掛鉤（元件測試依賴，實作時不可改名）

| 元素 | 掛鉤 |
|---|---|
| 四個步驟區塊 | `data-testid="sb-step-plan"`、`sb-step-script`、`sb-step-preview`、`sb-step-produce`，依此順序 |
| 進階區 | `<details data-testid="sb-advanced">`，預設不帶 `open` |
| 匯入 | `<input type="file" data-testid="md-import">`，旁邊按鈕文字「匯入 .md」 |
| MD 預覽 | 大綱、角色欄位各有按鈕「預覽」/「編輯」；預覽內容容器 `.md-preview` |
| 角色清單 | 文字「已辨識角色：小狗、小貓」（`、` 分隔；沒有角色時不顯示） |
| 腳本按鈕 | 「AI 產生分鏡腳本」；已有鏡頭時「重新產生分鏡腳本」 |
| 變更提示 | 「大綱已變更」、「套用到 N 個未鎖定鏡頭」按鈕 |
| 鏡頭列 | `data-testid="shot-row-<id>"`；中文 `textarea[name="beat_summary"]`、英文 `textarea[name="prompt"]`，在 `change` 時送出；徽章「英文已過期」「預覽已過期」；按鈕「依中文重寫英文」 |
| 預覽格 | `data-testid="preview-cell-<id>"`、`data-state` = `previewState()`；`fresh`／`stale` 時有 `<img>`（`api.toAssetUrl`）；按鈕「換一張」「重產預覽」 |
| 全部預覽 | 「產生全部預覽（N 鏡）」，N = `produceSummary().previews`，N 為 0 時停用 |
| 一鍵產出 | 「一鍵產出」；用 `window.confirm` 確認，訊息含「補 X 鏡英文」「產生 Y 張預覽」「算 Z 鏡影片」 |
| 重產腳本確認 | `window.confirm`，訊息含「N 個鎖定鏡頭」 |

### 進度條（延續 P10）

- `script`：依 `progress.phase` 顯示「步驟 1/3 規劃場次」「步驟 2/3 展開分鏡」「步驟 3/3 英文提示詞」，條本身用該階段的 current/total。
- `preview`：`第 3/12 張預覽 · 本批 ~Xs/Ys`（間隔平均）。
- `produce`：依階段顯示「補英文」→「產生預覽」→「算影片」→「合成 MP4」。

## 任務

| # | 任務 | 依賴 |
|---|---|---|
| T11.0 | **量測預覽耗時與第一幀誤差**：LTX 9 幀、MiniMax 22 幀，640×384，各跑 2 次（冷／熱）；再用一張預覽圖當第一幀算一段短片，量 `compare_first_frame.py` 的差值，校正 E2E 門檻。若單張預覽 > 60 秒，改評估 Draft 解析度預覽、成片時放大第一幀 | 使用者 OK 後、佇列空閒時 |
| T11.1 | h3-core：新欄位與純函式；把 `docs/phases/P11-tests/rust/h3-core/` 搬到 `crates/h3-core/tests/` | — |
| T11.2 | h3-runner：`blueprint_bible_block`、`extract_frame`；搬 runner 測試 | T11.1 |
| T11.3 | src-tauri：inner 重構、三個新指令、`build_shot_job_spec`、`generate_prompts` 修改；註冊指令 | T11.1–2 |
| T11.4 | 前端純函式 `storyMarkdown.ts`、`shotEdit.ts` | bindings（T11.1） |
| T11.5 | store 新方法與 API 包裝 | T11.3–4 |
| T11.6 | `StoryboardView` 四步驟版面與進階區 | T11.5 |
| T11.7 | 真機 E2E 與 HTML 報告 | 全部 |

## 測試清單（TDD：先紅後綠）

已寫好、目前預期失敗的測試：

| 檔案 | 層級 | 內容 |
|---|---|---|
| `ui/src/lib/utils/storyMarkdown.test.ts` | Unit | 結構化 MD 拆分、無標題退回、角色清單、HTML 跳脫 |
| `ui/src/lib/utils/shotEdit.test.ts` | Unit | 過期規則、腳本快照比對、一鍵產出計數 |
| `ui/src/lib/stores/storyboardFlow.test.ts` | Store（mockIPC） | 新指令與參數、重產腳本的確認流程、編輯即存檔、套用角色設定 |
| `ui/src/components/storyboardFlow.test.ts` | 元件 | 四步驟版面、舊按鈕只在進階區、MD 匯入與預覽、預覽格狀態、一鍵產出確認框 |
| `docs/phases/P11-tests/rust/h3-core/p11_storyboard_flow.rs` → `crates/h3-core/tests/` | Unit | 舊 JSON 相容、`preview_frames`、`tier_size`、`first_frame_for` 優先順序、`needs_preview`、`plan_produce`、`apply_script_defaults`、`mark_prompt_rewritten` |
| `docs/phases/P11-tests/rust/h3-runner/p11_bible_block.rs` → `crates/h3-runner/tests/` | Unit | 結構化角色逐行輸出、非結構化與空白時的回歸 |
| `scripts/e2e/p11-flow-e2e.mjs` | 真機 E2E | 見下；佇列有任何任務時拒絕啟動，不與使用者的產出搶資源 |
| `scripts/e2e/compare_first_frame.py`、`scripts/e2e/fixtures/p11-dog-kitten.md` | E2E 輔助 | 第一幀比對、匯入用的 MD 範例 |

E2E 共用的 Recorder／方案 B 預先啟動／等待函式已從 `progress-e2e.mjs` 移到 `scripts/e2e/harness.mjs`；P10 腳本改為 import，行為不變（已通過 `node --check`，下次跑 P10 E2E 時一併確認）。

既有測試（vitest 54、cargo 215）必須維持全綠。

### 真機 E2E（`scripts/e2e/p11-flow-e2e.mjs`）

沿用 P10 的 E2E 規則：先啟動方案 B ComfyUI，不跑 cargo，任務結束前不動 `crates/`。MiniMax-H3、LTX-2.5 各跑一次：

1. 匯入 `scripts/e2e/fixtures/p11-dog-kitten.md`（大綱：小狗在爬樹，然後遇到小貓；角色：`## 小狗` 幼德國狼犬、黑棕毛色、垂耳；`## 小貓` 橘色虎斑小貓），片長 20 秒（4 鏡 × 121 幀）。
2. 「AI 產生分鏡腳本」→ 4 鏡、全部 Cut、英文都不空、橫幅依序顯示三個步驟。
3. 「產生全部預覽」→ 4 張 PNG，解析度 = 640×384；記錄每張耗時。
4. 改第 2 鏡中文 → 出現「英文已過期」「預覽已過期」→「依中文重寫英文」→ 英文改變、英文徽章消失 → 「重產預覽」→ 預覽徽章消失。
5. 第 3 鏡「換一張」→ `preview_seed` 改變、圖片檔不同。
6. 「一鍵產出」→ 確認框數字正確（0／0／4）→ 成片 484 幀左右、有音軌。
7. **第一幀驗證**：每鏡影片第 0 幀與預覽圖的平均像素差 < 8（0–255，`scripts/e2e/compare_first_frame.py`），證明成片從預覽畫面開始。參考值：同一個近乎靜止的 LTX 鏡頭，第一幀與最後一幀差 18.7。門檻在 T11.0 依 VAE 編解碼誤差校正（環境變數 `E2E_FIRST_FRAME_MAX_DIFF`）。
8. 人工核對畫面與提示詞（同 P10）並寫入 HTML 報告。

## 完成定義

- 上表所有新測試由紅轉綠，既有測試全綠，svelte-check 0 錯誤。
- 舊專案（含 P10 E2E 的兩個專案）可正常開啟，進階區功能照舊。
- 真機 E2E 兩個模型都通過第 1–7 步，報告含預覽耗時與第一幀比對結果。
