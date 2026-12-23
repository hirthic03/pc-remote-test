// The small program that wakes DeepSeek, with the real engine code of Atomic Chat and a pretend engine that speaks the real words.
import { after, afterEach, test } from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { createInterface } from 'node:readline';
import { atomicHome, fakeSmi, target } from './atomic.mjs';

const stageDir = resolve(process.env.STAGE ?? 'tests/Stage/bin/Release/net10.0');
const root = mkdtempSync(join(tmpdir(), 'wake-')), smi = fakeSmi(join(root, 'smi'), stageDir);
const open = [];
after(async () => { for (const p of open) p.kill(); await new Promise((r) => setTimeout(r, 300)); rmSync(root, { recursive: true, force: true, maxRetries: 5 }); });
afterEach(async () => { for (const p of open.splice(0)) if (p.exitCode === null) { p.stdin.end(); await new Promise((r) => { p.once('exit', r); setTimeout(() => { p.kill(); r(); }, 5000); }); } });
let n = 0;
const alive = (pid) => { try { process.kill(pid, 0); return true; } catch { return false; } };

function stage(options = {}, script = {}) {
  const dir = join(root, `s${n++}`), home = join(dir, 'Atomic Chat', 'data'), own = join(dir, 'own'), orders = join(dir, 'maya.json');
  mkdirSync(dir);
  const made = options.none ? null : atomicHome(home, stageDir, options);
  const set = (s) => writeFileSync(orders, JSON.stringify(s));
  set({ rules: [{ if: 'total', say: 'The total is RM 5,340. ✓' }], ...script });
  const start = () => {
    const p = spawn(process.execPath, ['src/Think/dist/think.mjs', '--from', home, '--own', own, '--smi', smi, '--main', join(dir, 'main.json')], { env: { ...process.env, FAKE_MAYA: orders }, stdio: 'pipe' });
    open.push(p);
    const said = [], waits = []; let err = '';
    p.stderr.on('data', (b) => err += b);
    createInterface({ input: p.stdout }).on('line', (l) => { const o = JSON.parse(l); said.push(o); for (const w of [...waits]) if (w.of(o)) { waits.splice(waits.indexOf(w), 1); w.done(o); } });
    const until = (of, ms = 20_000) => new Promise((done, fail) => { const t = setTimeout(() => fail(new Error(`waited too long; it said ${JSON.stringify(said)} ${err}`)), ms); waits.push({ of: typeof of === 'string' ? (o) => o.state === of : of, done: (o) => { clearTimeout(t); done(o); } }); });
    return { p, said, until, tell: (o) => p.stdin.write(JSON.stringify(o) + '\n'), wake: (want = 'DeepSeek-V4.1-Flash') => { const u = until((o) => o.state === 'awake' || o.state === 'failed'); p.stdin.write(JSON.stringify({ do: 'wake', want }) + '\n'); return u; }, gone: new Promise((r) => p.once('exit', r)) };
  };
  return { dir, home, own, made, set, start, log: () => existsSync(orders + '.log') ? readFileSync(orders + '.log', 'utf8') : '' };
}
const ask = (a, content, o = {}) => fetch(`http://127.0.0.1:${a.port}/v1/chat/completions`, { method: 'POST', headers: { authorization: `Bearer ${a.key}`, 'content-type': 'application/json' }, body: JSON.stringify({ model: a.model, messages: [{ role: 'user', content }], max_tokens: 200, chat_template_kwargs: { enable_thinking: false }, ...o }), signal: o.signal });
const treeOf = (dir) => readdirSync(dir, { recursive: true, withFileTypes: true }).filter((e) => e.isFile()).map((e) => { const f = join(e.parentPath, e.name); return f + ':' + readFileSync(f).length; }).sort().join('\n');

test('wakes, answers, sleeps, and wakes again, without a trace in the folder of Atomic Chat', async () => {
  const s = stage(), before = treeOf(s.home), h = s.start();
  await h.until('asleep');
  const a = await h.wake();
  assert.equal(a.state, 'awake', JSON.stringify(a));
  assert.equal(a.model, 'AtomicChat/DeepSeek-V4.1-Flash-1214-Uncensored-GSQ-RCO-IQ2_XXS');
  assert.equal(a.context, 4096);
  assert.ok(h.said.some((o) => o.step === 'engine') && h.said.some((o) => o.step === 'model'));
  const r = await (await ask(a, 'What is the total?')).json();
  assert.equal(r.choices[0].message.content, 'The total is RM 5,340. ✓');
  assert.match(s.log(), /asked .*What is the total\?/);
  // Whoever has no key gets nothing.
  assert.equal((await ask({ ...a, key: 'wrong' }, 'What is the total?')).status, 401);
  const pid = Number(/start (\d+)/.exec(s.log())[1]);
  assert.ok(alive(pid));
  const down = h.until('asleep'); h.tell({ do: 'sleep' }); await down;
  assert.ok(!alive(pid), 'the engine has let go of the card');
  await assert.rejects(ask(a, 'What is the total?'));
  const again = await h.wake();
  assert.equal(again.state, 'awake');
  assert.equal(h.said.filter((o) => o.step === 'engine').length, 1, 'the engine is copied once');
  assert.equal(treeOf(s.home), before, 'nothing of Atomic Chat was changed');
  const copied = readdirSync(join(s.own, 'engine', 'atomic-v0.1.66-r10', target));
  assert.ok(!copied.some((f) => f.startsWith('strata-poly') || f === 'dflash2'), 'parts for other models stay out');
  h.p.stdin.end(); assert.equal(await h.gone, 0);
  assert.ok(!alive(Number(/start (\d+)[^]*start (\d+)/.exec(s.log())[2])), 'the engine ends with its keeper');
});

test('takes the newest complete DeepSeek, and the older one when the newest is still on its way', async () => {
  const two = ['DeepSeek-V4.1-Flash-1214-Uncensored-GSQ-RCO-IQ2_XXS', 'DeepSeek-V4.1-Flash-1214-Uncensored-GSQ-RCO-v2-Q2_K-Fast'];
  const whole = stage({ models: two }).start(); assert.match((await whole.wake()).model, /v2-Q2_K-Fast$/);
  const half = stage({ models: two, cut: [two[1]] }).start(); assert.match((await half.wake()).model, /RCO-IQ2_XXS$/);
  const pinned = stage({ models: two }).start(); assert.match((await pinned.wake('RCO-IQ2_XXS')).model, /RCO-IQ2_XXS$/);
});

test('the one that Model Keeper made the main one comes first, also with a name that nobody knew before', async () => {
  const [old, fast, next] = ['DeepSeek-V4.1-Flash-1214-Uncensored-GSQ-RCO-IQ2_XXS', 'DeepSeek-V4.1-Flash-1214-Uncensored-GSQ-RCO-v2-Q2_K-Fast', 'DeepSeek-V5-Flash-0110-Uncensored-GSQ-RCO-Q2_K-Fast'];
  const s = stage({ models: [old, fast, next] }), main = (t) => writeFileSync(join(s.dir, 'main.json'), t), woken = async () => { const h = s.start(); await h.until('asleep'); const a = await h.wake(); h.p.stdin.end(); await h.gone; return a.model?.split('/')[1]; };
  const newest = await woken();
  assert.notEqual(newest, next, 'without a word from it all is as before');
  for (const m of [old, fast, next]) { main(JSON.stringify({ model: 'AtomicChat/' + m })); assert.equal(await woken(), m); }
  for (const bad of ['{"model":', '{"model":7}', '[]', 'null', JSON.stringify({ model: 'AtomicChat/gone' })]) { main(bad); assert.equal(await woken(), newest); }
});

test('says in plain words why it cannot', async () => {
  for (const [options, script, code, words] of [
    [{ none: true }, {}, 'engine', /engine of Atomic Chat/], [{ models: ['Another-Model'] }, {}, 'model', /No model with/], [{ cut: ['DeepSeek-V4.1-Flash-1214-Uncensored-GSQ-RCO-IQ2_XXS'] }, {}, 'model', /not complete/],
    [{}, { fail: "not enough VRAM left for the hybrid experts' buffers and slots: 5200 MiB needed, 3100 MiB free" }, 'memory', /too little free memory/], [{}, { fail: 'something else' }, 'load', /something else/], [{}, { noCard: true }, 'card', /did not answer/]]) {
    const s = stage(options, script), h = s.start(), a = await h.wake();
    assert.equal(a.state, 'failed', JSON.stringify(a)); assert.equal(a.code, code, JSON.stringify(a)); assert.match(a.why, words);
    // Once the reason is gone it works, without a new start.
    if (options.none === undefined && options.models === undefined && options.cut === undefined) { s.set({ rules: [{ if: '.', say: 'Good.' }] }); assert.equal((await h.wake()).state, 'awake'); }
  }
});

test('can be sent to sleep while it is still waking, and while it answers', async () => {
  const s = stage({}, { slowStartMs: 60_000 }), h = s.start();
  await h.until('asleep');
  const loading = h.until((o) => o.step === 'model'); h.tell({ do: 'wake', want: 'DeepSeek' }); await loading;
  while (!s.log().includes('start')) await new Promise((r) => setTimeout(r, 50));
  const t = Date.now(), down = h.until('asleep'); h.tell({ do: 'sleep' }); await down;
  assert.ok(Date.now() - t < 5000, `it took ${Date.now() - t} ms`);
  assert.ok(!alive(Number(/start (\d+)/.exec(s.log())[1])));
  s.set({ tokenMs: 100, rules: [{ if: '.', say: 'x'.repeat(500) }] });
  const a = await h.wake(), running = ask(a, 'Go').then((r) => r.text()).catch((e) => e);
  while (!s.log().includes('asked')) await new Promise((r) => setTimeout(r, 50));
  const d2 = h.until('asleep'); h.tell({ do: 'sleep' }); await d2; await running;
  assert.equal((await h.wake()).state, 'awake');
});

test('a hung-up question stops the engine at once', async () => {
  const s = stage({}, { tokenMs: 50, rules: [{ if: '.', say: 'x'.repeat(1500) }] }), a = await s.start().wake();
  const c = new AbortController(), r = await ask(a, 'Go', { stream: true, max_tokens: 1500, signal: c.signal });
  await r.body.getReader().read(); c.abort();
  const t = Date.now(); while (!s.log().includes('stopped')) { assert.ok(Date.now() - t < 5000, 'it went on'); await new Promise((q) => setTimeout(q, 50)); }
});

test('an engine that dies is noticed, and the next wake works', async () => {
  const s = stage({}, { dieAfter: 2, rules: [{ if: '.', say: 'abcdef' }] }), h = s.start(), a = await h.wake();
  const noticed = h.until((o) => o.state === 'asleep' && /by itself/.test(o.why ?? ''), 40_000);
  const r = await ask(a, 'Go'); assert.notEqual(r.status, 200);
  s.set({ rules: [{ if: '.', say: 'Good.' }] });
  await noticed;
  const b = await h.wake(); assert.equal((await (await ask(b, 'Go')).json()).choices[0].message.content, 'Good.');
});

test('an update of the app brings the newer engine, and an app that is gone does no harm', async () => {
  const s = stage(), h = s.start(); await h.wake(); h.p.stdin.end(); await h.gone;
  atomicHome(s.home, stageDir, { tag: 'atomic-v0.1.67-r1' });
  const h2 = s.start(); await h2.wake();
  assert.deepEqual(readdirSync(join(s.own, 'engine')), ['atomic-v0.1.67-r1']);
  h2.p.stdin.end(); await h2.gone;
  rmSync(join(s.home, 'atomic-engine'), { recursive: true });
  assert.equal((await s.start().wake()).state, 'awake');
});

test('a copy that was cut off is made again', async () => {
  const s = stage(), half = join(s.own, 'engine', 'atomic-v0.1.66-r10', target + '.half');
  mkdirSync(half, { recursive: true }); writeFileSync(join(half, 'install.json'), 'half');
  assert.equal((await s.start().wake()).state, 'awake'); assert.ok(!existsSync(half));
});

