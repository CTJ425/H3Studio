# P1 — 專案骨架與驗證腳本

## 目標

建立 Cargo workspace、Tauri v2 + Svelte 5 骨架、測試工具鏈與 `scripts/verify.ps1`，讓後續 Phase 都能直接走 TDD。

## 任務

- [ ] T1.1 `git init`；`.gitignore` 包含 `target/`、`node_modules/`、`ui/dist/`、`*.webm`、`*.mkv`、`fixtures-staging/`（P0 搬完後）
- [ ] T1.2 根目錄 `Cargo.toml` workspace：members = `crates/h3-core`、`crates/h3-runner`、`src-tauri`；`resolver = "3"`；`[workspace.dependencies]` 統一版本
- [ ] T1.3 `rust-toolchain.toml`：`channel = "1.98.1"`、`components = ["rustfmt", "clippy"]`
- [ ] T1.4 `crates/h3-core`（lib）：依賴 `serde`、`thiserror`、`ts-rs`；dev 依賴 `rstest`、`insta`（features `yaml`）、`proptest`
- [ ] T1.5 `crates/h3-runner`（lib + bin `fake-h3`）：依賴 `h3-core`、`tokio`（`process`、`io-util`、`sync`、`time`、`rt-multi-thread`、`macros`）、`tokio-util`、`serde_json`、`async-trait`、`win32job`（`cfg(windows)`）；dev 依賴 `tempfile`
- [ ] T1.6 用 `npm create tauri-app@latest` 建立 Svelte + TypeScript 範本，整理成 `src-tauri/` + `ui/` 結構；app identifier `com.h3studio.app`，product name `H3 Studio`，crate 名稱 `h3-studio`
- [ ] T1.7 `src-tauri/Cargo.toml` 的 tauri features 加 `protocol-asset`；加入 `tauri-plugin-dialog`、`tauri-plugin-opener`
- [ ] T1.8 `ui/`：加入 `vitest`、`@testing-library/svelte`、`@testing-library/jest-dom`、`jsdom`、`@vitest/coverage-v8`、`eslint`、`prettier`、`svelte-check`；`package.json` scripts：`check`、`lint`、`test`、`build`、`tauri`
- [ ] T1.9 `scripts/verify.ps1`，內容依 `04-verification.md` 第 1 節；支援 `-Coverage`、`-E2E`
- [ ] T1.10 把 P0 的 `fixtures-staging/` 搬到 `crates/h3-core/tests/fixtures/real/`
- [ ] T1.11 每個 crate 各放一個 smoke 測試（例如 `h3-core` 的 `version()` 回傳非空字串），確認測試管線能跑

## 測試清單（先寫）

1. `h3_core::tests::version_is_not_empty`
2. `h3_runner` 整合測試 `fake_h3_binary_exists`：`Path::new(env!("CARGO_BIN_EXE_fake-h3")).exists()`
3. `ui/src/App.test.ts`：渲染 `App`，看得到標題文字「H3 Studio」

## 驗證

```powershell
.\scripts\verify.ps1
```

```powershell
.\ui\node_modules\.bin\tauri.cmd dev
```

## 完成定義（DoD）

- [ ] `verify.ps1` 全綠，且故意弄壞一個測試時會失敗並回傳非零結束碼（驗證後還原）
- [ ] `tauri dev` 能開出視窗，標題為 H3 Studio
- [ ] 第一個 commit：`P1: scaffold workspace, tauri app and verify script`
