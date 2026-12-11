"""Convert API-format workflows into ComfyUI UI workflows using the real frontend, then verify round-trip.

Run with the Playwright venv:  <venv>/bin/python make_ui_workflows.py
Writes to comfy-data/user/default/workflows/<name>.json
"""
import json, sys, pathlib, urllib.request
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from suite import mmh3, ltx, QWEN_VL, SAKURA  # noqa: E402
from playwright.sync_api import sync_playwright  # noqa: E402

API = "http://127.0.0.1:8188"

PROMPT_T2VA = ("A small golden retriever puppy runs across a sunny green park lawn toward the camera, "
               "ears flapping, tail wagging, soft afternoon light, shallow depth of field, smooth low tracking shot. "
               "Audio: cheerful puppy barks, light footsteps on grass, birds chirping in the background.")
PROMPT_FL2VA = ("The golden retriever puppy slows down, sits on the grass, looks up at the camera and wags its tail happily. "
                "Audio: soft panting, two short happy barks, birds chirping.")
PROMPT_LTX = ("A glossy red vintage 1960s sports car speeds along a winding coastal highway carved into green cliffs at sunset. "
              "The camera is a drone following the car from behind and slightly above, keeping the car centered in frame. "
              "Audio: a deep engine roar, tires on asphalt, distant waves and wind.")


def workflows(te):
    return {
        "H3 MiniMax T2VA (文生影片 5s)": mmh3(PROMPT_T2VA, 20261209, te=te, prefix="mmh3/t2va"),
        "H3 MiniMax FL2VA (圖生影片 5s)": mmh3(PROMPT_FL2VA, 4242, te=te, first_frame="puppy_last.png", prefix="mmh3/fl2va"),
        "H3 LTX-2.5 T2V (5s)": ltx(PROMPT_LTX, 777, prefix="ltx25/t2v"),
    }


def lits(n):
    return {k: v for k, v in n["inputs"].items() if not isinstance(v, list)}


def covers(ui_node, api_node):
    """UI node has every literal the API node sets (numbers compared by value; UI may add optional defaults)."""
    u = lits(ui_node)
    return ui_node["class_type"] == api_node["class_type"] and all(
        k in u and (u[k] == v or (isinstance(v, (int, float)) and isinstance(u[k], (int, float)) and float(u[k]) == float(v)))
        for k, v in lits(api_node).items())


def roundtrip_ok(api, back):
    if len(api) != len(back):
        return False, f"node count {len(api)} vs {len(back)}"
    pool = list(back.values())
    for n in api.values():
        m = next((u for u in pool if covers(u, n)), None)
        if m is None:
            return False, f"missing {n['class_type']} {lits(n)}"
        pool.remove(m)
    return True, ""


def save_userdata(name, data):
    path = urllib.parse.quote(f"workflows/{name}.json", safe="")
    req = urllib.request.Request(f"{API}/api/userdata/{path}?overwrite=true", method="POST",
                                 data=json.dumps(data, ensure_ascii=False, indent=1).encode(),
                                 headers={"Content-Type": "application/json"})
    urllib.request.urlopen(req).read()


def main(te):
    import urllib.parse  # noqa: F401
    with sync_playwright() as p:
        b = p.chromium.launch()
        pg = b.new_page(viewport={"width": 1600, "height": 1000})
        errs = []
        pg.on("pageerror", lambda e: errs.append(str(e)))
        pg.goto(API, wait_until="networkidle", timeout=120000)
        pg.wait_for_function("() => window.app && window.app.graph", timeout=120000)
        for name, api in workflows(te).items():
            ui = pg.evaluate("""async ([api, name]) => {
                await window.app.loadApiJson(api, name);
                window.app.graph.arrange(80);
                return window.app.graph.serialize();
            }""", [api, name])
            back = pg.evaluate("""async (ui) => {
                await window.app.loadGraphData(ui, true, true, null);
                const r = await window.app.graphToPrompt();
                return r.output;
            }""", ui)
            same, why = roundtrip_ok(api, back)
            print(f"{name}: nodes={len(ui['nodes'])} roundtrip={'OK' if same else 'MISMATCH ' + why}")
            if not same:
                continue
            save_userdata(name, ui)
            pg.screenshot(path=f"/tmp/claude-1000/s/930765498097/scratchpad/wf_{len(name)}.png")
        print("page errors:", errs[:5])
        b.close()


if __name__ == "__main__":
    main(SAKURA if "--sakura" in sys.argv else QWEN_VL)
