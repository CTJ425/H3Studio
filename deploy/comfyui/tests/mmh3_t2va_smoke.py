"""MiniMax-H3 T2VA smoke test against local ComfyUI (API format)."""
import json, sys, time, urllib.request

API = "http://127.0.0.1:8188"
SEED = 20261209
PROMPT = (
    "A small golden retriever puppy runs across a sunny green park lawn toward the camera, "
    "ears flapping, tail wagging, soft afternoon light, shallow depth of field, smooth low tracking shot. "
    "Audio: cheerful puppy barks, light footsteps on grass, birds chirping in the background."
)

wf = {
    "1": {"class_type": "UnetLoaderGGUF", "inputs": {"unet_name": "minimax_h3_fl2va_pruned-Q4_K.gguf"}},
    "2": {"class_type": "LoraLoaderModelOnly", "inputs": {"model": ["1", 0],
          "lora_name": "minimax_h3_fl2v_turbo_4step_v1.0_768p_comfyui_bf16.safetensors", "strength_model": 1.0}},
    "3": {"class_type": "LoraLoaderModelOnly", "inputs": {"model": ["2", 0],
          "lora_name": "MysticXXX_MMH3-V5.safetensors", "strength_model": 0.65}},
    "4": {"class_type": "CLIPLoaderGGUF", "inputs": {"clip_name": "qwen3vl_32b_minimax_h3-Q4_K_M.gguf", "type": "minimax"}},
    "5": {"class_type": "VAELoader", "inputs": {"vae_name": "minimax_h3_video_vae_fp16.safetensors"}},
    "6": {"class_type": "VAELoader", "inputs": {"vae_name": "minimax_h3_audio_vae_fp32.safetensors"}},
    "7": {"class_type": "MiniMaxH3ImageToVideo", "inputs": {"clip": ["4", 0], "vae": ["5", 0],
          "prompt": PROMPT, "width": 640, "height": 352, "length": 124}},
    "8": {"class_type": "RandomNoise", "inputs": {"noise_seed": SEED}},
    "9": {"class_type": "BasicGuider", "inputs": {"model": ["3", 0], "conditioning": ["7", 0]}},
    "10": {"class_type": "KSamplerSelect", "inputs": {"sampler_name": "res_multistep"}},
    "11": {"class_type": "BasicScheduler", "inputs": {"model": ["3", 0], "scheduler": "simple", "steps": 4, "denoise": 1.0}},
    "12": {"class_type": "SamplerCustomAdvanced", "inputs": {"noise": ["8", 0], "guider": ["9", 0],
          "sampler": ["10", 0], "sigmas": ["11", 0], "latent_image": ["7", 1]}},
    "13": {"class_type": "VAEDecodeTiled", "inputs": {"samples": ["12", 0], "vae": ["5", 0],
          "tile_size": 512, "overlap": 64, "temporal_size": 64, "temporal_overlap": 8}},
    "14": {"class_type": "VAEDecodeAudio", "inputs": {"samples": ["12", 0], "vae": ["6", 0]}},
    "15": {"class_type": "CreateVideo", "inputs": {"images": ["13", 0], "audio": ["14", 0], "fps": 24.0}},
    "16": {"class_type": "SaveVideo", "inputs": {"video": ["15", 0], "filename_prefix": "test/mmh3_t2va_5s",
          "format": "auto", "format.codec": "auto"}},
}

def call(path, data=None):
    req = urllib.request.Request(API + path, data=json.dumps(data).encode() if data else None,
                                 headers={"Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req) as r:
            return json.load(r)
    except urllib.error.HTTPError as e:
        print("HTTP", e.code, e.read().decode()[:3000]); sys.exit(1)

t0 = time.time()
pid = call("/prompt", {"prompt": wf, "client_id": "h3-smoke"})["prompt_id"]
print("queued", pid, flush=True)
while True:
    time.sleep(10)
    h = call(f"/history/{pid}")
    if pid in h:
        st = h[pid]["status"]
        print("status:", st.get("status_str"), "completed:", st.get("completed"))
        for m in st.get("messages", []):
            if m[0] in ("execution_error", "execution_interrupted"):
                print(json.dumps(m[1], ensure_ascii=False)[:3000])
        for nid, out in h[pid]["outputs"].items():
            print(nid, json.dumps(out)[:500])
        break
    print(f"... {time.time()-t0:.0f}s", flush=True)
print(f"total {time.time()-t0:.1f}s")
