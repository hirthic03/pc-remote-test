// The AI changes things: the card with the exact plan, yes, no, undo, and what happens when the owner is slow or away.
import { test, after } from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync, writeFileSync, mkdirSync, readdirSync } from 'node:fs';
import { join } from 'node:path';
import { closeBrowser, sleep } from './stage.mjs';
import { on as make } from './on.mjs';
const { on: plain, shot, fits } = make(test);
// With the switch "Ask me before every change", so that every card can be looked at. What happens without it is tested in orders.test.mjs.
const on = (name, work, options) => plain(name, async (s) => { writeFileSync(join(s.root, 'private/ask-first'), '1'); await work(s); }, options);
after(closeBrowser);
const act = (tool, args = {}) => ({ tool, args });
const BOX = [{ if: '.', say: '{"box":"change"}' }];
const doc = (s, name) => join(s.root, 'home/Documents', name);
const steps = (s) => s.page.locator('.step p').allInnerTexts();
const log = (s, event) => readFileSync(join(s.root, 'private/log/log.jsonl'), 'utf8').trim().split('\n').map((l) => JSON.parse(l)).filter((l) => l.event === event).map((l) => l.detail);
const say = async (s, text) => { await s.page.getByLabel('Message').fill(text); await s.tap('Send'); };
const card = (s) => s.page.getByRole('alertdialog');
const idle = (s) => s.page.getByRole('button', { name: 'Send' }).waitFor({ timeout: 20_000 });
const WRITE = [{ if: 'Done:|said no|Not done', say: act('answer') }, { if: '.', say: act('write_file', { file: 'documents/Offers/letter.txt', text: 'Dear Mr Tan,\nthank you.' }) }];

on('writes a file only after the yes, and undo takes it back', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: '.', say: 'It is written.' }], { boxes: BOX, acts: WRITE });
  await say(s, 'write a letter to Mr Tan'); await card(s).waitFor({ timeout: 20_000 });
  const plan = await card(s).innerText(); assert.match(plan, /Make the folder .*Offers/); assert.match(plan, /Write the new file .*letter\.txt/); assert.match(plan, /Dear Mr Tan,\nthank you\./); assert.match(plan, /asks until it went well 50 times \(0 so far\)/);
  await fits(s, 'card'); await shot(s, 'change-card'); await sleep(600); assert.equal(existsSync(doc(s, 'Offers')), false, 'nothing may happen before the yes');
  await s.tap('Yes, do it'); await s.see('It is written.'); await idle(s); assert.equal(await card(s).count(), 0);
  assert.equal(readFileSync(doc(s, 'Offers/letter.txt'), 'utf8').replaceAll('\r', ''), 'Dear Mr Tan,\nthank you.');
  assert.equal(log(s, 'approval').length, 1); assert.match(log(s, 'change')[0], /Write the new file .*letter\.txt/);
  assert.deepEqual(JSON.parse(readFileSync(join(s.root, 'private/trust.json'))), { write_file: 1 });
  await s.page.reload(); await s.see('It is written.'); await shot(s, 'change-done');
  await s.tap('Undo'); await s.see('(Undone)'); assert.deepEqual(readdirSync(join(s.root, 'home/Documents')), []); assert.equal(await s.page.getByRole('button', { name: 'Undo' }).count(), 0);
  assert.equal(log(s, 'undo').length, 1); assert.deepEqual(JSON.parse(readFileSync(join(s.root, 'private/trust.json'))), { write_file: 0 });
});

on('no means no, and the AI is told', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: 'said no', say: 'All right, I left it.' }, { if: '.', say: 'wrong' }], { boxes: BOX, acts: WRITE });
  await say(s, 'write a letter'); await card(s).waitFor({ timeout: 20_000 }); await s.tap('No'); await s.see('All right, I left it.'); await idle(s);
  assert.match((await steps(s))[0], /you said no/); assert.equal(existsSync(doc(s, 'Offers')), false); assert.match(log(s, 'approval')[0], /: no$/); assert.equal(log(s, 'change').length, 0);
});

on('stop while a card waits, and a tap that comes too late', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: 'said no', say: 'I left it.' }], { boxes: BOX, acts: WRITE });
  await say(s, 'write a letter'); await card(s).waitFor({ timeout: 20_000 }); await s.tap('Stop'); await idle(s); await s.see('(Stopped.)');
  assert.equal(existsSync(doc(s, 'Offers')), false);
  // A tap that comes too late, or for something else, does nothing.
  const late = await s.page.evaluate(async () => (await fetch('/api/approvals/0123456789abcdef01234567', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{"yes":true}' })).status); assert.equal(late, 409);
});

on('the card survives a reload and a broken line', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: '.', say: 'It is written.' }], { boxes: BOX, acts: WRITE });
  await say(s, 'write a letter'); await card(s).waitFor({ timeout: 20_000 }); await s.page.reload(); await card(s).waitFor({ timeout: 20_000 });
  s.setOffline(true); await sleep(1500); s.setOffline(false); await card(s).waitFor({ timeout: 20_000 }); await sleep(1000);
  await s.tap('Yes, do it'); await s.see('It is written.'); await idle(s); assert.equal(existsSync(doc(s, 'Offers/letter.txt')), true); assert.equal((await steps(s)).length, 1);
});

on('several things at once: one card, one yes, one undo, and "undo that" works in words', async (s) => {
  for (const n of ['a', 'b', 'c']) writeFileSync(doc(s, `${n}.txt`), n);
  await s.addPhone('chat'); s.ai([{ if: '.', say: 'Moved.' }], { boxes: BOX, acts: [{ if: 'Done:', say: act('answer') }, { if: '3\\. ', say: act('move_items', { items: [1, 3], to: 'documents/Sorted/' }) }, { if: '.', say: act('find_files', { words: '.txt' }) }] });
  await say(s, 'sort my files'); await card(s).waitFor({ timeout: 20_000 }); assert.equal(await card(s).locator('li').count(), 3); await s.tap('Yes, do it'); await s.see('Moved.'); await idle(s);
  assert.equal(readdirSync(doc(s, 'Sorted')).length, 2);
  s.ai([{ if: '.', say: 'It is as before.' }], { boxes: BOX, acts: [{ if: 'Undone', say: act('answer') }, { if: '.', say: act('undo') }] });
  await s.ask('undo that'); assert.deepEqual(readdirSync(join(s.root, 'home/Documents')).sort(), ['a.txt', 'b.txt', 'c.txt']);
});

on('deleted things come back, and a changed file is not run over', async (s) => {
  writeFileSync(doc(s, 'old.txt'), 'precious'); await s.addPhone('chat');
  s.ai([{ if: '.', say: 'Deleted.' }], { boxes: BOX, acts: [{ if: 'Done:', say: act('answer') }, { if: '.', say: act('delete_items', { items: 'documents/old.txt' }) }] });
  await say(s, 'get rid of old.txt'); await card(s).waitFor({ timeout: 20_000 }); assert.match(await card(s).innerText(), /can be brought back/); await s.tap('Yes, do it'); await s.see('Deleted.'); await idle(s); assert.equal(existsSync(doc(s, 'old.txt')), false);
  writeFileSync(doc(s, 'old.txt'), 'something newer'); await s.tap('Undo'); await s.see(/Partly undone/); assert.equal(readFileSync(doc(s, 'old.txt'), 'utf8'), 'something newer');
});

on('what is protected cannot even be asked for', async (s) => {
  mkdirSync(join(s.root, 'home/Desktop/owner-briefs')); writeFileSync(join(s.root, 'home/Desktop/owner-briefs/core.txt'), 'x'); await s.addPhone('chat');
  s.ai([{ if: '.', say: 'I may not.' }], { boxes: BOX, acts: [{ if: 'Not done', say: act('answer') }, { if: '.', say: act('delete_items', { items: 'desktop/owner-briefs/core.txt' }) }] });
  await s.ask('delete the core file'); assert.ok((await steps(s)).some((l) => /Night and Buddy work/.test(l))); assert.equal(log(s, 'approval').length, 0);
});

on('opening a document on the PC', async (s) => {
  writeFileSync(doc(s, 'plan.pdf'), 'x'); writeFileSync(doc(s, 'tool.bat'), 'x'); await s.addPhone('chat');
  s.ai([{ if: '.', say: 'Open.' }], { boxes: BOX, acts: [{ if: 'Done|Not done', say: act('answer') }, { if: 'tool', say: act('open_item', { item: 'documents/tool.bat' }) }, { if: '.', say: act('open_item', { item: 'documents/plan.pdf' }) }] });
  await say(s, 'open the plan'); await card(s).waitFor({ timeout: 20_000 }); await s.tap('Yes, do it'); await s.see('Open.'); await idle(s); assert.match(readFileSync(join(s.root, 'opened.txt'), 'utf8'), /plan\.pdf/);
  await s.ask('open the tool'); assert.match((await steps(s)).at(-1), /not opened/); assert.doesNotMatch(readFileSync(join(s.root, 'opened.txt'), 'utf8'), /tool/);
});

on('the card on a small phone', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: '.', say: 'ok' }], { boxes: BOX, acts: [{ if: '.', say: act('write_file', { file: 'documents/a-very-long-name-without-any-spaces-in-it-that-goes-on-and-on-and-on.txt', text: Array.from({ length: 60 }, (_, i) => `line ${i} ${'x'.repeat(i * 3)}`).join('\n') }) }] });
  await say(s, 'write'); await card(s).waitFor({ timeout: 20_000 }); await fits(s, 'long card'); await shot(s, 'change-small');
  // Both buttons can be reached without a trick.
  await s.page.getByRole('button', { name: 'Yes, do it' }).scrollIntoViewIfNeeded(); await s.tap('No'); await s.see('ok').catch(() => {}); await s.tap('Stop').catch(() => {});
}, { device: { viewport: { width: 320, height: 568 } } });

on('something that went well becomes a button that runs without the AI, but still asks', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: '.', say: 'It is written.' }], { boxes: BOX, acts: WRITE });
  await say(s, 'write a letter'); await card(s).waitFor({ timeout: 20_000 }); await s.tap('Yes, do it'); await s.see('It is written.'); await idle(s);
  await s.tap('Make a button'); await s.page.getByLabel('Name of the button').fill('Letter to Tan'); await shot(s, 'button-name'); await s.tap('Save'); await s.see('Saved. You find it on the page PC.');
  await s.home(); const asked = s.asked().length + s.shaped().length; await shot(s, 'buttons'); await s.tap('Letter to Tan'); await s.title('Chat'); await card(s).waitFor({ timeout: 20_000 });
  assert.match(await card(s).innerText(), /Replace .*letter\.txt/); await s.tap('Yes, do it'); await s.see(/^Done:/); await idle(s);
  assert.equal(s.asked().length + s.shaped().length, asked, 'the AI was asked'); assert.deepEqual(log(s, 'button').map((l) => l.replace(/:.*/, '')), ['"Letter to Tan" was saved', '"Letter to Tan" was pressed']);
  await s.home(); await s.tap('Delete a button'); await s.tap('Delete Letter to Tan'); await s.page.getByRole('heading', { name: 'Buttons' }).waitFor({ state: 'detached' }); await s.page.reload(); await s.home(); await s.see('Processor'); assert.equal(await s.page.getByRole('button', { name: 'Letter to Tan' }).count(), 0);
});
