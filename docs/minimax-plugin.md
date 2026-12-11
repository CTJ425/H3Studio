# MiniMax-H3 全功能整理清單

本文件整理了 **MiniMax-H3** 的官方開源權重、高階 API 模組，以及 ComfyUI 與開源社群的延伸生態系功能。

---

## 1. 官方開源權重：`fl2va`（基礎生成與首尾幀控制）

主要負責從無到有或基於靜態畫面的影音與圖像生成：

* **T2V / T2VA（文生影片／文生影音）**：純文字提示詞生成影片或同步影音。
* **T2I（文生圖）**：純文字生成靜態圖像。
* **I2VA（圖生影音）**：輸入單張起始圖片，生成後續動態影片與音效／語音。
* **FL2VA（首尾幀生影音）**：指定第一幀與最後一幀圖片，自動補間生成過渡影音。
* **L2VA（末幀倒推生影音）**：僅提供最後一幀圖片，由模型倒推生成前面的過程。

---

## 2. 官方開源主權重：`Ref2VA`（全模態參考生成）

H3 的核心特色模組，支援複雜的多模態輸入控制。

> **輸入規格限制**
> * 單次最多輸入 **12 個混合檔案**（≤ 9 張圖片、≤ 3 段影片、≤ 3 段音訊）。
> * 影片與音訊各自總長度皆須 **≤ 15 秒**。
> * 音訊不可單獨輸入，必須至少搭配 1 張圖片或 1 段影片。

### 核心功能
* **多主體／屬性拆解融合**：可將不同圖片的元素拆解並融合進同一段多鏡頭影音（例如：圖 1 鎖定角色臉部、圖 2 鎖定服裝、圖 3 鎖定場景或產品）。
* **動作與運鏡遷移（Motion / Camera Transfer）**：從參考影片中僅提取肢體動作、運鏡軌跡或剪輯節奏，套用至全新的角色與場景。
* **指令式影片編輯（V2V Editing）**：對現有影片直接下達自然語言指令進行換角、換背景／打光、修改物件或更改台詞，同時保持未修改區域的畫面穩定。
* **音色克隆與對嘴遷移（Voice Cloning / Lip-Sync）**：
  * 透過參考音檔克隆聲線並精準同步口型。
  * 原生 **32 kHz 雙聲道**與畫面在同一個 DiT 迴圈中同步去噪生成（非後處理貼音軌）。
  * 內建 TTS 精準覆蓋 **11 種語言**，衍生支援約 **40 種語言**。

---

## 3. 官方高階／API 模組與本地替代方案

官方託管服務提供的進階能力，部分已有開源社群替代方案：

* **2K 上採樣重繪（`H3-Regenerate-2K`）**：
  * 吃進 768p 草稿與原始脈絡，直接重繪升級為 **1440p / 2K**（21:9 比例最高可達 `2976×1248`）。
  * **本地替代方案**：NVIDIA 已開源 **`Open-H3-Regenerate-2K`**，社群（如 FastVideo）已支援在本地銜接任何 H3 系列草稿進行 2K 升級。
* **跨模態指令解析層（`H3-Context-IR`）**：
  * 官方 API 內建的前處理層，使用簡短 prompt 即可自動配對多檔案間的關聯。
  * *註：本地端跑 `Ref2VA` 無此層，需手動寫清楚各檔案的保留／替換角色。*
* **H3 Max 單圖對嘴（Photo Lip-Sync）**：
  * API 端專屬變體，只需提供「1 張人像照 ＋ 5–15 秒語音」即可直接生成對嘴影片，免來源影片、免輸入 prompt。

---

## 4. ComfyUI／社群延伸能力與加速方案

透過開源社群與第三方團隊的外掛，可在本地擴充出完整的影音工作站功能：

* **ControlNet + 影片局部重繪（Video Inpainting）**：
  * 阿里 PAI 釋出的 **`MiniMax-H3-Fun-Controlnet-Union 2.0`**（單一模型約 6.8 GB）。
  * 同時支援 **Canny、Depth、HED、MLSD、Pose** 五種控制條件，並具備影片局部重繪能力。
* **影片換臉／換外觀（FaceSwap LoRA）**：
  * 掛載於 `ref2va` 上使用，能逐格鎖住原片的動作、口型與聲音節奏，將人物外觀整套替換為參考圖。
* **影片延長（Video Extend）**：
  * 透過 `Unrestricted-Video-Extend` 等社群工作流，突破原生 15 秒的影片長度上限。
* **靜態圖編輯（Image Edit）**：
  * 透過衍生模型 **`P-H3-Image`** 進行精準的 I2I（圖生圖）圖像編輯。
* **免切換融合權重（Hybrid）**：
  * 社群推出的 **`fl2va-ref2va-hybrid`** 融合版，省去在 `fl2va` 與 `ref2va` 兩顆大模型間反覆切換的麻煩。
* **生成加速與進階後處理（`Pika H3 Flex`）**：
  * **本地端**：提供 6 步免 CFG 的加速 LoRA Adapter（同樣區分 `fl2va` 與 `ref2va` 版本）。
  * **API 端**：Pika API 額外支援拆分 **5 條獨立音軌（Audio Stems）** 以及 **4K 畫質升級**。

---

## 參考來源
* MiniMaxAI/MiniMax-H3 Hugging Face Model Card (`huggingface.co/MiniMaxAI/MiniMax-H3`)
* Comfy-Org/MiniMax-H3 Repackaged Repo (`huggingface.co/Comfy-Org/MiniMax-H3`)
* PAI MiniMax-H3-Fun-Controlnet-Union (`modelscope.cn/models/PAI/MiniMax-H3-Fun-Controlnet-Union`)
* Pika H3 Flex & FastVideo / Open-H3-Regenerate-2K (`github.com/pika-labs/pika-h3-flex`, `haoailab.com/blogs/pika-h3-flex`)
* MiniMax API Docs / Pixo / Scenario / DomoAI / CyberQ 實測文件

---

## 5. 本機實作狀態（B580 12 GB，2026-12-11 實測）

上面各節是外部資料整理；以下是在這台機器上實際做進 H3 Studio、或確認做不到的結果。詳細數據見《H3 Studio 操作手冊》的「實測紀錄」。

| 功能 | 狀態 | 使用的模型與 LoRA | 在哪裡用 |
| --- | --- | --- | --- |
| 影片換角／換臉 | 已做 | ref2va pruned Q4 + Kijai Ref2VA-Acc-8Step；可選 FaceSwap LoRA、換角 LoRA v1.3、Pika 4 步 | 參考生成 → 影片換角 |
| 動作遷移、多參考生成 | 已做 | ref2va + Acc-8Step（快速：Pika 4 步） | 參考生成 |
| 影片延長 | 已做（Ref2VA 接續，可輸出接好的完整版） | ref2va + Pika 4 步（和 Acc-8Step 一樣好、快一倍） | 參考生成 → 影片延長 |
| 參考音色（照片＋聲音＋台詞） | 已做 | ref2va + Acc-8Step | 參考生成 → 參考音色 |
| ControlNet | 已做：canny、pose | Fun ControlNet Union **2.0** int8（4.5 GB），可配合任何 T2V 預設（含未審查） | 生影片 → 動作／構圖參考影片 |
| 影片局部重繪（inpaint） | 已做：拖矩形框，框內重畫、框外保留（可選保留動作） | Fun ControlNet Union 2.0 int8 | 生影片 → 動作／構圖參考影片 → 框內重畫 |

更正與補充：

* Fun ControlNet：v1 支援 5 種控制條件，**v2.0 是 8 種**；int8 檔案 v1 約 2.3 GB、v2.0 約 4.5 GB（6.8 GB／13.5 GB 是官方 bf16 原檔）。兩版在 B580 都跑得動，生成時 VRAM 都還剩約 4 GB；v2.0 控制緊一倍（canny 動作偏移 0.008 對 0.016），時間 70 秒對 66 秒，所以預設用 v2.0。depth 實測幾乎沒有作用，所以只提供 canny 與 pose。v2.0 的局部重繪（inpaint）已做成拖矩形框：框外保留 0.93～0.94（不加控制 0.70）；任意形狀筆刷遮罩還沒做。
* `Regenerate-2K`：約 165 GB，12 GB 顯卡無法使用。
* `fl2va-ref2va-hybrid`：w4a8 量化，B580 的 XPU 不支援，不採用。
* `P-H3-Image`：要用 Pruna 自己的文字編碼器（約 9 GB bf16），沒有未審查版本，不採用。
* 加速 LoRA：Kijai Acc-8Step 在換角、動作遷移、多參考、參考音色最像參考照片（兩個 seed 平均）；Pika 4 步快約一倍但較不像，只有影片延長兩者一樣好；DMAD 4 步最差，不採用。
