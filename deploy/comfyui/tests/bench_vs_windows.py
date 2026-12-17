"""Apples-to-apples benchmark against Windows records (docs/archive/reports/*).

Windows baselines:
  MiniMax-H3 640x352x241, 4 steps, Turbo+MysticV5: 214-254 s/job (p10 e2e normal-minimax)
  LTX-2.5    640x384x121, 8 steps:                7.0 s/step, 96-100 s/shot (t2v-fast log, 10-min report)
  LTX-2.5    640x384x241:                         436 s/job (p10 e2e normal-ltx)
"""
import sys, pathlib
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from suite import mmh3, ltx, run

LTX_CAR = ("A glossy red vintage 1960s sports car speeds along a winding coastal highway carved into green cliffs at sunset. "
           "The camera is a drone following the car from behind and slightly above, keeping the car centered in frame "
           "as it takes a sweeping left curve. Golden sunlight glints off the chrome bumper, the car's tail lights glow, "
           "waves crash against dark rocks far below the road, and a light haze hangs over the ocean. "
           "Audio: a deep engine roar rising through the curve, tires on asphalt, distant waves and wind.")
LTX_DOG = ("A golden retriever puppy runs across a sunny green park lawn straight toward the camera, ears flapping and tail "
           "wagging, its paws kicking up small bits of grass. The camera stays low at ground level and slowly tracks backward. "
           "Warm afternoon light, shallow depth of field, trees softly blurred in the background. "
           "Audio: cheerful puppy barks, light footsteps on grass, birds chirping.")
MM_PROMPT = ("A young woman in a red coat walks through falling autumn leaves in a park, handheld tracking shot. "
             "Audio: rustling leaves, footsteps.")

if __name__ == "__main__":
    # MiniMax: same length as Windows e2e (241 frames); first run warms the cache
    run("bench-mmh3-241f-a", mmh3(MM_PROMPT, 11, length=241, prefix="bench/mmh3_241f"))
    run("bench-mmh3-241f-b", mmh3(MM_PROMPT, 12, length=241, prefix="bench/mmh3_241f"))
    # LTX: detailed prompts (LTX prefers long, concrete descriptions); 2nd/3rd runs are warm
    run("bench-ltx-121f-car", ltx(LTX_CAR, 777, prefix="bench/ltx_121f_car"))
    run("bench-ltx-121f-dog", ltx(LTX_DOG, 778, prefix="bench/ltx_121f_dog"))
    run("bench-ltx-241f-car", ltx(LTX_CAR, 779, length=241, prefix="bench/ltx_241f_car"))
