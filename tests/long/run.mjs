// A long life in short: chats, files and sleeping phones for days on a clock that runs fast, while parts are ended without a warning,
// the network goes away, the disk is full and the model hangs. After every blow PC Remote has to be back by itself, and no file may be half done.
// usage: node tests/long/run.mjs <minutes> [seed] [folder on a small disk]
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync, writeFileSync, readdirSync, rmSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { Stage, closeBrowser, sleep } from '../clicks/stage.mjs';

const minutes = Number(process.argv[2] ?? 10), under = process.argv[4];
let seed = Number(process.argv[3] ?? 1);
const chance = (n) => { seed = (seed * 1103515245 + 12345) % 2147483648; return Math.floor(seed / 65536) % n; };
const act = (tool, args = {}) => ({ tool, args });
const s = await Stage.start({ parts: true, under });
const began = Date.now(), until = began + minutes * 60_000, docs = join(s.root, 'home/Documents');
const fates = {}, told = {}, kept = new Map(); let mails = 0, calls = 0, pieces = 0; let ahead = 0, steps = 0, n = 0, shots = 0; const blows = {}, slow = [], sizes = [], files = new Map();
const say = (...a) => console.log(`${((Date.now() - began) / 60_000).toFixed(1)} min`, ...a);
// In letters: a number that he did not say and that stands nowhere is stopped, and that is right.
const inLetters = (k) => [...String(k)].map((d) => 'abcdefghij'[d]).join(''), body = (k) => `This is file ${inLetters(k)}.\n${`line of file ${inLetters(k)}\n`.repeat(300)}`;

const script = (more = {}) => s.ai([{ if: 'ping (\\d+)', say: 'pong and a few more words, so that it takes a moment to write them all down' }, { if: '.', say: 'It is finished.' }], {
  boxes: [{ if: 'ping', say: '{"box":"talk"}' }, { if: 'look', say: '{"box":"files"}' }, { if: '.', say: '{"box":"change"}' }],
  acts: [{ if: 'Write the subject and the text in', say: { need: '', subject: `Load ${inLetters(mails)}`, text: 'The load is ready.' } }, { if: 'Done:|said no|Not done|entries|nothing|empty|files', say: act('answer') }, { if: 'look', say: act('list_folder', { folder: 'documents' }) }, ...Array.from({ length: 1 }, () => ({ if: 'make', say: act('write_file', { file: `documents/f${n}.txt`, text: body(n) }) }))], ...more });

/** Brings the page back to the chat, whatever it shows. */
async function ready() {
  for (let i = 0; i < 260; i++) {
    const p = s.page;
    if (await p.getByRole('button', { name: 'Send' }).count() && await p.getByRole('heading', { level: 1, name: 'Chat' }).count()) return;
    if (await p.getByRole('button', { name: 'Unlock' }).count()) await s.tap('Unlock').catch(() => {});
    else if (i % 5 === 4) await p.reload({ timeout: 10_000 }).catch(() => {});
    await sleep(500);
  }
  await s.page.screenshot({ path: `/tmp/long-stuck.png` }); throw new Error(`The page did not come back: ${await s.page.locator('body').innerText()}`);
}
/** Asks until the answer is right. Returns how long that took. */
async function ping(limit = Number(process.env.LIMIT ?? 200_000)) {
  const t = Date.now();
  for (let tries = 1; ; tries++) {
    try {
      await ready(); const k = ++steps;
      const p = s.page; await p.getByLabel('Message').fill(`ping ${k}`); await p.getByRole('button', { name: 'Send', exact: true }).tap({ timeout: 5000 });
      await p.locator('.thread article').filter({ hasText: new RegExp(`^\\s*ping ${k}\\s*$`) }).waitFor({ timeout: 15_000 });
      await p.getByRole('button', { name: 'Send', exact: true }).waitFor({ timeout: 130_000 });
      const all = (await p.locator('.thread article:not(.thought)').allInnerTexts()).filter((x) => !x.includes('DeepSeek')), last = all.at(-1) ?? '';
      if (all.at(-2)?.trim() === `ping ${k}` && last.includes('pong') && last.includes('all down')) { if (tries > 1 || Date.now() - t > 5000) slow.push(Math.round((Date.now() - t) / 1000)); return; }
    } catch (e) { if (/did not come back/.test(e.message)) throw e; }
    if (process.env.TALK && Date.now() - t > 40_000) say(`   still nothing after ${Math.round((Date.now() - t) / 1000)} s:`, JSON.stringify((await s.page.locator('body').innerText().catch(() => 'no page')).slice(-250)));
    if (Date.now() - t > limit) { await s.page.screenshot({ path: '/tmp/long-stuck.png' }); throw new Error(`last three: ${JSON.stringify((await s.page.locator('.thread article').allInnerTexts()).slice(-3))} No answer for ${limit / 1000} s. The page says: ${(await s.page.locator('body').innerText()).slice(-1500)}\nThe parts say: ${s.said.slice(-3000)}`); }
    await sleep(1000);
  }
}
/** What the big model does behind the chat. It must come to an end after every blow: with an answer, or with a line that says why not. */
const thoughts = { asked: 0, answered: 0, told: 0 };
// The chat shows its last 400 lines, so an old answer leaves at the top while a new one comes below. Only what stands below this very question counts.
const ends = (k) => s.page.locator('.thread article').allInnerTexts().then((all) => { const at = all.findLastIndex((x) => x.trim() === `ping: should I take offer ${k}?`); return at >= 0 && all.slice(at).some((x) => /DeepSeek/.test(x)); });
async function think(blow, called = '') {
  await ready(); const p = s.page, had = s.deep.asked.length;
  // The clock runs fast here, so the word about the worker is made fresh first.
  s.card('free'); await sleep(100);
  const k = ++steps; await p.getByLabel('Message').fill(`ping: should I take offer ${k}?`); await p.getByRole('button', { name: 'Send', exact: true }).tap();
  for (let i = 0; i < 300 && s.deep.asked.length === had; i++) await sleep(100);
  if (s.deep.asked.length === had) throw new Error(`The big model was never asked: ${(await p.locator('body').innerText()).slice(-500)}`);
  thoughts.asked++; await sleep(chance(2500)); if (blow) await blow();
  for (let i = 0; i < 240; i++) { await ready(); if (await ends(k) && !(await p.getByRole('complementary').count())) break; if (i === 239) throw new Error(`The thought never ended after "${called}", ${JSON.stringify(readFileSync(join(s.root, 'private/log/log.jsonl'), 'utf8').trim().split('\n').filter((l) => /think|start|end/i.test(l)).slice(-8))}, noted ${existsSync(join(s.root, 'private/think.json')) ? readFileSync(join(s.root, 'private/think.json'), 'utf8') : 'nothing'}: ${(await p.locator('body').innerText()).slice(-700)}`); await sleep(500); }
  if (/thought about it for/.test((await p.locator('.thread article').allInnerTexts()).filter((x) => /DeepSeek/.test(x)).at(-1))) thoughts.answered++; else thoughts.told++;
}
/** A file is either whole or not there. */
function check() {
  for (const f of readdirSync(docs)) { const k = Number(/^f(\d+)\.txt$/.exec(f)?.[1]); assert.ok(k, `a strange file: ${f}`); assert.equal(readFileSync(join(docs, f), 'utf8').replaceAll('\r', ''), body(k), `${f} is not whole`); files.set(k, true); }
  for (const k of files.keys()) if (!existsSync(join(docs, `f${k}.txt`))) { assert.ok(files.get(k) === 'gone', `f${k}.txt is lost`); files.delete(k); }
}
async function make(blow) {
  await ready(); n++; script(); const k = n, p = s.page;
  await p.getByLabel('Message').fill('make a file'); await p.getByRole('button', { name: 'Send', exact: true }).tap(); steps++;
  // What he asks for in so many words and can take back goes without a card since 1.3.0. The blow then falls anywhere between his message and the answer.
  if (blow) { await sleep(chance(2600)); if (await p.getByRole('alertdialog').count()) await s.tap('Yes, do it').catch(() => {}); blow(); fates.k = k; return; }
  await Promise.race([p.getByRole('alertdialog').waitFor({ timeout: 40_000 }).then(async () => { await sleep(550); await s.tap('Yes, do it'); }), p.getByText(`Writing documents/f${k}.txt: done`).waitFor({ timeout: 40_000 })]).catch(async (e) => { throw new Error(`Neither a card nor the file: ${(await p.locator('body').innerText()).slice(-700)}`, { cause: e }); });
  await p.getByRole('button', { name: 'Send', exact: true }).waitFor({ timeout: 30_000 }); assert.ok(existsSync(join(docs, `f${k}.txt`)), `f${k}.txt was not made: ${await p.locator('.thread').innerText()}`); files.set(k, true);
  if (chance(2)) { await p.getByRole('button', { name: 'Undo' }).last().tap(); await p.getByText('(Undone)').last().waitFor({ timeout: 15_000 }); for (let i = 0; i < 20 && existsSync(join(docs, `f${k}.txt`)); i++) await sleep(100); assert.ok(!existsSync(join(docs, `f${k}.txt`)), 'undo left it there'); files.delete(k); }
}
/** His own words go in, and the newest answer comes back. */
async function order(text, looks, limit = 60_000) {
  await ready(); const p = s.page; steps++; await p.getByLabel('Message', { exact: true }).fill(text); await p.getByRole('button', { name: 'Send', exact: true }).tap();
  await p.locator('.thread article').filter({ hasText: text }).last().waitFor({ timeout: 15_000 });
  for (const t = Date.now(); Date.now() - t < limit; await sleep(150)) { const all = await p.locator('.thread article').allInnerTexts(), at = all.findLastIndex((x) => x.trim() === text), after = all.slice(at + 1).join('\n'); if (at >= 0 && looks.test(after)) return after; }
  throw new Error(`No fitting answer to "${text}": ${(await p.locator('.thread').innerText()).slice(-400)}`);
}
/** Set by words, for some time in the next hours. From now on it has to be there once, and to be due when its time has come. */
async function remind() {
  if (kept.size >= 120) { await order('Delete all my reminders', /are deleted|is deleted|Deleted/); kept.clear(); assert.equal(book().length, 0, 'reminders are left'); }
  const inside = 3 + chance(700), what = `Check the pump ${inLetters(++calls)}`; await order(`Remind me in ${inside} minutes to check the pump ${inLetters(calls)}`, /I will remind you on/); kept.set(what, Date.now() / 60_000 + ahead + inside);
}
const book = () => { for (let i = 0; ; i++) try { return JSON.parse(readFileSync(join(s.root, 'private/reminders.json'), 'utf8')); } catch (e) { if (e.code === 'ENOENT' && kept.size === 0) return []; if (i > 40) throw e; execFileSync('sleep', ['0.1']); } };
async function rung() {
  for (const t = Date.now(); ; await sleep(1000)) {
    const all = book(), now = Date.now() / 60_000 + ahead, wrong = [];
    for (const [what, due] of kept) { const mine = all.filter((x) => x.text === what); if (mine.length !== 1) wrong.push(`"${what}" is there ${mine.length} times`); else if (now > due + 2 && mine[0].state !== 'due') wrong.push(`"${what}" was due ${Math.round(now - due)} minutes ago and is ${mine[0].state}`); else if (now < due - 2 && mine[0].state === 'due') wrong.push(`"${what}" came too early`); }
    if (wrong.length === 0) return; if (Date.now() - t > 60_000) throw new Error(wrong.slice(0, 4).join('; '));
  }
}
/** A mail goes out once when he says yes, never when he says no, and never twice, whatever happens in between. */
const outs = { sent: 0, no: 0, unknown: 0 };
async function mail(blow) {
  await ready(); mails++; script(); const k = inLetters(mails), p = s.page, gone = () => s.mails.filter((m) => new RegExp(`^Subject: Load ${k}\\r?$`, 'm').test(m)).length;
  await p.getByLabel('Message', { exact: true }).fill(`Email azlan@perdana.my that load ${k} is ready`); await p.getByRole('button', { name: 'Send', exact: true }).tap(); steps++;
  const card = p.getByRole('alertdialog', { name: 'Email draft' }); await card.waitFor({ timeout: 60_000 }); assert.equal(gone(), 0, 'it went out before he said yes'); await sleep(300);
  if (blow) { await card.getByRole('button', { name: 'Send', exact: true }).tap(); await sleep(chance(400)); await blow(); await ping(); assert.ok(gone() <= 1, `load ${k} went out ${gone()} times`); outs[gone() ? 'sent' : 'unknown']++; return; }
  const yes = chance(3) > 0; await card.getByRole('button', { name: yes ? 'Send' : 'Do not send', exact: true }).tap(); await card.waitFor({ state: 'detached', timeout: 30_000 }); await p.getByRole('button', { name: 'Send', exact: true }).waitFor({ timeout: 30_000 }); await sleep(200);
  assert.equal(gone(), yes ? 1 : 0, `load ${k}: he said ${yes ? 'yes' : 'no'}`); outs[yes ? 'sent' : 'no']++;
}
/** A piece of speech, over the same way as from the microphone. */
async function hear(limit = 120_000) {
  for (const t = Date.now(); ; await sleep(1000)) {
    await ready(); const said = await s.page.evaluate(async () => { try { const r = await fetch('/api/ears/en', { method: 'POST', headers: { 'Content-Type': 'application/octet-stream' }, body: Int16Array.from({ length: 24000 }, (_, i) => 6000 * Math.sin(i / 14) * (1 + Math.sin(i / 700))).buffer }); return r.ok ? (await r.json()).text : `${r.status}`; } catch (e) { return String(e); } });
    if (said === 'Hello PC.') { pieces++; return; } if (Date.now() - t > limit) throw new Error(`The PC does not hear any more: ${said}`);
  }
}
const model = () => { try { return execFileSync('pgrep', ['-f', `PcRemote.Stage -m ${s.root}`], { encoding: 'utf8' }).trim().split('\n').filter(Boolean).map(Number); } catch { return []; } };
const signal = (sig) => { for (const id of model()) try { process.kill(id, sig); } catch { /* gone */ } };
const BLOWS = {
  'gateway ended': () => s.kill('gateway'), 'AI service ended': () => s.kill('brain'), 'helper ended': () => s.kill('hands'), 'admin helper ended': () => s.kill('admin'),
  'model server died': () => signal('SIGKILL'), 'everything ended at once (power cut)': () => { for (const x of ['gateway', 'brain', 'hands', 'admin']) s.kill(x); },
  'network gone': async () => { s.setOffline(true); await sleep(2000 + chance(6000)); s.setOffline(false); },
  'model hangs': async () => { signal('SIGSTOP'); await sleep(500); },
  'Atomic Chat closed': async () => { s.atomic.closeAllConnections(); await sleep(200); },
  'speech engine died': () => { try { execFileSync('pkill', ['-9', '-f', '--', `--ears ${s.root}`]); } catch { /* It was not awake. */ } },
  'phone slept for hours': async () => { ahead += 180 + chance(600); s.ahead(ahead); },
};
if (under) BLOWS['disk full'] = async () => {
  const fill = join(under, 'filler');
  for (const piece of [1 << 20, 4096]) try { for (let i = 0; i < 4000; i++) writeFileSync(fill, Buffer.alloc(piece), { flag: 'a' }); } catch { /* This size does not fit any more. */ }
  // With a full disk nothing has to work, but it has to say so and stay on its feet.
  await s.page.getByLabel('Message').fill('ping 0').catch(() => {}); await s.tap('Send').catch(() => {}); await sleep(4000); const seen = await s.page.locator('.thread, .bad').allInnerTexts().catch(() => []);
  if (shots++ < 3) say('   the page with a full disk:', JSON.stringify(seen.join(' | ').slice(-160)));
  rmSync(fill);
};
if (process.env.ONLY) for (const n of Object.keys(BLOWS)) if (!n.includes(process.env.ONLY)) delete BLOWS[n];
function weigh() {
  const of = {}; for (const [name, p] of Object.entries(s.parts)) try { of[name] = Math.round(Number(/VmRSS:\s+(\d+)/.exec(readFileSync(`/proc/${p.pid}/status`, 'utf8'))[1]) / 1024); of[`${name} files`] = readdirSync(`/proc/${p.pid}/fd`).length; } catch { of[name] = null; }
  of.models = model().length; of.chats = Math.round(statSync(join(s.root, 'private/chats.db')).size / 1024); sizes.push(of); return of;
}

let bad;
try {
  s.loadDeep([{ if: '.', thought: 'one two three four five six seven eight nine ten', say: 'Take it, but read it first.', delayMs: 250 }]); s.card('free');
  script(); await s.addPhone('pc');
  const post = s.page.locator('section', { has: s.page.getByRole('heading', { name: 'Email', exact: true }) }); await post.getByRole('button', { name: /Connect/ }).tap(); await post.getByLabel('Your email address').fill('me@gmail.com'); await post.getByLabel('Your name, as others see it').fill('Omar'); await post.getByLabel(/password/i).fill('abcd efgh ijkl mnop'); await post.getByRole('button', { name: 'Connect', exact: true }).tap(); await post.getByText('me@gmail.com').waitFor(); await s.tap('Chat'); await s.title('Chat');
  await ping(); say('running, first weight', JSON.stringify(weigh()));
  let round = 0, quiet = Number(process.env.QUIET ?? 6);
  while (Date.now() < until) {
    round++;
    for (let i = 0; i < quiet; i++) { const next = chance(8); if (next < 3) await ping(); else if (next === 3) await remind(); else if (next === 4) await mail(); else if (next === 5) await hear(); else { await ready(); await make(); } ahead += 1 + chance(4); s.ahead(ahead); }
    check(); await rung();
    // The stand-in for the model writes down every question. After 1,500 of them these notes alone had filled the small disk, and PC Remote said so and did nothing more, as it should.
    for (const note of ['small.json.asked', 'small.json.shaped', 'ears.json.heard']) if (existsSync(join(s.root, `brain/${note}`))) writeFileSync(join(s.root, `brain/${note}`), '');
    const name = Object.keys(BLOWS)[chance(Object.keys(BLOWS).length)]; blows[name] = (blows[name] ?? 0) + 1;
    const t = Date.now(); if (process.env.TALK) say(name);
    // Half of the blows fall while a file is being written, or while an answer is being written.
    await ready(); const how = process.env.HOW ? Number(process.env.HOW) : chance(5);
    if (how === 0) await make(() => { void BLOWS[name](); });
    else if (how === 1) { await s.page.getByLabel('Message').fill('ping 1'); await s.tap('Send'); await sleep(chance(300)); await BLOWS[name](); }
    else if (how === 2 && name !== 'disk full') await think(BLOWS[name], name);
    else if (how === 4 && name !== 'disk full' && name !== 'phone slept for hours') await mail(BLOWS[name]);
    else await BLOWS[name]();
    await ping(); check(); await rung(); if (chance(3) === 0) await hear();
    if (how === 0) {
      const line = (await s.page.locator('.step p').allInnerTexts()).findLast((x) => x.includes(`f${fates.k}.txt`)) ?? 'no line', there = existsSync(join(docs, `f${fates.k}.txt`));
      const kind = /put back as it was/.test(line) ? 'put back' : /: done/.test(line) ? 'done' : /not known/.test(line) ? 'not known' : line; told[kind] = (told[kind] ?? 0) + 1;
      assert.ok(kind !== 'put back' || !there, `it says "${line}", but the file is there`); assert.ok(kind !== 'done' || there, `it says "${line}", but the file is not there`);
    }
    if (Date.now() - t > 20_000) say(`${name}: back after ${Math.round((Date.now() - t) / 1000)} s`);
    if (round % 20 === 0) say(`round ${round}, ${steps} steps, ${(ahead / 60).toFixed(0)} h on the clock,`, JSON.stringify(weigh()));
    if (round % 40 === 0) { await s.page.getByRole('button', { name: 'New' }).tap(); }
  }
  const verdict = s.atPc('check'); say('CHECK', verdict.replaceAll('\n', ' / ')); assert.doesNotMatch(verdict, /does not hold/);
  assert.ok(model().length <= 1, `${model().length} model servers are left`); assert.deepEqual(s.faults.filter((f) => !/Failed to fetch|NetworkError|Load failed/.test(f)), []);
} catch (e) { bad = e; }
slow.sort((a, b) => a - b);
say(`${bad ? 'FAILED' : 'PASSED'}: ${steps} steps, ${(ahead / 60).toFixed(0)} h on the clock, ${Object.values(blows).reduce((a, b) => a + b, 0)} blows`, JSON.stringify(blows));
say('what the chat said about changes that were hit', JSON.stringify(told), 'the big model', JSON.stringify(thoughts), 'mails', JSON.stringify(outs), `${calls} reminders, ${pieces} pieces of speech`); say('last weight', JSON.stringify(sizes.at(-1)), 'slowest returns in seconds', slow.slice(-8).join(' '));
if (bad) { console.log(bad.stack); console.log(s.said.slice(-2500)); }
await s.stop().catch(() => {}); await closeBrowser(); process.exit(bad ? 1 : 0);
