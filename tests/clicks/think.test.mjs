// The big model that thinks behind the chat, and what happens when an AI is slow, wrong, stuck, gone or never there. The gateway, its helper and the files are real. The two AIs are stand-ins.
import { test, after } from 'node:test';
import assert from 'node:assert/strict';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { closeBrowser, sleep, DEEPSEEK } from './stage.mjs';
import { on as make } from './on.mjs';
const { on, shot, fits } = make(test);
after(closeBrowser);
const act = (tool, args = {}) => ({ tool, args });
const FILES = [{ if: '.', say: '{"box":"files"}' }];
const OFFERS = 'Offer Maju\nPrice: RM 171,200.00\nPayment: 50 percent before the work begins\nOffer Binaan Jaya\nPrice: RM 184,500.00\nPayment: 30 days after the work is done\n';
const put = (s, name, text) => { mkdirSync(join(s.root, 'home/Documents'), { recursive: true }); writeFileSync(join(s.root, 'home/Documents', name), text); };
const reads = (file = 'offers.txt') => [{ if: 'Result of read_file', say: act('answer') }, { if: '.', say: act('read_file', { file: `documents/${file}` }) }];
const quick = (s, say = 'Maju is cheaper: RM 171,200.00.') => s.ai([{ if: '.', say }], { boxes: FILES, acts: reads() });
const thought = (s) => s.page.locator('.thread article.thought').last();
const HARD = 'Should I take the offer from Maju or from Binaan Jaya?';
const until = async (what, look, ms = 25_000) => { for (const end = Date.now() + ms; Date.now() < end; await sleep(100)) if (await look()) return; throw new Error(`Never came: ${what}`); };

on('a hard question gets its quick answer at once, and the big model goes on by itself', async (s) => {
  await s.addPhone('chat'); put(s, 'offers.txt', OFFERS); s.card('free'); quick(s);
  let wait = true;
  s.loadDeep([{ if: '.', thought: 'Maju wants half of the money first. That is a risk.', say: 'Take Binaan Jaya, although it costs more. It is paid 30 days after the work is done, and Maju wants 50 percent before.', hold: () => wait }]);
  assert.match(await s.ask(HARD), /^Maju is cheaper: RM 171,200\.00\./);
  await s.page.getByRole('complementary', { name: 'DeepSeek is at work' }).waitFor({ timeout: 12_000 }); await s.see('DeepSeek-V4.1-Flash-1214');
  await fits(s, 'thinking'); await shot(s, 'thinking');
  // Everything else goes on meanwhile, also in the same chat.
  s.ai([{ if: '.', say: 'It is Wednesday.' }]);
  assert.match(await s.ask('Which day is it?'), /^It is Wednesday/);
  wait = false;
  await thought(s).waitFor({ timeout: 25_000 });
  const text = await thought(s).innerText();
  assert.match(text, /Take Binaan Jaya, although it costs more/); assert.match(text, /About “Should I take the offer/); assert.match(text, /DeepSeek-V4\.1-Flash-1214, thought about it for 1 min/);
  assert.equal(await s.page.locator('.doubt').count(), 0);
  await thought(s).locator('summary').tap(); assert.match(await thought(s).innerText(), /Payment: 50 percent before the work begins/);
  await fits(s, 'thought'); await shot(s, 'thought');
  await s.page.reload(); await thought(s).waitFor({ timeout: 12_000 }); assert.equal(await s.page.getByText('Maju is cheaper').count(), 1);
  // What it was given: the lines and the question, no tools, and nothing else of the PC.
  const [ask] = s.deep.asked; assert.equal(s.deep.asked.length, 1);
  assert.equal(ask.tools, undefined); assert.equal(ask.headers['x-atomic-compaction'], 'off'); assert.equal(ask.model, DEEPSEEK.id);
  assert.match(ask.messages[1].content, /\[offers\.txt\]\nOffer Maju\nPrice: RM 171,200\.00/); assert.match(ask.messages[1].content, /His question: Should I take/);
});

on('an easy question leaves the big model alone, one tap brings it, and one tap stops it', async (s) => {
  await s.addPhone('chat'); put(s, 'offers.txt', OFFERS); s.card('free'); quick(s);
  let wait = true;
  s.loadDeep([{ if: '.', thought: 'Let me see.', say: 'Maju asks RM 171,200.00.', hold: () => wait }]);
  await s.ask('What is the price of Maju?'); await sleep(2500);
  assert.equal(s.deep.asked.length, 0);
  await s.tap('Think harder'); await s.page.getByRole('complementary', { name: 'DeepSeek is at work' }).waitFor();
  await until('the question', () => s.deep.asked.length === 1);
  await s.tap('Stop DeepSeek'); await s.page.getByRole('button', { name: 'Think harder' }).waitFor({ timeout: 12_000 });
  await until('the line is cut', () => s.deep.cut === 1);
  assert.equal(await s.page.locator('.thread article').count(), 2);
  wait = false; await s.tap('Think harder'); await thought(s).waitFor({ timeout: 25_000 });
  assert.match(await thought(s).innerText(), /^Maju asks RM 171,200\.00\./); assert.equal(await s.page.getByRole('button', { name: 'Think harder' }).count(), 0);
});

on('a model on the internet, or another one, is never used', async (s) => {
  await s.addPhone('chat'); put(s, 'offers.txt', OFFERS); s.card('free'); quick(s);
  await s.ask(HARD); await s.see('This is a question to think about. The part that wakes DeepSeek is not installed.');
  for (const m of [{ ...DEEPSEEK, owned_by: 'remote' }, { ...DEEPSEEK, id: 'mradermacher/DeepSeek-V4_1-Flash-1017-Distill-Qwen-9B', owned_by: 'llama.cpp-upstream' }]) {
    s.loadDeep([{ if: '.', say: 'no' }], [m]);
    await s.tap('Think harder'); await s.page.getByRole('alert').getByText('is not installed').waitFor();
  }
  assert.equal(s.deep.asked.length, 0);
  // By name: then he hears at once why it does not come.
  await s.ask('Ask DeepSeek about the price of Maju'); await s.see('DeepSeek did not start:');
});

on('the Night worker goes first: the big model waits for it, and gives way when it comes back', async (s) => {
  await s.addPhone('chat'); put(s, 'offers.txt', OFFERS); s.card('busy'); quick(s);
  let wait = true;
  s.loadDeep([{ if: '.', thought: 'Hm.', say: 'Take Binaan Jaya.', hold: () => wait }]);
  await s.ask(HARD); await sleep(3000); assert.equal(s.deep.asked.length, 0);
  assert.equal(await s.page.getByRole('complementary').count(), 0);
  await s.tap('Think harder'); await s.see('The Night worker is using the graphics card.'); await shot(s, 'think-waits'); assert.equal(s.deep.asked.length, 0);
  s.card('free'); await until('it begins', () => s.deep.asked.length === 1);
  s.card('busy'); await until('it gives way', () => s.deep.cut === 1); await s.see('The Night worker is using the graphics card.');
  wait = false; s.card('free'); await thought(s).waitFor({ timeout: 25_000 });
  assert.match(await thought(s).innerText(), /^Take Binaan Jaya/); assert.equal(s.deep.asked.length, 2);
});

on('a big model that fails costs nothing: the first answer stays and he is told', async (s) => {
  await s.addPhone('chat'); put(s, 'offers.txt', OFFERS); s.card('free'); quick(s);
  s.loadDeep([{ if: '.', thought: 'One two three four five.', say: 'Take it.', dieAfter: 3 }]);
  await s.ask(HARD); await s.see('(DeepSeek gave no answer: DeepSeek stopped in the middle. The answer above stays.)');
  assert.equal(await s.page.getByText('Maju is cheaper: RM 171,200.00.').count(), 1);
  s.loadDeep([{ if: '.', status: 500, why: 'CUDA out of memory' }]);
  await s.tap('Think harder'); await s.see('CUDA out of memory');
  s.loadDeep([{ if: '.', thought: 'Hm.', say: '' }]);
  await s.tap('Think harder'); await s.see('DeepSeek wrote nothing');
  s.loadDeep([{ if: '.', thought: 'Hm.', say: 'Take Binaan Jaya.' }]);
  await s.tap('Think harder'); await thought(s).waitFor({ timeout: 25_000 }); await fits(s, 'after faults');
});

on('endless thoughts are ended, and the answer is asked for with their end as notes', async (s) => {
  await s.addPhone('chat'); put(s, 'offers.txt', OFFERS); s.card('free'); quick(s);
  const long = Array.from({ length: 2600 }, (_, i) => `idea${i * 7 % 1000}`).join(' ') + ' So Binaan Jaya is safer.';
  s.loadDeep([{ if: 'Your own notes so far', think: false, say: 'Take Binaan Jaya.' }, { if: '.', thought: long, say: 'never reached', delayMs: 0 }]);
  await s.ask(HARD); await thought(s).waitFor({ timeout: 40_000 });
  assert.match(await thought(s).innerText(), /^Take Binaan Jaya/); assert.equal(s.deep.asked.length, 2); assert.equal(s.deep.cut, 1);
  assert.match(s.deep.asked[1].messages[1].content, /Your own notes so far:\n.{200}/s); assert.equal(s.deep.asked[1].chat_template_kwargs.enable_thinking, false);
});

on('what the big model invents is found out like everything else', async (s) => {
  await s.addPhone('chat'); put(s, 'offers.txt', OFFERS); s.card('free'); quick(s);
  s.loadDeep([{ if: '.', thought: 'Hm.', say: 'Take Binaan Jaya. It costs RM 184,500.00, and Maju was late by 45 days last year.' }]);
  await s.ask(HARD); await thought(s).waitFor({ timeout: 25_000 });
  assert.deepEqual(await thought(s).locator('mark').allInnerTexts(), ['45']);
  assert.match(await thought(s).innerText(), /For the numbers trust the first answer/); await fits(s, 'invented by the big one'); await shot(s, 'thought-doubt');
});

on('a long contract is read to its end, and he is told what the big model could not take in', async (s) => {
  await s.addPhone('chat'); s.card('free');
  const rows = Array.from({ length: 420 }, (_, i) => i === 388 ? '388. The deposit is lost when the tenant leaves early.' : `${i}. The parties agree on point ${i} of the general rules as they are written down in the annex.`);
  put(s, 'lease.txt', `Lease of the shop in Melaka\n${rows.join('\n')}`);
  s.ai([{ if: '.', say: 'It is a lease of a shop.' }], { boxes: FILES, acts: reads('lease.txt') });
  s.loadDeep([{ if: '.', thought: 'Hm.', say: 'The risk is the deposit: it is lost when you leave early.' }]);
  assert.match(await s.ask('What are the risks of the deposit in the lease?'), /Only part 1 of \d+ of lease\.txt was read\./);
  await thought(s).waitFor({ timeout: 40_000 });
  const sent = s.deep.asked[0].messages[1].content;
  assert.match(sent, /\[lease\.txt\]\nLease of the shop in Melaka/); assert.match(sent, /388\. The deposit is lost/); assert.match(sent, /…/); assert.ok(sent.length < 7000, `${sent.length}`);
  assert.match(await thought(s).innerText(), /It could not read everything, only \d+ of 421 lines of lease\.txt/); await shot(s, 'thought-long');
});

on('he can switch off that it begins by itself', async (s) => {
  s.loadDeep([{ if: '.', thought: 'Hm.', say: 'Take Binaan Jaya.' }]);
  await s.addPhone(); s.card('free'); put(s, 'offers.txt', OFFERS); quick(s);
  await s.see('Loaded in Atomic Chat.'); await fits(s, 'page PC'); await shot(s, 'pc-deepseek');
  const box = s.page.getByLabel('Let it think about hard questions by itself');
  assert.equal(await box.isChecked(), true); await box.tap(); await sleep(800); assert.equal(await box.isChecked(), false);
  await s.down(); await s.up(); await s.page.reload(); await s.title('PC Remote'); await s.tap('Unlock'); await s.title('Chat'); await s.ask(HARD); await sleep(3000); assert.equal(s.deep.asked.length, 0);
  await s.tap('Think harder'); await thought(s).waitFor({ timeout: 25_000 });
});

on('a thought that the PC cut off is not forgotten', async (s) => {
  await s.addPhone('chat'); s.card('free'); put(s, 'offers.txt', OFFERS); quick(s);
  s.loadDeep([{ if: '.', thought: 'Hm.', say: 'Take Binaan Jaya.', hold: () => true }]);
  await s.ask(HARD); await until('it begins', () => s.deep.asked.length === 1);
  await s.down(); await s.up(); await s.page.reload(); await s.title('PC Remote'); await s.tap('Unlock'); await s.title('Chat');
  await s.see('The program on the PC ended while DeepSeek was thinking.'); await s.page.getByRole('button', { name: 'Think harder' }).waitFor();
});

on('without any AI the PC still searches his files and says so', async (s) => {
  await s.addPhone('chat'); put(s, 'tnb-bill.txt', 'Tenaga Nasional\nElectricity bill November\nPlease pay RM 412.60 before 28 December 2026\n'); put(s, 'note.txt', 'Call the plumber\n');
  for (const which of ['small', 'main']) s.ai([], { badModel: true }, which);
  const said = await s.ask('How much is the electricity bill?');
  assert.match(said, /^The AI on the PC does not answer now: .*nothing was thought about and nothing was done/s); assert.match(said, /tnb-bill\.txt: .*Electricity bill November.*RM 412\.60/); assert.match(said, /Search without AI/); assert.doesNotMatch(said, /plumber/);
  await fits(s, 'without AI'); await shot(s, 'without-ai');
}, { faults: /The model server/ });

on('an AI that falls into a rut is stopped, and the good part stays', async (s) => {
  await s.addPhone('chat');
  s.ai([{ if: '.', say: `A quotation is an offer with a price. ${'It is an offer and it is an offer and '.repeat(80)}`, delayMs: 1 }]);
  const said = await s.ask('What is a quotation?');
  assert.match(said, /^A quotation is an offer with a price\./); assert.match(said, /It began to repeat itself here and was stopped/); assert.ok(said.length < 700, `${said.length}`);
});

on('the page cannot reach the PC while DeepSeek thinks: the second answer is shown when it can', async (s) => {
  await s.addPhone('chat'); put(s, 'offers.txt', OFFERS); s.card('free'); quick(s);
  s.loadDeep([{ if: '.', thought: 'A thought.', say: 'Take Binaan Jaya, although it costs more.' }]);
  // From the quick answer on, every look at what DeepSeek does goes into nothing.
  await s.page.evaluate(() => { const real = window.fetch; window.gone = true; window.fetch = (what, ...more) => window.gone && String(what?.url ?? what).includes('/api/think') ? Promise.reject(new TypeError('no network')) : real(what, ...more); });
  await s.ask(HARD); await until('DeepSeek is asked', () => s.deep.asked.length > 0); await sleep(9000);
  assert.equal(await s.page.getByText('Take Binaan Jaya, although it costs more.').count(), 0);
  await s.page.evaluate(() => { window.gone = false; }); await s.see('Take Binaan Jaya, although it costs more.');
});
