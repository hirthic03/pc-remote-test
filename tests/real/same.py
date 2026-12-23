"""Checks that two model files hold the same settings and, to the last bit, the same weights."""
import sys, numpy as np, gguf
a, b = (gguf.GGUFReader(p) for p in sys.argv[1:3])
fa, fb = ({k: v.contents() for k, v in r.fields.items() if not k.startswith("GGUF.")} for r in (a, b))
bad = [k for k in fa.keys() | fb.keys() if k not in fa or k not in fb or (fa[k] != fb[k])]
ta, tb = ({t.name: t for t in r.tensors} for r in (a, b))
wrong = [n for n in ta.keys() | tb.keys() if n not in ta or n not in tb or ta[n].tensor_type != tb[n].tensor_type or list(ta[n].shape) != list(tb[n].shape) or not np.array_equal(ta[n].data, tb[n].data)]
print(f"{len(fa)} settings, {len(ta)} parts; different settings: {bad}; different parts: {wrong[:5]} ({len(wrong)})")
sys.exit(1 if wrong or bad else 0)
