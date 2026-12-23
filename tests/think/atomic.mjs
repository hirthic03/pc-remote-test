// Builds a small folder like the one Atomic Chat keeps its models and its engine in. The files have the real form, only tiny.
import { createHash } from 'node:crypto';
import { cpSync, mkdirSync, readFileSync, renameSync, writeFileSync, chmodSync, utimesSync } from 'node:fs';
import { dirname, join } from 'node:path';

const win = process.platform === 'win32';
export const target = win ? 'windows-x86_64-cuda13' : 'linux-x86_64-cuda13';
const u32 = (n) => { const b = Buffer.alloc(4); b.writeUInt32LE(n); return b; };
const u64 = (n) => { const b = Buffer.alloc(8); b.writeBigUInt64LE(BigInt(n)); return b; };
const text = (s) => Buffer.concat([u64(Buffer.byteLength(s)), Buffer.from(s)]);
const one = (v) => typeof v === 'string' ? [8, text(v)] : typeof v === 'boolean' ? [7, Buffer.from([v ? 1 : 0])] : typeof v === 'bigint' ? [11, (() => { const b = Buffer.alloc(8); b.writeBigInt64LE(v); return b; })()]
  : Number.isInteger(v) ? [5, (() => { const b = Buffer.alloc(4); b.writeInt32LE(v); return b; })()] : [6, (() => { const b = Buffer.alloc(4); b.writeFloatLE(v); return b; })()];
function field([key, v]) {
  if (!Array.isArray(v)) { const [t, b] = one(v); return Buffer.concat([text(key), u32(t), b]); }
  const parts = v.map(one);
  return Buffer.concat([text(key), u32(9), u32(parts[0][0]), u64(v.length), ...parts.map((p) => p[1])]);
}
function gguf(meta, tensors) {
  let at = 0;
  const infos = tensors.map(([name, dims]) => { const bytes = dims.reduce((a, b) => a * b, 4), i = Buffer.concat([text(name), u32(dims.length), ...dims.map(u64), u32(0), u64(at)]); at += Math.ceil(bytes / 32) * 32; return i; });
  const head = Buffer.concat([Buffer.from('GGUF'), u32(3), u64(tensors.length), u64(Object.keys(meta).length), ...Object.entries(meta).map(field), ...infos]);
  return Buffer.concat([head, Buffer.alloc((32 - head.length % 32) % 32), Buffer.alloc(at)]);
}

/** The stand-in for the engine needs none of the large parts of the stage. */
const light = (f) => !/[\\/](runtimes|wwwroot)([\\/]|$)/.test(f);

let extra = 256;
const letters = Array.from({ length: 256 }, (_, b) => String.fromCharCode((b >= 33 && b <= 126) || (b >= 161 && b <= 172) || b >= 174 ? b : extra++));
const special = ['<｜System｜>', '<｜User｜>', '<｜Assistant｜>', '<think>', '</think>', '｜DSML｜'];
const words = ['<｜begin▁of▁sentence｜>', '<｜end▁of▁sentence｜>', '<pad>', ...letters, ...special];
const first = {
  'general.architecture': 'deepseek41', 'deepseek41.block_count': 2, 'deepseek41.context_length': 1048576, 'deepseek41.embedding_length': 8, 'deepseek41.attention.head_count': 2, 'deepseek41.expert_count': 4, 'deepseek41.expert_used_count': 1,
  'deepseek41.rope.scaling.factor': 16, 'deepseek41.rope.scaling.original_context_length': 65536, 'deepseek41.rope.scaling.yarn_beta_fast': 32, 'deepseek41.rope.scaling.yarn_beta_slow': 1, 'deepseek41.rope.freq_base': 10000, 'deepseek41.attention.layer_norm_rms_epsilon': 0.5,
  'deepseek41.attention.key_length': 4, 'deepseek41.rope.dimension_count': 4, 'deepseek41.attention.q_lora_rank': 2, 'deepseek41.attention.sliding_window': 128, 'deepseek41.expert_feed_forward_length': 8, 'deepseek41.expert_weights_scale': 1.5, 'deepseek41.swiglu_clamp_exp': [10, 10],
  'deepseek41.attention.indexer.head_count': 2, 'deepseek41.attention.indexer.key_length': 4, 'deepseek41.attention.indexer.top_k': 2, 'deepseek41.attention.output_group_count': 2, 'deepseek41.attention.output_lora_rank': 2, 'deepseek41.attention.compress_ratios': [0, 0], 'deepseek41.attention.compress_rope_freq_base': 160000,
  'deepseek41.hyper_connection.count': 4, 'deepseek41.hyper_connection.sinkhorn_iterations': 20, 'deepseek41.hyper_connection.epsilon': 0.25, 'deepseek41.attention.kv_source_layers': [1], 'deepseek41.attention.indexer.source_layers': [1], 'deepseek41.attention.indexer.candidate_source_layer': 1, 'deepseek41.attention.indexer.candidate_top_k_blocks': 8, 'deepseek41.attention.indexer.candidate_block_size': 8,
  'deepseek41.ple.layers': [1], 'deepseek41.ple.ngram_size': 2, 'deepseek41.ple.heads_per_ngram': 1, 'deepseek41.embedding_length_per_layer_input': 8, 'deepseek41.ple.layer_multipliers': [3n, 5n], 'deepseek41.ple.head_offsets': [0n], 'deepseek41.ple.head_vocab_sizes': [7n], 'deepseek41.engram.pad_token_id': 2, 'deepseek41.engram.token_map': words.map((_, i) => i),
  'tokenizer.ggml.model': 'gpt2', 'tokenizer.ggml.pre': 'joyai-llm', 'tokenizer.ggml.tokens': words, 'tokenizer.ggml.token_type': words.map((_, i) => i >= 3 && i < 259 ? 1 : 3), 'tokenizer.ggml.merges': ['~ ~'], 'tokenizer.ggml.bos_token_id': 0, 'tokenizer.ggml.eos_token_id': 1,
};
const heavy = [['token_embd.weight', [8, words.length]], ['blk.1.engram_embd.weight', [8, 7]], ['blk.1.engram_kv.weight', [8, 8]], ['blk.1.engram_gate.weight', [8, 8]]];

/** @param stageDir the folder of the built Stage program, which plays the engine */
export function atomicHome(home, stageDir, { models = ['DeepSeek-V4.1-Flash-1214-Uncensored-GSQ-RCO-IQ2_XXS'], tag = 'atomic-v0.1.66-r10', cut = [] } = {}) {
  const quants = models.map((name) => {
    const id = `AtomicChat/${name}`, dir = join(home, 'llamacpp', 'models', 'AtomicChat', name);
    mkdirSync(dir, { recursive: true });
    const files = [gguf({ ...first, 'general.name': name, 'split.no': 0, 'split.count': 2 }, []), gguf({ 'split.no': 1, 'split.count': 2 }, heavy)].map((b, i) => [`${name}-0000${i + 1}-of-00002.gguf`, b]);
    for (const [f, b] of files) writeFileSync(join(dir, f), cut.includes(name) ? b.subarray(0, b.length - 32) : b);
    writeFileSync(join(dir, 'model.yml'), `decision: false\nembedding: false\nmodel_path: llamacpp/models/AtomicChat/${name}/${files[0][0]}\nname: ${id}\nsize_bytes: 1\n`);
    const when = new Date(Date.UTC(2026, 11, 20 + models.indexOf(name))); utimesSync(join(dir, 'model.yml'), when, when);
    return { model_repo: 'AtomicChat/x-GGUF', model_id: id, weights: files.map(([, b]) => ({ size: b.length, sha256: createHash('sha256').update(b).digest('hex') })), runtime: 'maya-ds4', context_length: 1048576, tools: true, reasoning: true, mtp: false };
  });
  const at = join(home, 'atomic-engine', 'backends', tag, target);
  mkdirSync(at, { recursive: true });
  cpSync(stageDir, at, { recursive: true, filter: light });
  const exe = win ? '.exe' : '';
  renameSync(join(at, 'PcRemote.Stage' + exe), join(at, 'maya-ds4' + exe));
  if (!win) chmodSync(join(at, 'maya-ds4'), 0o755);
  writeFileSync(join(at, 'strata-poly' + exe), 'the part for other models, 263 MB in truth');
  mkdirSync(join(at, 'dflash2'), { recursive: true }); writeFileSync(join(at, 'dflash2', 'model.safetensors'), 'not needed');
  const release = { tag, adapter_version: 3, minimum_core_version: '0.26.0', variants: [{ target, engine: { name: 'atomic-engine.zip', size: 1, sha256: createHash('sha256').update(tag).digest('hex') }, executable: 'strata-poly' + exe, maya_executable: 'maya-ds4' + exe, gpu_architectures: ['sm_86', 'sm_89', 'sm_120'], minimum_driver: '580.65', args: ['--model', '{weights}', '--max-context', '{context}'], mtp_args: ['--spec-auto'], mtp_off_args: ['--no-draft'], quants }] };
  writeFileSync(join(at, 'install.json'), JSON.stringify({ release, installed_at: 1797996742303 }));
  writeFileSync(join(at, '.atomic-owned'), 'atomic-chat\n');
  return { quants, engine: at, release };
}

/** A stand-in for nvidia-smi, from the same program. */
export function fakeSmi(dir, stageDir) {
  mkdirSync(dir, { recursive: true });
  cpSync(stageDir, dir, { recursive: true, filter: light });
  const exe = win ? '.exe' : '';
  renameSync(join(dir, 'PcRemote.Stage' + exe), join(dir, 'nvidia-smi' + exe));
  return join(dir, 'nvidia-smi' + exe);
}
