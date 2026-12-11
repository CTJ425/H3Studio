# P9 — 打包與發佈

## 目標

產生 Windows 安裝檔，並確認在乾淨的使用者環境中可以安裝、設定、執行、解除安裝。

## 任務

- [ ] T9.1 `tauri.conf.json`：`bundle.targets = ["nsis"]`；`bundle.windows.webviewInstallMode` 設為 `downloadBootstrapper`（Win11 已內建 WebView2，仍保留以防萬一）；設定圖示
- [ ] T9.2 確認 fake-h3、測試資料、fixture **不會**被打包（檢查安裝目錄內容）
- [ ] T9.3 `README.md`（專案根目錄）：功能、系統需求（Intel Arc / Vulkan 1.3+、NVMe、RAM 32 GB 以上建議 64 GB）、如何下載 h3-ncnn-vulkan 與模型、首次設定步驟、授權聲明（本程式授權 + MiniMax H3 Community License 提醒）
- [ ] T9.4 `CHANGELOG.md` 建立 `0.1.0` 條目
- [ ] T9.5 選用：程式碼簽章（需使用者提供憑證，agent 不處理憑證內容）

## 驗證

```powershell
.\scripts\verify.ps1 -Coverage
```

```powershell
.\ui\node_modules\.bin\tauri.cmd build
```

依 `04-verification.md` 第 5 節發佈檢查清單逐項確認。

## 完成定義（DoD）

- [ ] 發佈檢查清單全部打勾
- [ ] 安裝檔路徑與 SHA-256 記錄在 PROGRESS.md
- [ ] commit `P9: release 0.1.0` 並建立 tag `v0.1.0`（push 與否由使用者決定）

## 後續版本（不在 MVP）

| 項目 | 說明 | 對應需求 |
|---|---|---|
| FL2VA 多段 | `segments` 長度 > 1、多個 `-p` / `-f` / `-i`；時間軸式 UI | US-15 |
| Ref2VA | 圖 ≤ 9、影片 ≤ 3、音訊 ≤ 3；需另外下載約 70 GB | US-16 |
| h3image 整合 | 在 App 內用 h3image-ncnn-vulkan 生首幀，直接送進 FL2VA | US-17 |
| 引擎更新偵測 | 比對 GitHub Releases 最新 tag（需使用者同意連網） | — |
