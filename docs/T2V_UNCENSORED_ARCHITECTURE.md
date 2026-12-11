# Local Uncensored T2V / I2V Architecture & Storyboard Pipeline Specification

> **Document Purpose**: System specification for local AI Agents managing and automating **SwarmUI + ComfyUI** workflows across **MiniMax-H3**, **Sulphur-3**, and **LTX-2.5** models on **Intel Arc B580 (12GB VRAM)** hardware.

---

## 1. End-to-End Pipeline & Censorship Architecture

Diffusion Transformers (DiT) do **not** possess runtime text-refusal logic. What users experience as "censorship" occurs across three distinct layers:

1. **Upstream LLM Refusal / Semantic Washing (Active Censorship)**: RLHF-aligned Prompt Enhancers (PE) output refusal strings (`"I cannot..."`), while aligned Text Encoders flatten or zero-out sensitive hidden states before passing conditioning vectors to the DiT.
2. **DiT Training Data Blind Spots (Concept Absence)**: Standard DiT weights trained on filtered datasets lack visual feature mappings for NSFW/sensitive anatomy or motion, resulting in distorted limbs or automatic clothing generation.
3. **Post-hoc Safety Classifiers**: External CLIP/SigLIP output filters (absent in local ComfyUI/SwarmUI by default).

### 4-Stage Multimodal Inference Architecture

| Pipeline Stage | MiniMax H3-Image (Static) | MiniMax H3 / Sulphur-3 (Video+Audio) | LTX-2.5 (Video+Audio) | Censorship Bypass Strategy |
| :--- | :--- | :--- | :--- | :--- |
| **1. Prompt Enhancer (Optional)** | `Qwen3.8-27B` / `Qwen3.5-9B` | Multi-field Video/Audio LLM | Gemma-based Enhancer | **Bypass native PE** or replace with Heretic/Abliterated local LLM. |
| **2. Text/Vision Encoder (Required)** | `Qwen3-VL-32B` (Layers 0–49 only; LM head pruned) | Same `Qwen3-VL-32B` (Layers 0–49 conditioning) | `Gemma 4 12B` (with LTX projections) | **Mandatory swap** to Abliterated/Heretic encoder weights. |
| **3. DiT Core (Required)** | 33.1B Full or 20B Pruned Spatial DiT | 33B Joint Audio-Video DiT (or 11GB quantized) | ~22B Video-Audio DiT | Use fine-tuned weights (`Sulphur-3`, `LTX-2.5 Uncensored`) or attach NSFW LoRAs. |
| **4. VAE / Vocoder (Required)** | 2D Spatial VAE | 3D Causal Video VAE + Audio VAE/Vocoder | 3D Causal Video VAE (32x32 spatial) + Audio | Pure mathematical tensor decoding; uncensored locally. |

---

## 2. Model Matrix & Compatibility Rules

### A. MiniMax-H3 Ecosystem
* **Core DiT Weights**:
  * `minimax_h3_image_pruned-Q4_K_M.gguf` (20B pruned static image DiT; **not** uncensored by itself, requires abliterated encoder + LoRAs).
  * `minimax_h3_fl2va_pruned-Q4_K.gguf` (20B pruned First-Last Frame to Video+Audio DiT).
* **Required Uncensored Text Encoder**:
  * `Sakura-MiniMax-H3-TextEncoder-Uncensored-Q4_K_M.gguf` (from `webmp3/Sakura-MiniMax-H3-Uncensored-GGUF`, ~15.5 GB, 50-layer pruned `Qwen3-VL-32B` with Abliteration). Compatible with **both** `H3-Image` and `H3 / Sulphur-3` video models.
* **Verified LoRA Stack (`FL2VA` Branch)**:
  * **Base DiT**: `minimax_h3_fl2va_pruned-Q4_K.gguf`
  * **LoRA 1**: `MysticXXX_MMH3-V5` (All-in-one NSFW + audio LoRA for `FL2VA`; set weight `0.7–1.0`).
  * **LoRA 2**: `minimax_h3_fl2v_turbo_4step_v1.0_768p_comfyui_bf16` (Official 4-step distillation LoRA; lock weight at `1.0`).
  * **Mandatory Sampler Constraints (when Turbo LoRA is active)**:
    * `Steps`: Strictly **`4`** (higher steps cause over-denoising/burn).
    * `CFG Scale`: Strictly **`1.0`**.
    * `Resolution`: Align to `768p` buckets (`1280x720`, `768x1280`, `1024x1024`, or `832x480` for fast drafts).
  * *Expected Log Behavior*: ComfyUI will log `lora key not loaded` warnings for pruned DiT layers; this is expected and safe to ignore.

### B. SulphurAI / Sulphur-3 Ecosystem
* **Model Identity**: `SulphurAI/Sulphur-3` is a **full fine-tune** of MiniMax-H3 (released with baked RL/NSFW motion & audio weights in `s3.safetensors`, plus `s3_raw`, `s3_ref2va`, `s3_w4a8`, and `s3_corrector.safetensors`).
* **Key Advantage over Base H3**: Unlike `minimax_h3_image_pruned` (which only pruned weights without retraining), `Sulphur-3` natively learned uncensored visual/motion representations in the DiT backbone, reducing dependency on external NSFW LoRAs.
* **Sampling Defaults (Non-Turbo Base)**: `20 steps`, `Euler` sampler, `simple` scheduler, `CFG = 1.0`, `Sigma shift` (`12` video / `3` audio), optional `Apply H3 Corrector` node (`s3_corrector.safetensors`).

### C. Lightricks LTX-Video 2.5 Ecosystem
* **Core DiT Weight**: `ltx25_uncensored_v1.1-Q4_K_M.gguf` (Community uncensored + Turbo v1.1 fine-tune of LTX-2.5 ~22B, ~12–13 GB).
* **Required Text Encoder**: Uncensored `Gemma 4 12B` (with LTX projections). **Cannot** use `Sakura` (Qwen3-VL) encoder.
* **Single-Image Generation Mode**: LTX-2.5 can output static images by setting `EmptyLTXVLatentVideo` `length = 1` (valid rule: `8n + 1`), disconnecting audio latents, and routing `VAEDecode` to `SaveImage`. However, due to `32x32` spatial compression, micro-detail sharpness is lower than `minimax_h3_image_pruned`.
* **LoRA Rule**: Must strictly match LTX-2.5 (22B) architecture; cap LoRA strength at `0.5–0.75` to avoid saturation on Turbo weights. **Incompatible** with `MysticXXX_MMH3-V5`.

---

## 3. Hardware Evaluation: `SulphurAI/Sulphur-3` on Intel Arc B580 (12GB VRAM)

Deploying `SulphurAI/Sulphur-3` on an **Intel Arc B580 (Battlemage, 12GB GDDR6, PyTorch XPU backend)** presents distinct trade-offs:

### Advantages (Pros)
1. **12GB VRAM Fits Quantized Checkpoints Cleanly**:
   * Full `s3.safetensors` is too large for 12GB VRAM, **but** the official `s3_w4a8.safetensors` (~11 GB) and community `Abiray/Sulphur-3-GGUF` (`Q3_K_M` / `Q4_K_S` / `Q4_K_M`, ~11–12.5 GB) fit within the B580's 12GB frame buffer, outperforming 8GB NVIDIA cards in the same price tier.
2. **Native Full Fine-Tune Eliminates Multi-LoRA Overhead**:
   * Because `Sulphur-3` has uncensored motion and anatomy baked directly into the DiT weights, it avoids stacking multiple heavy LoRA patches in VRAM—saving memory and reducing XPU kernel dispatch overhead.
3. **Full Ecosystem Compatibility**:
   * Directly reuses the existing `Sakura-MiniMax-H3-TextEncoder-Uncensored-Q4_K_M` and MiniMax-H3 Video/Audio VAEs without downloading a separate encoder stack.

### Disadvantages & Bottlenecks (Cons)
1. **W4A8 / FP8 Kernel Support Deficit on Intel XPU (Critical)**:
   * `s3_w4a8.safetensors` and FP8 weights are optimized for NVIDIA Ada/Hopper/Blackwell Tensor Cores. On Intel Arc B580 (XPU), native W4A8/FP8 hardware acceleration is largely unsupported in standard ComfyUI nodes, forcing slow software dequantization to `BF16`/`FP16` or causing `RuntimeError` / `NotImplementedError`.
   * **Mitigation**: Prefer **GGUF (`Abiray/Sulphur-3-GGUF`)** via `ComfyUI-GGUF` or `BF16` low-quant conversions rather than `W4A8` safetensors on XPU.
2. **Aggressive System RAM Offloading Required (~27–28 GB Total Footprint)**:
   * `Sakura Q4_K_M` Encoder (~15.5 GB) + `Sulphur-3` DiT (~11.5–12.5 GB) + Video/Audio VAEs exceed 12GB VRAM by >16 GB. ComfyUI must sequentially offload the Text Encoder to system RAM before loading the DiT into VRAM.
   * **Mitigation**: Ensure **>= 32 GB System DDR4/DDR5 RAM** (64 GB recommended) and enable `--lowvram` / sequential model offloading; keep PCIe Resizable BAR (ReBAR) enabled in BIOS to prevent severe PCIe transfer bottlenecks.
3. **20-Step Base Latency vs. Turbo Models**:
   * `Sulphur-3` is a non-Turbo base fine-tune (default `20 steps`). On B580 XPU, generating a 121-frame (5s @ 24fps) 720p audio-video clip takes significantly longer than `LTX-2.5` (4–8 steps) or `H3 + 4-step Turbo LoRA`.
   * **Mitigation**: Keep `s3_corrector.safetensors` disabled (`strength = 0`) during draft runs to save compute, or pair `Sulphur-3` with compatible H3 Turbo/Flash LoRAs (`HyperFlow H3 Flash` / `pi-H3`) at reduced step counts.

---

## 4. Local LLM Storyboard & Prompt Generator Repositories

To automate multi-shot scripts, character consistency, and model-specific prompt formatting locally without cloud API censorship:

### Recommended Repositories

| Repository | Deployment Type | H3 / LTX-2.5 Adaptation | Local Ollama & VRAM Unload | Key Capabilities |
| :--- | :--- | :--- | :--- | :--- |
| **`impacifist/ComfyUI-Storyboard-Generator`** | ComfyUI Custom Node | **Native Built-in** (Dedicated H3 & LTX 2.5 prompt rules) | Native Ollama + **Auto-Unload LLM toggle** | Tracks up to 5 character sheets, backgrounds, props, 75 camera moves; outputs per-shot `STRING` nodes. |
| **`impacifist/ai-video-storyboard-generator`** | Standalone Web App (Python 3.12, zero-dep, port `8765`) | **Native Built-in** (Same engine as above) | Native Ollama + Auto-Unload LLM | 3–60 shot breakdown, per-shot lock & regeneration, reference asset lists. |
| **`jkyx5588/ComfyUI-Kaleido`** | ComfyUI Custom Node | Generic (Customizable System Prompt) | Local Ollama / OpenAI API | `Kaleido Director (Storyboard)` + aesthetic advisor nodes for single-graph batch generation. |
| **`code-flu/AI-Video-Storyboard-Prompt-Generator`** | Single-file HTML/JS (Zero install) | Structured FL2V Template | Generates meta-prompts for local LLM | Enforces `Style Anchor`, `Subject Lock`, and split `Start Frame` / `End Frame` / `Video Motion` prompts. |
| **`seme-org/open-director`** | Full-stack Multi-Agent Studio | Generic Film Pipeline | Local OpenAI-compatible endpoint | 9-Agent automated script, storyboard, voiceover, and BGM production. |
| **`ellmos-ai/clip-storyboard-director`** | Local-first Python Orchestrator | Generic Multi-track | Local LLM | 4D scene state buffer and multi-track audio-video continuity. |

### SwarmUI Installation Path (ComfyUI Backend)
```bash
cd SwarmUI/dlbackend/comfy/ComfyUI/custom_nodes
git clone https://github.com/impacifist/ComfyUI-Storyboard-Generator.git
```
*(Restart SwarmUI and access nodes via the **Comfy Workflow** tab.)*

---

## 5. Optimal Multi-Model Production Workflow (B580 Strategy)

1. **Uncensored Screenwriter LLM**: Point the storyboard generator (`impacifist` or `code-flu`) to local `Ollama` (`http://127.0.0.1:11434/v1`) running an abliterated model (`Qwen3.5-9B-Heretic` or `Gemma-4-12B-Uncensored`), with **Auto-Unload VRAM** enabled so 12GB VRAM is completely freed before diffusion starts.
2. **Fast Motion & Concept Drafting (`LTX-2.5`)**: Feed single-shot T2V prompts into `ltx25_uncensored_v1.1-Q4_K_M` (4–8 steps) to rapidly validate camera choreography and pacing on B580.
3. **High-Detail Keyframe Relay (`H3-Image` -> `Sulphur-3` / `H3 FL2VA`)**:
   * Generate high-sharpness **Start Frame** and **End Frame** stills using `minimax_h3_image_pruned` + `Sakura` encoder.
   * Feed both frames into `Sulphur-3` (or `minimax_h3_fl2va_pruned` + `MysticXXX_MMH3-V5` + `turbo_4step`) to render synchronized video + audio.
   * Reuse Shot $N$'s **End Frame** as Shot $N+1$'s **Start Frame** to eliminate cross-shot character drift.
