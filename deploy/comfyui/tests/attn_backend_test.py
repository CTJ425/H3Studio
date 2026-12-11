"""Run after restarting ComfyUI with a given OMNI_ATTN_BACKEND (label passed as argv[1]).

Measures MiniMax speed (124f and 241f, warm) and whether LTX follows the prompt.
"""
import sys, pathlib
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from suite import mmh3, ltx, run  # noqa: E402
from bench_vs_windows import LTX_CAR, LTX_DOG, MM_PROMPT  # noqa: E402

label = sys.argv[1] if len(sys.argv) > 1 else "torch"
run(f"attn-{label}-mmh3-124f-warmup", mmh3(MM_PROMPT, 21, prefix=f"attn_{label}/mmh3_124f"))
run(f"attn-{label}-mmh3-124f", mmh3(MM_PROMPT, 22, prefix=f"attn_{label}/mmh3_124f"))
run(f"attn-{label}-mmh3-241f", mmh3(MM_PROMPT, 12, length=241, prefix=f"attn_{label}/mmh3_241f"))
run(f"attn-{label}-ltx-car", ltx(LTX_CAR, 777, prefix=f"attn_{label}/ltx_car"))
run(f"attn-{label}-ltx-dog", ltx(LTX_DOG, 778, prefix=f"attn_{label}/ltx_dog"))
