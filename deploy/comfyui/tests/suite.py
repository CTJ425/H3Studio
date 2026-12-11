"""B580 ComfyUI test suite: FL2VA, Sakura TE, LTX-2.5, multi-shot stability.

Usage: python3 suite.py [fl2va|sakura|ltx|stability|all]
Results: tests/results/suite-results.jsonl
"""
import json, re, subprocess, sys, time, urllib.request
from pathlib import Path

API = "http://127.0.0.1:8188"
ROOT = Path(__file__).resolve().parents[3]
OUT = ROOT / "comfy-data" / "output"
INP = ROOT / "comfy-data" / "input"
RESULTS = Path(__file__).resolve().parent / "results" / "suite-results.jsonl"

QWEN_VL = "qwen3vl_32b_minimax_h3-Q4_K_M.gguf"
SAKURA = "Sakura-MiniMax-H3-TextEncoder-Uncensored-Q4_K_M-14.05GiB.gguf"
PUPPY = ("A small golden retriever puppy runs across a sunny green park lawn toward the camera, "
         "ears flapping, tail wagging, soft afternoon light, shallow depth of field, smooth low tracking shot. "
         "Audio: cheerful puppy barks, light footsteps on grass, birds chirping in the background.")


def mmh3(prompt, seed, te=QWEN_VL, first_frame=None, w=640, h=352, length=124, prefix="test/mmh3"):
    wf = {
        "1": {"class_type": "UnetLoaderGGUF", "inputs": {"unet_name": "minimax_h3_fl2va_pruned-Q4_K.gguf"}},
        "2": {"class_type": "LoraLoaderModelOnly", "inputs": {"model": ["1", 0],
              "lora_name": "minimax_h3_fl2v_turbo_4step_v1.0_768p_comfyui_bf16.safetensors", "strength_model": 1.0}},
        "3": {"class_type": "LoraLoaderModelOnly", "inputs": {"model": ["2", 0],
              "lora_name": "MysticXXX_MMH3-V5.safetensors", "strength_model": 0.65}},
        "4": {"class_type": "CLIPLoaderGGUF", "inputs": {"clip_name": te, "type": "minimax"}},
        "5": {"class_type": "VAELoader", "inputs": {"vae_name": "minimax_h3_video_vae_fp16.safetensors"}},
        "6": {"class_type": "VAELoader", "inputs": {"vae_name": "minimax_h3_audio_vae_fp32.safetensors"}},
        "7": {"class_type": "MiniMaxH3ImageToVideo", "inputs": {"clip": ["4", 0], "vae": ["5", 0],
              "prompt": prompt, "width": w, "height": h, "length": length}},
        "8": {"class_type": "RandomNoise", "inputs": {"noise_seed": seed}},
        "9": {"class_type": "BasicGuider", "inputs": {"model": ["3", 0], "conditioning": ["7", 0]}},
        "10": {"class_type": "KSamplerSelect", "inputs": {"sampler_name": "res_multistep"}},
        "11": {"class_type": "BasicScheduler", "inputs": {"model": ["3", 0], "scheduler": "simple", "steps": 4, "denoise": 1.0}},
        "12": {"class_type": "SamplerCustomAdvanced", "inputs": {"noise": ["8", 0], "guider": ["9", 0],
               "sampler": ["10", 0], "sigmas": ["11", 0], "latent_image": ["7", 1]}},
        "13": {"class_type": "VAEDecodeTiled", "inputs": {"samples": ["12", 0], "vae": ["5", 0],
               "tile_size": 512, "overlap": 64, "temporal_size": 64, "temporal_overlap": 8}},
        "14": {"class_type": "VAEDecodeAudio", "inputs": {"samples": ["12", 0], "vae": ["6", 0]}},
        "15": {"class_type": "CreateVideo", "inputs": {"images": ["13", 0], "audio": ["14", 0], "fps": 24.0}},
        "16": {"class_type": "SaveVideo", "inputs": {"video": ["15", 0], "filename_prefix": prefix,
               "format": "auto", "format.codec": "auto"}},
    }
    if first_frame:
        wf["17"] = {"class_type": "LoadImage", "inputs": {"image": first_frame}}
        wf["7"]["inputs"]["first_frame"] = ["17", 0]
    return wf


LTX_SIGMAS = "1.0, 0.99375, 0.9875, 0.98125, 0.975, 0.909375, 0.725, 0.421875, 0.0"


def ltx(prompt, seed, w=640, h=384, length=121, prefix="test/ltx25"):
    return {
        "1": {"class_type": "UnetLoaderGGUF", "inputs": {"unet_name": "ltx25_uncensored_v1.1-Q4_K_M.gguf"}},
        "2": {"class_type": "CLIPLoaderGGUF", "inputs": {"clip_name": "gemma4_12b_ltx25_uncensored-Q4_K_M.gguf", "type": "ltxv"}},
        "3": {"class_type": "VAELoader", "inputs": {"vae_name": "ltx25_uncensored_video_vae.safetensors"}},
        "4": {"class_type": "VAELoader", "inputs": {"vae_name": "ltx25_uncensored_audio_vae.safetensors"}},
        "5": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 0], "text": prompt}},
        # cfg=1 不算 uncond：空白 negative 用 ConditioningZeroOut，省一次 Gemma 編碼（ISSUES #2）
        "6": {"class_type": "ConditioningZeroOut", "inputs": {"conditioning": ["5", 0]}},
        "7": {"class_type": "LTXVConditioning", "inputs": {"positive": ["5", 0], "negative": ["6", 0], "frame_rate": 24.0}},
        "8": {"class_type": "EmptyLTXVLatentVideo", "inputs": {"width": w, "height": h, "length": length, "batch_size": 1}},
        "9": {"class_type": "LTXVEmptyLatentAudio", "inputs": {"frames_number": length, "frame_rate": 24, "batch_size": 1, "audio_vae": ["4", 0]}},
        "10": {"class_type": "LTXVConcatAVLatent", "inputs": {"video_latent": ["8", 0], "audio_latent": ["9", 0]}},
        "11": {"class_type": "CFGGuider", "inputs": {"model": ["1", 0], "positive": ["7", 0], "negative": ["7", 1], "cfg": 1.0}},
        "12": {"class_type": "KSamplerSelect", "inputs": {"sampler_name": "euler_ancestral"}},
        "13": {"class_type": "ManualSigmas", "inputs": {"sigmas": LTX_SIGMAS}},
        "14": {"class_type": "RandomNoise", "inputs": {"noise_seed": seed}},
        "15": {"class_type": "SamplerCustomAdvanced", "inputs": {"noise": ["14", 0], "guider": ["11", 0],
               "sampler": ["12", 0], "sigmas": ["13", 0], "latent_image": ["10", 0]}},
        "16": {"class_type": "LTXVSeparateAVLatent", "inputs": {"av_latent": ["15", 0]}},
        "17": {"class_type": "VAEDecodeTiled", "inputs": {"samples": ["16", 0], "vae": ["3", 0],
               "tile_size": 512, "overlap": 64, "temporal_size": 64, "temporal_overlap": 16}},
        "18": {"class_type": "LTXVAudioVAEDecode", "inputs": {"samples": ["16", 1], "audio_vae": ["4", 0]}},
        "19": {"class_type": "CreateVideo", "inputs": {"images": ["17", 0], "audio": ["18", 0], "fps": 24.0}},
        "20": {"class_type": "SaveVideo", "inputs": {"video": ["19", 0], "filename_prefix": prefix,
               "format": "auto", "format.codec": "auto"}},
    }


def call(path, data=None):
    req = urllib.request.Request(API + path, data=json.dumps(data).encode() if data else None,
                                 headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=60) as r:
        return json.load(r)


def container_log_since(t0):
    p = subprocess.run(["sudo", "docker", "logs", "--since", str(int(t0) - 1), "h3-comfyui"],
                       capture_output=True, text=True)
    return (p.stdout + p.stderr).replace("\r", "\n")


def run(name, wf, timeout=1800):
    t0 = time.time()
    try:
        pid = call("/prompt", {"prompt": wf, "client_id": "h3-suite"})["prompt_id"]
    except urllib.error.HTTPError as e:
        rec = {"name": name, "ok": False, "error": "rejected: " + e.read().decode()[:1500]}
        return record(rec)
    print(f"[{name}] queued {pid}", flush=True)
    while True:
        time.sleep(5)
        h = call(f"/history/{pid}")
        if pid in h:
            break
        if time.time() - t0 > timeout:
            call("/interrupt", {})
            return record({"name": name, "ok": False, "error": f"timeout {timeout}s", "total_s": round(time.time() - t0, 1)})
    st = h[pid]["status"]
    log = container_log_since(t0)
    rates = re.findall(r"(\d+\.\d+)s/it\]", log)
    executed = re.findall(r"Prompt executed in ([\d.]+) seconds", log)
    err = None
    for m in st.get("messages", []):
        if m[0] in ("execution_error", "execution_interrupted"):
            err = {k: m[1].get(k) for k in ("node_type", "exception_type", "exception_message")}
    files = [o for out in h[pid]["outputs"].values() for o in out.get("images", [])]
    rec = {"name": name, "ok": st.get("status_str") == "success", "total_s": round(time.time() - t0, 1),
           "exec_s": float(executed[-1]) if executed else None,
           "s_per_step": float(rates[-1]) if rates else None,
           "device_lost": "DEVICE_LOST" in log, "error": err,
           "file": f"{files[0]['subfolder']}/{files[0]['filename']}" if files else None,
           "meta": files[0].get("metadata") if files else None}
    return record(rec)


def record(rec):
    rec["at"] = time.strftime("%Y-%m-%d %H:%M:%S")
    print(json.dumps(rec, ensure_ascii=False), flush=True)
    RESULTS.parent.mkdir(parents=True, exist_ok=True)
    with RESULTS.open("a") as f:
        f.write(json.dumps(rec, ensure_ascii=False) + "\n")
    return rec


def last_frame(video_rel, name):
    dst = INP / name
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-sseof", "-0.1", "-i", str(OUT / video_rel),
                    "-frames:v", "1", "-update", "1", str(dst)], check=True)
    return name


def t_fl2va():
    ff = last_frame("test/mmh3_t2va_5s_00001_.mp4", "puppy_last.png")
    run("1-fl2va-qwen3vl", mmh3(
        "The golden retriever puppy slows down, sits on the grass, looks up at the camera and wags its tail happily. "
        "Audio: soft panting, two short happy barks, birds chirping.", 4242, first_frame=ff, prefix="test/1_fl2va"))


def t_sakura():
    run("2a-t2va-sakura", mmh3(PUPPY, 20261209, te=SAKURA, prefix="test/2a_sakura_t2va"))
    run("2b-fl2va-sakura(expect-fail)", mmh3("The puppy sits down and wags its tail.", 4242, te=SAKURA,
        first_frame="puppy_last.png", prefix="test/2b_sakura_fl2va"))


def t_ltx():
    run("3-ltx25-t2v", ltx(
        "A red vintage sports car drives along a winding coastal road at sunset, waves crashing on rocks below, "
        "warm golden light, cinematic drone tracking shot. Audio: engine roar, ocean waves, wind.", 777))


STAB_PROMPTS = [
    "A tabby cat stretches on a sunny windowsill, then yawns. Audio: soft purring, distant traffic.",
    "Rain falls on a neon-lit city street at night, people with umbrellas pass by. Audio: rain, footsteps, distant music.",
    "A chef flips vegetables in a flaming wok in a busy kitchen. Audio: sizzling, clanging pans.",
    "Ocean waves roll onto a white sand beach at sunrise, seagulls fly overhead. Audio: waves, seagull calls.",
    "A young woman in a red coat walks through falling autumn leaves in a park. Audio: rustling leaves, footsteps.",
    "A steam train crosses a stone bridge in the mountains. Audio: train whistle, chugging engine.",
    "A hummingbird hovers near pink flowers in slow motion. Audio: wing buzz, gentle breeze.",
    "Kids laugh while running through a water sprinkler in a backyard. Audio: laughter, splashing water.",
]


def t_stability(n=8):
    for i, p in enumerate(STAB_PROMPTS[:n], 1):
        r = run(f"4-stability-{i}/{n}", mmh3(p, 1000 + i, prefix=f"test/4_stab_{i:02d}"))
        if not r["ok"]:
            print("stop: failure", flush=True)
            break


if __name__ == "__main__":
    which = sys.argv[1] if len(sys.argv) > 1 else "all"
    for key, fn in [("fl2va", t_fl2va), ("sakura", t_sakura), ("ltx", t_ltx), ("stability", t_stability)]:
        if which in (key, "all"):
            fn()
