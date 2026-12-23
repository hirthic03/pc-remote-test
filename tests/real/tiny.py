"""Makes a tiny qwen3.5 model with random weights, in the layout Ollama publishes (the one that needs repair). For testing the repair and the real llama-server."""
import sys, numpy as np, gguf
# Small numbers: with larger ones this random model calculates nonsense (NaN) on texts of more than about 2000 tokens.
out, layout = sys.argv[1], sys.argv[2]            # layout: ollama | plain
A, rng = "qwen35", np.random.default_rng(7)
E, L, H, HK, FF, KV = 64, 4, 4, 16, 128, 2        # width, layers, heads, head size, feed forward, kv heads
CONV, STATE, DT, GROUP = 4, 16, 4, 2
w = gguf.GGUFWriter(out, A)
w.add_name("tiny"); w.add_block_count(L); w.add_context_length(16384); w.add_embedding_length(E); w.add_feed_forward_length(FF); w.add_head_count(H)
if layout == "ollama": w.add_array(f"{A}.attention.head_count_kv", [0, 0, 0, KV]); w.add_array(f"{A}.rope.dimension_sections", [4, 2, 2]); w.add_bool(f"{A}.ssm.v_head_reordered", True); w.add_uint32(f"{A}.vision.block_count", 1); w.add_uint32(f"{A}.image_token_id", 5)
else: w.add_uint32(f"{A}.attention.head_count_kv", KV); w.add_array(f"{A}.rope.dimension_sections", [4, 2, 2, 0])
w.add_key_length(HK); w.add_value_length(HK); w.add_layer_norm_rms_eps(1e-6); w.add_rope_freq_base(10000.0); w.add_rope_dimension_count(HK)
for k, v in dict(conv_kernel=CONV, inner_size=STATE * DT, state_size=STATE, time_step_rank=DT, group_count=GROUP).items(): w.add_uint32(f"{A}.ssm.{k}", v)
w.add_uint32(f"{A}.full_attention_interval", 4)
def byte_letters():
    bs = list(range(33, 127)) + list(range(161, 173)) + list(range(174, 256)); cs, n = bs[:], 0
    for b in range(256):
        if b not in bs: bs.append(b); cs.append(256 + n); n += 1
    return [chr(c) for _, c in sorted(zip(bs, cs))]
special = ["<|endoftext|>", "<|im_start|>", "<|im_end|>", "<think>", "</think>"]
tokens = byte_letters() + special
w.add_tokenizer_model("gpt2"); w.add_tokenizer_pre("qwen2"); w.add_token_list(tokens); w.add_token_types([1] * 256 + [3] * 3 + [4] * 2); w.add_token_merges(["a b"])
w.add_eos_token_id(258); w.add_bos_token_id(256); w.add_add_bos_token(False)
V = len(tokens)
def t(name, *shape): w.add_tensor(name, (rng.standard_normal(shape[::-1]) * 0.01).astype(np.float32))
if layout == "ollama": t("v.patch_embd.weight", 7, 3); 
t("token_embd.weight", E, V); t("output_norm.weight", E); t("output.weight", E, V)
key, val = STATE * GROUP, STATE * DT
for i in range(L):
    b = f"blk.{i}."
    t(b + "attn_norm.weight", E); t(b + "post_attention_norm.weight" if False else gguf.TENSOR_NAMES[gguf.MODEL_TENSOR.ATTN_POST_NORM].format(bid=i) + ".weight", E)
    if (i + 1) % 4 == 0:
        t(b + "attn_q.weight", E, HK * H * 2); t(b + "attn_k.weight", E, HK * KV); t(b + "attn_v.weight", E, HK * KV); t(b + "attn_output.weight", HK * H, E); t(b + "attn_q_norm.weight", HK); t(b + "attn_k_norm.weight", HK)
    else:
        N = lambda k: gguf.TENSOR_NAMES[k].format(bid=i); T = gguf.MODEL_TENSOR
        t(N(T.ATTN_QKV) + ".weight", E, key * 2 + val); t(N(T.ATTN_GATE) + ".weight", E, val); t(N(T.SSM_CONV1D) + ".weight", CONV, key * 2 + val)
        t(b + ("ssm_dt" if layout == "ollama" else "ssm_dt.bias"), DT); t(N(T.SSM_A), DT); t(N(T.SSM_BETA) + ".weight", E, DT); t(N(T.SSM_ALPHA) + ".weight", E, DT); t(N(T.SSM_NORM) + ".weight", STATE); t(N(T.SSM_OUT) + ".weight", val, E)
    t(b + "ffn_gate.weight", E, FF); t(b + "ffn_down.weight", FF, E); t(b + "ffn_up.weight", E, FF)
if layout == "ollama": t("mtp.fc.weight", 9, 5); t("mtp.layers.0.x.weight", 3)
w.write_header_to_file(); w.write_kv_data_to_file(); w.write_tensors_to_file(); w.close()
