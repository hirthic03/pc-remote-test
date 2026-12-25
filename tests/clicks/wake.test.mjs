// DeepSeek is asleep, Atomic Chat is closed, and he only has his phone. The keeper, its program and the engine code are the real ones. Only the engine itself, which needs the graphics card, is a stand-in.
import { test, after } from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { closeBrowser, sleep, GOOD } from './stage.mjs';
import { on as make } from './on.mjs';
import { atomicHome, fakeSmi } from '../think/atomic.mjs';
const { on, shot, fits } = make(test);
after(closeBrowser);
const act = (tool, args = {}) => ({ tool, args });
const OFFERS = 'Offer Maju\nPrice: RM 171,200.00\nPayment: 50 percent before the work begins\nOffer Binaan Jaya\nPrice: RM 184,500.00\nPayment: 30 days after the work is done\n';
const HARD = 'Should I take the offer from Maju or from Binaan Jaya?';
const built = resolve(process.env.STAGE ?? 'tests/Stage/bin/Release/net10.0');
const until = async (what, look, ms = 40_000) => { for (const end = Date.now() + ms; Date.now() < end; await sleep(100)) if (await look()) return; throw new Error(`Never came: ${what}`); };
const thought = (s) => s.page.locator('.thread article.thought').last();
const busy = (s) => s.page.getByRole('complementary', { name: 'DeepSeek is at work' });
const alive = (pid) => { try { process.kill(pid, 0); return true; } catch { return false; } };

/** Atomic Chat is closed, its files are there. */
async function asleep(s, script = {}) {
  s.atomic.close(); s.atomic.closeAllConnections();
  s.maya = join(s.root, 'maya.json'); process.env.FAKE_MAYA = s.maya;
  // The engine may be reading the file at this very moment, and then Windows does not let anybody write.
  s.does = (o) => { for (let tries = 0; ; tries++) try { writeFileSync(s.maya, JSON.stringify({ rules: [{ if: '.', say: 'Take Binaan Jaya. It is paid 30 days after the work is done, and Maju wants 50 percent before.' }], ...o })); return; } catch (e) { if (tries > 50) throw e; Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, 40); } };
  s.does(script);
  s.engine = () => existsSync(s.maya + '.log') ? readFileSync(s.maya + '.log', 'utf8') : '';
  s.engines = () => [...s.engine().matchAll(/start (\d+)/g)].map((m) => Number(m[1])).filter(alive);
  atomicHome(join(s.root, 'atomic'), built);
  writeFileSync(join(s.root, 'think.json'), JSON.stringify({ program: process.execPath, arguments: [resolve('src/Think/dist/think.mjs'), '--from', join(s.root, 'atomic'), '--own', join(s.root, 'own'), '--smi', fakeSmi(join(s.root, 'smi'), built)] }));
  await s.down(); await s.up();
  mkdirSync(join(s.root, 'home/Documents'), { recursive: true }); writeFileSync(join(s.root, 'home/Documents/offers.txt'), OFFERS);
  for (const which of ['small', 'main']) s.ai([{ if: '.', say: 'Maju is cheaper: RM 171,200.00.' }], { boxes: [{ if: '.', say: '{"box":"files"}' }], acts: [{ if: 'Result of read_file', say: act('answer') }, { if: '.', say: act('read_file', { file: 'documents/offers.txt' }) }] }, which);
  s.freeCard();
}
const freeCard = (s) => { s.freeCard = (used = 900) => s.machine({ ...GOOD, gpu: `NVIDIA GeForce RTX 5060 Ti, 61, 3, ${used}, 8151, 20.5` }); };

on('a hard question wakes DeepSeek by itself, and it lets go of the card afterwards', async (s) => {
  freeCard(s); await asleep(s, { slowStartMs: 2500 }); await s.addPhone(); s.card('free');
  await s.see('Asleep, wakes up by itself for a hard question.'); await fits(s, 'asleep'); await shot(s, 'pc-asleep');
  assert.equal(s.engines().length, 0, 'looking wakes nothing');
  await s.tap('Chat'); await s.title('Chat');
  assert.match(await s.ask(HARD), /^Maju is cheaper/);
  await busy(s).waitFor({ timeout: 12_000 }); await s.see('is being woken up'); await fits(s, 'waking'); await shot(s, 'waking');
  await thought(s).waitFor({ timeout: 40_000 });
  assert.match(await thought(s).innerText(), /^Take Binaan Jaya/); assert.match(await thought(s).innerText(), /DeepSeek-V4\.1-Flash-1214, thought about it/);
  assert.match(s.engine(), /\[offers\.txt\]⏎Offer Maju/); assert.equal(s.engines().length, 1, 'it stays awake for the next one');
  // The next hard question finds it awake.
  await s.ask('And what are the risks of that offer?'); await until('the second thought', async () => await s.page.locator('.thread article.thought').count() === 2);
  assert.equal([...s.engine().matchAll(/start/g)].length, 1);
  s.ahead(16); await until('it goes to sleep', () => s.engines().length === 0);
});

on('he frees the card with one tap, and gets DeepSeek back with one tap', async (s) => {
  freeCard(s); await asleep(s, { tokenMs: 30, rules: [{ if: '.', say: 'Take it. '.repeat(3) + Array.from({ length: 200 }, (_, i) => `word${i}`).join(' ') }] }); await s.addPhone(); s.card('free');
  await s.tap('Chat'); await s.title('Chat'); await s.ask(HARD); await until('it answers', () => /asked/.test(s.engine()));
  await s.tap('PC'); await s.tap('Free the graphics card'); await until('the card is free', () => s.engines().length === 0, 15_000);
  await s.tap('Chat'); await s.see('(DeepSeek gave no answer: you freed the graphics card. The answer above stays.)');
  await s.ask(HARD); await sleep(2500); assert.equal(s.engines().length, 0, 'it leaves the card alone now'); 
  s.does({}); await s.tap('Think harder'); await thought(s).waitFor({ timeout: 40_000 });
});

on('another program on the card, the Night worker, or an engine that dies: it waits and tries again', async (s) => {
  freeCard(s); await asleep(s); await s.addPhone('chat'); s.card('free'); s.freeCard(6000);
  await s.ask(HARD); await s.see('Another program holds the graphics card.', 20_000); await fits(s, 'card taken'); await shot(s, 'card-taken'); assert.equal(s.engines().length, 0);
  s.does({ tokenMs: 40 }); s.freeCard(); await until('it answers', () => /asked/.test(s.engine()));
  s.card('busy'); await until('it gives way', () => s.engines().length === 0, 15_000); await s.see('The Night worker is using the graphics card.');
  s.does({ dieAfter: 5 }); s.card('free'); await until('it is woken again and dies', () => [...s.engine().matchAll(/start/g)].length === 2);
  s.does({}); await thought(s).waitFor({ timeout: 60_000 }); assert.match(await thought(s).innerText(), /^Take Binaan Jaya/);
}, { faults: /DeepSeek|engine/i });

on('stopped while it wakes up: nothing stays on the card', async (s) => {
  freeCard(s); await asleep(s, { slowStartMs: 60_000 }); await s.addPhone('chat'); s.card('free');
  await s.ask(HARD); await until('it starts', () => s.engines().length === 1); await s.tap('Stop DeepSeek');
  await until('it is gone', () => s.engines().length === 0, 15_000); await s.page.getByRole('button', { name: 'Think harder' }).waitFor({ timeout: 12_000 });
});

on('the helper on the PC ends in the middle: the engine ends with it, and nothing is lost', async (s) => {
  freeCard(s); await asleep(s, { tokenMs: 60 }); await s.addPhone('chat'); s.card('free');
  await s.ask(HARD); await until('it answers', () => /asked/.test(s.engine()));
  await s.down(); await until('no engine is left behind', () => s.engines().length === 0, 15_000); await s.up();
  await s.page.reload(); await s.title('PC Remote'); await s.tap('Unlock'); await s.title('Chat');
  await s.see('The program on the PC ended while DeepSeek was thinking.'); s.does({}); await s.tap('Think harder'); await thought(s).waitFor({ timeout: 40_000 });
});

on('when the worker is gone for good, nothing is left of it and nothing waits for it', async (s) => {
  freeCard(s); await asleep(s); await s.addPhone(); s.card('free'); await s.page.getByRole('heading', { name: 'Night worker' }).waitFor();
  clearInterval(s.telling); s.worker({ beatAt: null, note: null, job: null, done: null, total: null, problem: 'No heartbeat file was found.' });
  await until('its card is gone', async () => await s.page.getByRole('heading', { name: 'Night worker' }).count() === 0, 15_000); await shot(s, 'pc-no-worker');
  // Even when the note grows old, because the helper is not there: no worker stays no worker.
  s.worker({ beatAt: null, note: null, problem: 'No heartbeat file was found.' }, 4000);
  await s.tap('Chat'); await s.title('Chat'); await s.ask(HARD); await thought(s).waitFor({ timeout: 40_000 });
});
