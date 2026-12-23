// Our gateway against the real core of Atomic Chat (npm: @atomic-chat/core), which has to be listening on port 1337 with a model called DeepSeek-V4.1-Flash. Usage: node atomic.mjs <log of the stand-in model> <command that unloads> <command that ends the core>
import assert from 'node:assert/strict';
import { execSync } from 'node:child_process';
import { readFileSync, writeFileSync, mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { Stage, closeBrowser, sleep } from '../clicks/stage.mjs';
const [, , log, end] = process.argv, said = () => readFileSync(log, 'utf8');
const s = await Stage.start();
try {
  const config = join(s.root, 'private/config.json'); await s.down();
  writeFileSync(config, JSON.stringify({ ...JSON.parse(readFileSync(config, 'utf8')), thinkerPort: 1337 })); await s.up();
  await s.addPhone('chat'); s.card('free');
  const put = (text) => { mkdirSync(join(s.root, 'home/Documents'), { recursive: true }); writeFileSync(join(s.root, 'home/Documents/offers.txt'), text); };
  put('Offer Maju\nPrice: RM 171,200.00\nOffer Binaan Jaya\nPrice: RM 184,500.00\n');
  const act = (tool, args = {}) => ({ tool, args });
  s.ai([{ if: '.', say: 'Maju is cheaper: RM 171,200.00.' }], { boxes: [{ if: '.', say: '{"box":"files"}' }], acts: [{ if: 'Result of read_file', say: act('answer') }, { if: '.', say: act('read_file', { file: 'documents/offers.txt' }) }] });
  const thought = s.page.locator('.thread article.thought').last();
  await s.ask('Should I take the offer from Maju or from Binaan Jaya?'); await thought.waitFor({ timeout: 30_000 });
  const t = await thought.innerText(); console.log(t.replaceAll('\n', ' | ')); assert.match(t, /^Take Binaan Jaya, RM 184,500\.00\./); assert.match(t, /From: offers\.txt/); assert.match(t, /DeepSeek-V4\.1-Flash-1214/);
  // It went through unchanged: no tools, not shortened, thinking switched on.
  const ask = said().split('\n').filter((l) => l.startsWith('POST /v1/chat')); assert.equal(ask.length, 1); assert.match(ask[0], /"enable_thinking":true/); assert.doesNotMatch(ask[0], /"tools"/); assert.match(ask[0], /RM 184,500\.00/);
  // Stopping reaches the model itself.
  put('SLOW\nOffer Maju\nPrice: RM 171,200.00\n'); await s.tap('New'); await s.ask('Should I take the offer?'); await s.see('thinks,'); await s.tap('Stop DeepSeek');
  for (let i = 0; i < 100 && !/CLOSED finished=false/.test(said()); i++) await sleep(100); assert.match(said(), /CLOSED finished=false/); console.log('stopping reached the model');
  execSync(end, { stdio: 'ignore' }); await s.page.getByRole('button', { name: 'Think harder' }).waitFor({ timeout: 12_000 }); await s.tap('Think harder');
  await s.page.getByRole('alert').getByText(/not open|not loaded/).waitFor(); console.log(await s.page.getByRole('alert').innerText());
  assert.deepEqual(s.faults, []); console.log('all right');
} catch (e) { console.log(e.message, s.said.slice(-1500)); process.exitCode = 1; }
finally { await s.stop(); await closeBrowser(); }
