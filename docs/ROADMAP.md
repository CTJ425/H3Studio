# H3 Studio 未來功能路線圖（Roadmap）

## 1. 類 Ollama Keep-Alive / 熱常駐管理（待實作）
- **目標**：減少連續算圖時從 SSD 重載 22–35 GiB 影片模型的冷啟動等待（每次可省 20–60 秒），同時不影響系統待機與遊戲。
- **EGM 審查結論（針對 Intel Arc B580 12GB + 64GB DDR5）**：
  - ❌ **不做影片模型硬釘 12GB VRAM**：LTX-2.5（21.9 GiB）與 MiniMax-H3（34.8 GiB）超出可用顯存（~10.5 GiB），硬釘會擠爆 DynamicVRAM。
  - ✅ **ComfyUI RAM+VRAM 熱常駐 + 閒置 TTL**：保留常駐 Sidecar（DynamicVRAM 25.4 GiB 權重池），新增可設定的 **Idle TTL（如 5 / 10 / 30 分鐘自動送 `POST /free`）** 與頂部一鍵「全部卸載（釋放 VRAM/RAM）」按鈕。
  - ✅ **切換模型家族前自動 `/free`**：LTX-2.5 ↔ MiniMax-H3 切換前先卸載舊模型，防止 64 GB RAM 爆表。
  - ✅ **選配 `llama-server.exe` 閒置 TTL**：若需頻繁單句擴寫，可選用 5 分鐘閒置自動關閉；若採「階段式先寫分鏡、再批次產片」工作流，則 Gemma-4 繼續跑 GPU（~10s/鏡）即可，無 VRAM 衝突。

---

## 2. 長片分鏡與多段續接管線（支援 10 分鐘以上影片）
- **核心原則（階段分離，全程吃滿 B580 GPU、不搶 VRAM）**：
  1. **階段一：分鏡與提示詞生成（Gemma-4 Heretic GPU）**
     - 使用者輸入故事大綱、總長度、角色外觀設定（Character Bible），由 GPU 版 `gemma-4-12B-it-heretic-Q4_K_M.gguf` 批次產生結構化分鏡表（場次 Scene → 鏡頭 Shot）。
     - 使用者可在介面逐鏡審核、修改提示詞與轉場方式（`cut` 換景重起 T2V / `continue` 續接上一鏡尾幀 I2V），全部確認後 Gemma-4 結束並釋放 100% VRAM。
  2. **階段二：長時批次算片佇列（ComfyUI Plan B GPU，支援斷點續跑）**
     - 單次啟動 ComfyUI 並全程保持模型熱常駐，依序算完所有鏡頭。
     - 標記 `continue` 的鏡頭，由系統自動擷取上一鏡最後一幀（Last Frame PNG）作為本鏡首圖（`first_frame`）送入 I2V；標記 `cut` 的鏡頭則以 T2V 重置畫質，避免連續 I2V 超過 4–5 鏡產生畫質漂移（Generation Drift）。
  3. **階段三：自動串接成片（FFmpeg）**
     - 自動裁去 `continue` 鏡頭重複的第 1 幀並無損拼接所有片段與音軌，輸出最終 10 分鐘完整 `.mp4`。
