# H3 Studio

**在自己的電腦上，用一張 Intel Arc B580（12 GB）把一句話變成有聲音的短片。**

H3 Studio 是一個網頁介面，接在本機的 SwarmUI + ComfyUI 後面，主要跑 MiniMax-H3 影音模型。你寫一個主題和角色，Gemma 幫你拆成分鏡；接著先畫每一鏡的關鍵影格，再讓 MiniMax-H3 補成有聲影片，最後接成一支完整影片。所有模型都在本機跑，內容不會離開你的電腦。用手機透過 Tailscale 也能操作。

![分鏡製作頁：寫好主題和角色，Gemma 拆成四個分鏡](assets/screenshots/studio.png)

## 可以做什麼

| 頁面 | 用途 |
|---|---|
| **分鏡製作** | 一句話主題 → Gemma 拆成分鏡（中英對照，可逐鏡改或請 AI 重寫）→ 畫關鍵影格 → 逐鏡生影片並接成完整片 |
| **生圖** | MiniMax H3-Image 文生圖，可放參考圖固定同一個人的臉、髮型、衣服 |
| **生影片** | MiniMax-H3 文生影片／首尾幀生影片（FL2VA），可選 ControlNet（canny、pose、框選重繪） |
| **參考生成** | MiniMax-H3 Ref2VA：影片換角、動作遷移、多參考生成、影片延長、參考音色 |
| **提示詞聊天** | 內嵌 llama.cpp 聊天（Gemma4，可看圖），寫好的提示詞一鍵送到分鏡 |
| **系統監控** | GPU 負載、VRAM、溫度、功耗、CPU、記憶體、Gemma tokens/s，以及 ComfyUI 目前跑到哪一步 |

所有 GPU 工作共用一個排隊佇列，關掉頁面也會繼續跑。

## 畫面導覽

### 分鏡製作：從一句話到一支片

流程分四步：**故事 → 風格 → 角色與關鍵影格 → 影片**。

- **故事**：寫標題、主題和角色，選長度（試跑 12 秒、30 秒、60 秒或自訂），按「Gemma 補完分鏡」。每一鏡都有中英對照的動作、鏡頭和結尾畫面，可以直接改，也可以按「AI 重寫」。
- **風格**：選模型組合（一般、未審查、加上 Mystic LoRA）、畫面尺寸，以及做法：
  - **先畫關鍵影格再動起來**：先用 H3-Image 畫出每一鏡的頭尾畫面，看過滿意了再讓影片模型補中間的動作（FL2VA）。人物最穩定，某一鏡壞了也只影響那一鏡。
  - **直接串接成影片**：每一鏡接著上一鏡的最後一幀繼續生成。
- **角色與關鍵影格**：上傳角色照片或用描述生成參考圖，之後每張關鍵影格都照著它畫。
- **影片**：開始製作後逐鏡生成，完成後自動接成完整影片。

### 生圖／生影片

![生影片頁：提示詞、起始與結束畫面、ControlNet、模型組合、畫面與長度](assets/screenshots/video.png)

生影片頁可以只寫提示詞（T2V），也可以放起始畫面、結束畫面（圖生影片）。展開「動作／構圖參考影片」就能用 ControlNet 跟著一段影片的動作或輪廓生成。每個模型組合實際用了哪些檔案、步數和取樣器，頁面上都看得到。

### 參考生成（Ref2VA）

![參考生成頁：影片換角模式，原影片、人物照片、新角色描述與組合](assets/screenshots/ref.png)

五種模式：

| 模式 | 做什麼 |
|---|---|
| 影片換角 | 把影片裡的一個人換成照片裡的人，動作、鏡頭、背景和聲音照原片 |
| 動作遷移 | 照片裡的人照著影片的動作和運鏡做，背景換成你給的場景 |
| 多參考生成 | 最多 9 張圖（人物、場景、物品、風格）組成一段新影片 |
| 影片延長 | 從影片最後一刻接著往下拍，可以自動接回原片 |
| 參考音色 | 照片裡的人用參考聲音（2～15 秒）的音色說你寫的台詞，嘴型同步 |

欄位用中文寫就好，送出前會自動翻成 MiniMax 要的英文提示詞格式。每個模式都預設實測效果最好的組合（例如換角用 8 步加速，約 1 分 45 秒），也可以改成較快的 Pika 4 步。按「讓 Gemma 看影片幫我填」，Gemma 會看影片和照片，把人物、場景、動作先填好。

### 提示詞聊天

![提示詞聊天頁：內嵌 llama.cpp 聊天介面，可切換提示詞、圖片分析、一般聊天模式](assets/screenshots/chat.png)

內嵌 llama.cpp 的聊天介面，可切換「提示詞（T2V／T2I）」、「圖片分析」、「一般聊天」或自訂的系統提示。寫好的提示詞按「送到分鏡」就能直接帶過去。

### 系統監控

![系統監控頁：Gemma 狀態、GPU 負載、VRAM、溫度、功耗、CPU、記憶體、磁碟與 Gemma 最近的請求](assets/screenshots/monitor.png)

每一頁右下角都有一個可拖曳的小指示器，顯示目前的 GPU 工作與進度、ComfyUI 跑到哪一步（讀模型、文字編碼、取樣第 n/N 步、解碼…），點開是 90 秒的 GPU、VRAM、溫度和 CPU 曲線：

![右下角的浮動監控面板](assets/screenshots/monitor-dock.png)

GPU 在載入模型時負載接近 0% 是正常的，指示器會直接說明，不會讓你以為卡住了。

## 架構

```mermaid
flowchart LR
    B["瀏覽器<br/>（電腦或手機）"] -->|Tailscale HTTPS 443<br/>/h3studio| N["h3-studio-ui<br/>nginx + Vue 介面<br/>127.0.0.1:7802"]
    N -->|/API/、/View/| S["SwarmUI<br/>+ H3Studio extension<br/>127.0.0.1:7801"]
    N -->|/chat/| L["llama.cpp<br/>Gemma4（純 CPU）<br/>127.0.0.1:8090"]
    S -->|工作流| C["ComfyUI<br/>intel/llm-scaler-omni<br/>Intel Arc B580<br/>127.0.0.1:8188"]
    S -->|分鏡規劃、翻譯、看圖| L
```

| 元件 | 位置 | 說明 |
|---|---|---|
| 網頁介面 | [`deploy/studio-ui/`](deploy/studio-ui/) | Vue 3 + TypeScript + Vite + shadcn-vue，nginx 提供靜態檔並轉發 API；llama.cpp 的 API key 只放在 nginx 裡，不會送到瀏覽器 |
| 後端 | [`swarmui-extension/`](swarmui-extension/) | SwarmUI 擴充（C#）：分鏡規劃、關鍵影格、分鏡影片、圖片／影片工作、Ref2VA、共用 GPU 佇列、系統監控 API |
| 影像生成 | [`deploy/comfyui/`](deploy/comfyui/) | ComfyUI Docker（Intel XPU），只把 B580 傳進容器；含 GGUF loader 修補與 watchdog |
| 語言模型 | [`deploy/llm/`](deploy/llm/) | llama.cpp router，需要時才載入 Gemma4-26B（含視覺投影檔），閒置後釋放記憶體 |
| 工具 | [`tools/ref2va/`](tools/ref2va/) | 命令列版的 Ref2VA 換角腳本 |

## 執行環境

實際運作的機器：

- Intel Arc B580 12 GB（xe 驅動）、i9-13900K、64 GB RAM
- Debian 13、Docker、.NET（SwarmUI）
- 模型放在 `models/`（不進 git）：MiniMax-H3 FL2VA／Ref2VA GGUF、Turbo 4 步加速 LoRA、影片 VAE、Qwen 文字編碼器、H3-Image、Gemma4-26B GGUF

參考速度：生圖約 40 秒一張；640×352、3 秒的 Ref2VA 換角約 1 分 45 秒。

## 安裝與啟動

```bash
# 1. ComfyUI（GPU）
cd deploy/comfyui && docker compose up -d

# 2. llama.cpp（Gemma，純 CPU）：先在 deploy/llm/.env 設 LLM_API_KEY
cd deploy/llm && docker compose up -d

# 3. SwarmUI + H3Studio extension（SwarmUI 另外 clone）
swarmui-extension/link.sh ~/Project/SwarmUI
systemctl --user restart swarmui          # 啟動時會重新編譯 extension

# 4. 網頁介面（改了 web/ 之後也是這一行）
cd deploy/studio-ui && docker compose up -d --build

# 5. 對外只開 Tailscale（以子路徑 /h3studio 分享，可與同機其他服務共用 443）
sudo tailscale serve --bg --set-path=/h3studio http://127.0.0.1:7802
```

所有服務只綁 `127.0.0.1`，唯一的對外入口是 Tailscale（`https://<主機>.<tailnet>.ts.net/h3studio`，只有自己的 tailnet 連得到）。前端採用相對路徑建置，可同時相容本機根路徑 `http://127.0.0.1:7802/` 與任意反向代理子路徑。

## 目錄

```
deploy/
  studio-ui/     網頁介面（web/）、nginx 設定、Dockerfile
  comfyui/       ComfyUI docker-compose、custom nodes、修補、測試腳本
  llm/           llama.cpp docker-compose、模型預設、聊天介面預設
swarmui-extension/H3Studio/   SwarmUI 後端擴充
tools/ref2va/    Ref2VA 命令列工具
docs/            目前有效的參考文件（docs/archive/ 是早期封存）
assets/screenshots/  README 用的畫面截圖
```

更深入的參考資料見 [docs/](docs/README.md)。專案最早是 Windows 上的 Rust／Tauri 桌面程式，後來改成目前的 Linux + SwarmUI + 網頁架構；舊架構的規格、進度和測試報告都封存在 [docs/archive/](docs/archive/)。

## 授權

尚未指定授權。使用的模型請各自遵守其授權條款。
