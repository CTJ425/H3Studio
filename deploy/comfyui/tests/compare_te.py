"""Sakura vs qwen3vl_32b text encoder: same prompts + seeds, grouped by encoder (warm timings)."""
import sys, pathlib
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from suite import mmh3, run, QWEN_VL, SAKURA  # noqa: E402

CASES = [
    ("portrait", 31, None,
     "Close-up of a young Japanese woman with short black hair laughing in a cozy cafe, warm window light, "
     "she lifts a coffee cup and smiles at the camera. Audio: soft cafe chatter, cups clinking, light jazz."),
    ("action", 32, None,
     "A skateboarder performs a kickflip down a concrete stair set in an urban plaza at golden hour, "
     "the camera follows low and fast. Audio: wheels rolling, board snapping, crowd cheering."),
    ("landscape", 33, None,
     "Aerial shot slowly gliding over misty green rice terraces in the mountains at sunrise, "
     "a small farmer walks along the ridge. Audio: wind, distant birds, gentle flute melody."),
    ("fl2va", 34, "puppy_last.png",
     "The golden retriever puppy slows down, sits on the grass, looks up at the camera and wags its tail happily. "
     "Audio: soft panting, two short happy barks, birds chirping."),
]

if __name__ == "__main__":
    for te_name, te in (("qwen3vl", QWEN_VL), ("sakura", SAKURA)):
        for case, seed, ff, prompt in CASES:
            run(f"te-{te_name}-{case}", mmh3(prompt, seed, te=te, first_frame=ff, prefix=f"compare_te/{case}_{te_name}"))
