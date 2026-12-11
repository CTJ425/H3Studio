#!/usr/bin/env python3
"""MiniMax-H3 Ref2VA test: replace a person in a source video with the person in a photo.

Runs through SwarmUI (which builds the MiniMaxH3ReferenceToVideo graph itself when the model is an
H3 video model and the request carries prompt images / videos), so the H3 Studio hooks still apply:
the local text encoder is used and ComfyUI is restarted on a model-family switch.

The prompt follows MiniMax's full-reference "video editing" format (subject_definitions, summary,
retention_analysis, detailed_description, overall_soundscape, non_diegetic_music). Write your own with
--prompt-file to describe the scene in detail; the official guide says detail matters a lot.

Only for people who agreed to it: your own face, or fictional people.

Example:
  python3 ref2va.py --photo me.jpg --video clip.mp4 --who "the man in the grey suit" \
      --scene "a man in a grey suit walks along a rainy street at night, the camera tracks beside him" \
      --seconds 3 --out ./out
"""
import argparse
import base64
import json
import mimetypes
import os
import sys
import time
import urllib.request

DEFAULT_MODEL = "minimax_h3_ref2va_pruned-Q4_K.gguf"


def post(base, name, body, timeout=60):
    req = urllib.request.Request(f"{base}/API/{name}", data=json.dumps(body).encode(), headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.load(r)


def data_url(path, fallback):
    mime = mimetypes.guess_type(path)[0] or fallback
    with open(path, "rb") as f:
        return f"data:{mime};base64,{base64.b64encode(f.read()).decode()}"


def frames_for(seconds, fps=24):
    """MiniMax-H3 clip lengths are 17k + 5 frames."""
    n = max(5, round(seconds * fps))
    while n % 17 != 5:
        n += 1
    return n


def build_prompt(who, scene, outfit, new_look):
    look = f", {new_look}" if new_look else ""
    if outfit == "photo":
        wear = "wearing the clothes shown in <Picture 1>"
        keep = "the face, hairstyle, body shape and clothing of the person in <Picture 1> are kept"
    else:
        wear = f"wearing the same outfit as {who} in <Video 1>"
        keep = f"the face, hairstyle and body shape of the person in <Picture 1> are kept, while the outfit stays the one {who} wears in <Video 1>"
    scene_text = f" {scene.strip().rstrip('.')}." if scene else ""
    return (
        "subject_definitions:\n"
        f"<Subject 1> is the person in <Picture 1>{look}.\n"
        "<Video 1> is the source video for the target video edit.\n\n"
        "summary:\n"
        f"[video editing + reference generation] The target video is an edited version of <Video 1>. {who.capitalize()} in <Video 1> "
        "is replaced by <Subject 1>, who performs the same movements with the same timing, while the camera movement, framing, "
        "lighting, background and every other person of <Video 1> stay unchanged.\n\n"
        "retention_analysis:\n"
        f"<Subject 1> (appears in [Shot 1]): fully_preserved - {keep}.\n"
        f"<Video 1> (source video editing): fully_preserved - the original camera framing and movement, lighting, setting, motion and "
        f"timing are maintained; only {who} is replaced by <Subject 1>.\n\n"
        "detailed_description:\n"
        "The target video is in realistic photographic style, matching the look of <Video 1>.\n"
        f"[Shot 1] The shot begins from the source <Video 1>.{scene_text} {who.capitalize()} is replaced by <Subject 1>, {wear}. "
        f"<Subject 1> has exactly the face and hairstyle of the person in <Picture 1>, and performs exactly the same poses, gestures, "
        f"steps and head turns as {who} in <Video 1>, at the same positions and the same moments. The camera, framing, lighting and "
        "background follow <Video 1> frame by frame.\n\n"
        "overall_soundscape:\n"
        "Natural ambient sound that matches the setting of <Video 1>.\n\n"
        "non_diegetic_music:\n"
        "None."
    )


def gpu_busy(base, comfy):
    try:
        with urllib.request.urlopen(f"{comfy}/queue", timeout=5) as r:
            q = json.load(r)
        if q.get("queue_running") or q.get("queue_pending"):
            return "ComfyUI is running a job"
    except Exception as ex:
        return f"ComfyUI not reachable ({ex})"
    try:
        s = post(base, "GetNewSession", {})["session_id"]
        st = post(base, "H3StudioSystemStats", {"session_id": s, "compact": True})
        if st.get("queue"):
            return "the H3 Studio GPU queue is not empty"
    except Exception:
        pass
    return None


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--photo", required=True, help="photo of the person to put in (<Picture 1>)")
    ap.add_argument("--video", required=True, help="source video, 2-15 s (<Video 1>); only the first --seconds are used")
    ap.add_argument("--who", default="the main person", help='who to replace in the source video, e.g. "the man in the grey suit"')
    ap.add_argument("--scene", default="", help="what happens in the source video (setting, action, camera); more detail helps")
    ap.add_argument("--new-look", default="", help="optional short description of the new person, e.g. 'a man in his 30s with short black hair'")
    ap.add_argument("--outfit", choices=["video", "photo"], default="video", help="keep the outfit from the source video (default) or take it from the photo")
    ap.add_argument("--prompt-file", help="use this prompt instead of the built one (use <Picture 1> and <Video 1>)")
    ap.add_argument("--seconds", type=float, default=3)
    ap.add_argument("--width", type=int, default=640)
    ap.add_argument("--height", type=int, default=352)
    ap.add_argument("--steps", type=int, default=8)
    ap.add_argument("--seed", type=int, default=-1)
    ap.add_argument("--model", default=DEFAULT_MODEL)
    ap.add_argument("--lora", default="", help="optional LoRA name (SwarmUI name, no extension)")
    ap.add_argument("--out", default="./ref2va-out")
    ap.add_argument("--swarm", default="http://127.0.0.1:7801")
    ap.add_argument("--comfy", default="http://127.0.0.1:8188")
    ap.add_argument("--force", action="store_true", help="start even if the GPU is busy (it will wait in SwarmUI's queue)")
    ap.add_argument("--dry-run", action="store_true", help="print the prompt and settings, do not generate")
    a = ap.parse_args()

    prompt = open(a.prompt_file, encoding="utf-8").read() if a.prompt_file else build_prompt(a.who, a.scene, a.outfit, a.new_look)
    frames = frames_for(a.seconds)
    body = {
        "prompt": prompt,
        "model": a.model,
        "images": 1,
        "steps": a.steps,
        "cfgscale": 1,  # H3 is CFG-distilled: above 1 aborts
        "sampler": "res_multistep",
        "scheduler": "simple",
        "vae": "minimax_h3_video_vae_fp16",
        "aspectratio": "Custom",
        "width": a.width,
        "height": a.height,
        "text2videoframes": frames,
        "videofps": 24,
        "seed": a.seed,
    }
    if a.lora:
        body["loras"] = a.lora
        body["loraweights"] = "1"
    if a.dry_run:
        print(json.dumps(body, ensure_ascii=False, indent=2))
        return
    for p in (a.photo, a.video):
        if not os.path.isfile(p):
            sys.exit(f"not found: {p}")
    busy = gpu_busy(a.swarm, a.comfy)
    if busy and not a.force:
        sys.exit(f"GPU busy: {busy}. Try again later, or pass --force to queue behind it.")
    body["promptimages"] = data_url(a.photo, "image/png")
    body["promptvideos"] = data_url(a.video, "video/mp4")
    body["session_id"] = post(a.swarm, "GetNewSession", {})["session_id"]

    print(f"Ref2VA: {a.width}x{a.height}, {frames} frames ({frames / 24:.1f} s), {a.steps} steps, model {a.model}", flush=True)
    started = time.time()
    result = post(a.swarm, "GenerateText2Image", body, timeout=3600)
    took = time.time() - started
    if result.get("error") or not result.get("images"):
        sys.exit(f"failed after {took:.0f} s: {result.get('error') or result}")
    os.makedirs(a.out, exist_ok=True)
    for url in result["images"]:
        name = os.path.basename(url.split("?")[0])
        dest = os.path.join(a.out, name)
        with urllib.request.urlopen(f"{a.swarm}/{url.lstrip('/')}", timeout=120) as r, open(dest, "wb") as f:
            f.write(r.read())
        print(f"saved {dest}")
    print(f"done in {took:.0f} s")


if __name__ == "__main__":
    main()
