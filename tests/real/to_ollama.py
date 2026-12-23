"""Turns a plain qwen3.5 file into the layout Ollama publishes: the differences that llama-ollama-compat.cpp repairs, the other way round, with some picture and mtp parts added.
Puts it into a folder built like Ollama's own. Usage: to_ollama.py plain.gguf store name"""
import sys, os, json, hashlib, struct, numpy as np, gguf
src, store, name = sys.argv[1:4]; fam, tag = name.split(":")
r = gguf.GGUFReader(src); A = "qwen35"; tmp = os.path.join(store, "tmp.gguf"); os.makedirs(os.path.join(store, "blobs"), exist_ok=True)
w = gguf.GGUFWriter(tmp, A); T = gguf.GGUFValueType
layers = int(r.fields[f"{A}.block_count"].contents()); every = int(r.fields[f"{A}.full_attention_interval"].contents()) if f"{A}.full_attention_interval" in r.fields else 4
for key, f in r.fields.items():
    if key.startswith("GGUF.") or key == "general.architecture": continue
    if key == f"{A}.attention.head_count_kv":
        n = int(f.contents()) if not isinstance(f.contents(), list) else max(f.contents())
        w.add_array(key, [n if (i + 1) % every == 0 else 0 for i in range(layers)]); continue
    if key == f"{A}.rope.dimension_sections": w.add_array(key, list(f.contents())[:3]); continue
    kind = f.types[0]; w.add_key_value(key, f.contents(), kind, f.types[-1] if kind == T.ARRAY else None)
w.add_uint32(f"{A}.vision.block_count", 24); w.add_uint32(f"{A}.image_token_id", 5); w.add_bool(f"{A}.ssm.v_head_reordered", True); w.add_bool(f"{A}.rope.mrope_interleaved", True)
extra = {"v.patch_embd.weight": np.ones((3, 7), np.float32), "mm.0.weight": np.ones((5,), np.float32), "mtp.fc.weight": np.ones((9, 5), np.float32)}
w.add_tensor("v.patch_embd.weight", extra.pop("v.patch_embd.weight"))
for i, t in enumerate(r.tensors):
    n = t.name.replace(".ssm_dt.bias", ".ssm_dt")
    w.add_tensor(n, t.data, raw_shape=t.data.shape, raw_dtype=t.tensor_type)
    if i == 40: w.add_tensor("mm.0.weight", extra.pop("mm.0.weight"))
w.add_tensor("mtp.fc.weight", extra.pop("mtp.fc.weight"))
w.write_header_to_file(); w.write_kv_data_to_file(); w.write_tensors_to_file(); w.close()
h = hashlib.sha256()
with open(tmp, "rb") as f:
    for b in iter(lambda: f.read(1 << 22), b""): h.update(b)
os.rename(tmp, os.path.join(store, "blobs", "sha256-" + h.hexdigest()))
m = os.path.join(store, "manifests", "registry.ollama.ai", "library", fam); os.makedirs(m, exist_ok=True)
json.dump({"schemaVersion": 2, "layers": [{"mediaType": "application/vnd.ollama.image.license", "digest": "sha256:" + "0" * 64, "size": 1}, {"mediaType": "application/vnd.ollama.image.model", "digest": "sha256:" + h.hexdigest(), "size": 1}]}, open(os.path.join(m, tag), "w"))
print("made", h.hexdigest())
