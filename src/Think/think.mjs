// Wakes the owner's big model for one hard question and puts it to sleep again.
// It runs in the owner's own session, started by PC Remote's hands, and takes orders only from them, one JSON line each on its input.
// Atomic Chat's own files are only read: the models stay where they are, the engine is copied once, and the app itself is never steered.
// The engine code is that of Atomic Chat (MIT), the same version as on the PC. Of it only the engine is used: no telemetry, no downloads, no network but 127.0.0.1.
import { createHash } from 'node:crypto';
import { execFile } from 'node:child_process';
import { copyFile, mkdir, open, readdir, readFile, rename, rm, stat } from 'node:fs/promises';
import { constants, setPriority, totalmem } from 'node:os';
import { join, relative } from 'node:path';
import { createInterface } from 'node:readline';
import { isDeepStrictEqual, promisify } from 'node:util';
import { wireAtomicEngine } from './node_modules/@atomic-chat/core/dist/core/atomic-engine.js';
import { dataLayout, nodeDataFolderEnv, resolveDataFolder } from './node_modules/@atomic-chat/core/dist/config/index.js';
import { atomicEngineDescriptor, parseAtomicManifest } from './node_modules/@atomic-chat/core/dist/engine-builds/atomic-engine.js';

const value = (name) => { const i = process.argv.indexOf(name); return i > 0 ? process.argv[i + 1] : undefined; };
const own = value('--own'), platform = process.platform;
if (!own) { console.error('Usage: think.mjs --own <own folder> [--from <data folder of Atomic Chat>]'); process.exit(2); }
// Atomic Chat can be told to keep its data elsewhere. Its own small settings file says where.
const from = value('--from') ?? resolveDataFolder(nodeDataFolderEnv());

/** Each state names the newest order it knows of, so that an old word is never taken for the answer to a new order. */
let order = 0;
const say = (o) => process.stdout.write(JSON.stringify(o.state ? { ...o, n: order } : o) + '\n');
class Known extends Error { constructor(code, message) { super(message); this.code = code; } }

/** The card as Windows' own driver tool describes it. */
async function facts() {
  const exe = value('--smi') ?? (platform === 'win32' ? join(process.env.SystemRoot ?? 'C:\\Windows', 'System32', 'nvidia-smi.exe') : 'nvidia-smi');
  const { stdout } = await promisify(execFile)(exe, ['--query-gpu=index,uuid,name,driver_version,memory.total,compute_cap', '--format=csv,noheader,nounits'], { timeout: 20_000, windowsHide: true })
    .catch(() => { throw new Known('card', 'The graphics card did not answer.'); });
  const devices = stdout.trim().split(/\r?\n/).map((l) => l.split(',').map((f) => f.trim())).filter((f) => f.length === 6 && /^\d+$/.test(f[0]))
    .map(([index, uuid, name, driverVersion, memory, cap]) => ({ id: uuid, name, vendor: 'nvidia', ordinal: Number(index), architecture: 'sm_' + cap.replace('.', ''), driverVersion, unified: false, memoryBytes: Number(memory) * 2 ** 20 }));
  return { os: platform === 'win32' ? 'windows' : 'linux', arch: process.arch, ramBytes: totalmem(), devices, ...(platform === 'win32' ? {} : { glibcVersion: '2.35' }) };
}

const theirs = dataLayout(from), engines = join(own, 'engine');
const context = (root) => ({ root, platform, env: process.env, strataHardware: facts });
/** The models are read where the app keeps them. Whatever the engine writes goes into PC Remote's own folder. */
const layout = { ...theirs, provider: (p) => ({ ...theirs.provider(p), ...(p === 'atomic-engine' ? { cacheDir: join(own, 'cache') } : {}) }) };

const digest = async (path) => { const h = createHash('sha256'), f = await open(path, 'r'); try { for await (const b of f.createReadStream({ highWaterMark: 4 << 20 })) h.update(b); } finally { await f.close(); } return h.digest('hex'); };
async function filesOf(dir, at = dir) {
  const all = [];
  for (const e of await readdir(at, { withFileTypes: true })) if (e.isDirectory()) all.push(...await filesOf(dir, join(at, e.name))); else if (e.isFile()) all.push(relative(dir, join(at, e.name)));
  return all;
}

/** The app may be updated at any time, so its engine is copied once and used from the own folder. Then an update of the app never finds a file in use. */
async function engine(look) {
  const mine = atomicEngineDescriptor.active(await atomicEngineDescriptor.builds(context(engines)));
  const newest = atomicEngineDescriptor.active(await atomicEngineDescriptor.builds(context(theirs.provider('atomic-engine').backendsDir)));
  if (look && newest?.atomicVariant.maya_executable) return newest;
  if (!newest || !newest.atomicVariant.maya_executable || (mine && mine.tag === newest.tag && mine.backend_id === newest.backend_id)) {
    if (!mine) throw new Known('engine', 'The engine of Atomic Chat for DeepSeek was not found on the PC.');
    return mine;
  }
  say({ state: 'waking', step: 'engine' });
  const target = join(engines, newest.tag, newest.backend_id), half = target + '.half';
  await rm(half, { recursive: true, force: true });
  // Only what DeepSeek needs. The parts for other models stay out, that saves 1 GB.
  const needed = (await filesOf(newest.dir)).filter((f) => f !== newest.atomicVariant.executable && !f.startsWith('dflash2'));
  try {
    for (const f of needed) {
      const to = join(half, f);
      await mkdir(join(to, '..'), { recursive: true });
      await copyFile(join(newest.dir, f), to);
      if (await digest(to) !== await digest(join(newest.dir, f))) throw new Error('A file of the engine changed while it was copied.');
    }
    await rm(target, { recursive: true, force: true });
    await rename(half, target);
  } catch (e) {
    await rm(half, { recursive: true, force: true }).catch(() => {});
    if (mine) return mine;
    throw e?.code === 'ENOSPC' ? new Known('space', 'The disk is full, so the engine for DeepSeek could not be copied.') : e;
  }
  for (const tag of await readdir(engines)) if (tag !== newest.tag) await rm(join(engines, tag), { recursive: true, force: true }).catch(() => {});
  return atomicEngineDescriptor.active(await atomicEngineDescriptor.builds(context(engines)));
}

/** The list of models that this engine can run grows without a new engine. The app keeps the newest list. */
async function withNewerList(build) {
  try {
    const list = JSON.parse(await readFile(join(from, 'atomic-engine', 'atomic-engine-manifest.cache.json'), 'utf8')).manifest;
    const release = parseAtomicManifest({ schema_version: 1, releases: list.releases.filter((r) => r.tag === build.tag) }).releases[0];
    if (!isDeepStrictEqual(release, build.atomicRelease)) return build;
    const v = build.atomicVariant, fits = (g) => g.tag === build.tag && g.targets.includes(v.target);
    const more = (list.extra_quants ?? []).filter(fits).flatMap((g) => g.quants), layouts = (list.extra_weight_layouts ?? []).filter(fits);
    const quants = v.quants.map((q) => { const other = layouts.filter((l) => l.model_id === q.model_id).map((l) => l.weights); return other.length ? { ...q, alternativeWeights: other } : q; });
    return { ...build, atomicVariant: { ...v, quants: [...quants, ...more] } };
  } catch { return build; }
}

let build, awake, waking;
const wired = wireAtomicEngine({ layout, platform, env: process.env, facts, build: async () => build, settings: () => ({ timeout: 900 }), trustedHosts: [], log: (level, m) => { if (level !== 'info') console.error(m); },
  emit: (name) => { if (name === 'session:died') { awake = undefined; say({ state: 'asleep', why: 'The engine of DeepSeek ended by itself.' }); } } });

/** The model that the owner's Model Keeper made the main one, because it won the test against the one before. Null without that program. */
async function main() {
  const at = value('--main') ?? (process.env.LOCALAPPDATA && join(process.env.LOCALAPPDATA, 'Model Keeper', 'data', 'active-model.json'));
  try { const { model } = JSON.parse(await readFile(at, 'utf8')); return typeof model === 'string' ? model : null; } catch { return null; }
}
/** Which models could be woken: first the main one, whatever its name, then the newest. What the owner fetched last is what he wants to use. */
async function able(want) {
  const best = await main(), fits = (await wired.registry.list()).filter((e) => e.id === best || want.split('|').some((w) => e.id.includes(w.trim())));
  if (!fits.length) throw new Known('model', `No model with "${want}" in its name was found in Atomic Chat's folder.`);
  const complete = (await wired.check({})).models.map((m) => m.id);
  const all = [];
  for (const e of fits) if (complete.includes(e.id)) all.push([e.id, (await stat(join(e.dir, 'model.yml'))).mtimeMs]);
  if (!all.length) throw new Known('model', `The files of ${fits[0].id.split('/').at(-1)} are not complete, or this engine cannot run it.`);
  return all.sort((a, b) => (b[0] === best) - (a[0] === best) || b[1] - a[1]).map(([id]) => id);
}

async function wake(want) {
  build = await withNewerList(await engine());
  let last;
  for (const id of await able(want)) {
    say({ state: 'waking', step: 'model', model: id });
    try {
      const s = await wired.runtime.load(id);
      // The owner's own programs go first, also while DeepSeek thinks.
      try { setPriority(s.pid, constants.priority.PRIORITY_BELOW_NORMAL); } catch { /* Then it runs like any other program. */ }
      const size = (await fetch(`http://127.0.0.1:${s.port}/v1/models`, { headers: { authorization: `Bearer ${s.api_key}` } }).then((r) => r.json())).data[0].context_length;
      return { model: id, port: s.port, key: s.api_key, context: size };
    } catch (e) {
      if (e.code === 'LOAD_CANCELLED' || /cancel/i.test(e.message ?? '')) throw e;
      last = e;
    }
  }
  throw last;
}

async function sleep() {
  const loaded = wired.runtime.getLoadedModels(), pending = waking;
  awake = undefined;
  if (pending) wired.runtime.pending?.forEach?.((p) => p.abort.abort());
  await pending?.catch(() => {});
  for (const id of new Set([...loaded, ...wired.runtime.getLoadedModels()])) {
    const r = await wired.runtime.unload(id);
    if (!r.success) throw new Known('stuck', 'DeepSeek did not let go of the graphics card.');
  }
}

const plain = (e) => e instanceof Known ? { code: e.code, why: e.message }
  : { code: e?.code === 'OUT_OF_MEMORY' || /VRAM|out of memory/i.test(`${e?.message} ${e?.details ?? ''}`) ? 'memory' : 'load', why: /VRAM|out of memory/i.test(`${e?.message} ${e?.details ?? ''}`) ? 'The graphics card has too little free memory for DeepSeek just now.' : `DeepSeek could not be loaded: ${String(e?.message ?? e).slice(0, 200)}${e?.details ? ` ${String(e.details).slice(0, 200)}` : ''}` };

let turn = Promise.resolve();
const lines = createInterface({ input: process.stdin });
lines.on('line', (line) => {
  let ask;
  try { ask = JSON.parse(line); } catch { return; }
  if (Number.isInteger(ask.n)) order = ask.n;
  if (ask.do === 'look') {
    turn = turn.then(async () => {
      try { build = await withNewerList(await engine(true)); say({ look: { model: (await able(ask.want ?? 'DeepSeek'))[0] } }); }
      catch (e) { say({ look: plain(e) }); }
    });
  } else if (ask.do === 'sleep') {
    // Not behind a wake that is still on its way: that one is ended.
    turn = Promise.allSettled([turn, sleep().then(() => say({ state: 'asleep' }), (e) => say({ state: 'failed', ...plain(e) }))]);
  } else if (ask.do === 'wake' && !waking) {
    turn = turn.then(async () => {
      if (awake) return say({ state: 'awake', ...awake });
      say({ state: 'waking' });
      try { awake = await (waking = wake(ask.want ?? 'DeepSeek')); say({ state: 'awake', ...awake }); }
      catch (e) { say(/cancel/i.test(e?.message ?? '') || e?.code === 'LOAD_CANCELLED' ? { state: 'asleep' } : { state: 'failed', ...plain(e) }); }
      finally { waking = undefined; }
    });
  }
});
lines.on('close', async () => { await sleep().catch(() => {}); process.exit(0); });
say({ state: 'asleep' });
