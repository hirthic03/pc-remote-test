// The check of every answer, on the real gateway with the real helper and real files. Only the AI is a stand-in, and here it makes mistakes on purpose.
import { test, after } from 'node:test';
import assert from 'node:assert/strict';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { closeBrowser } from './stage.mjs';
import { on as make } from './on.mjs';
const { on, shot, fits } = make(test);
after(closeBrowser);
const act = (tool, args = {}) => ({ tool, args });
const FILES = [{ if: '.', say: '{"box":"files"}' }];
const OFFERS = 'Offer Maju\nPrice: RM 171,200.00\nValid for 60 days from 1 December 2026\nOffer Binaan Jaya\nPrice: RM 184,500.00\n<img src=x onerror="document.title=1"> <b>bold</b> note about Maju\n';
const put = (s, name, text) => { mkdirSync(join(s.root, 'home/Documents'), { recursive: true }); writeFileSync(join(s.root, 'home/Documents', name), text); };
const reads = (file = 'offers.txt') => [{ if: 'the whole file', say: act('answer') }, { if: '.', say: act('read_file', { file: `documents/${file}` }) }];
const last = (s) => s.page.locator('.thread article.ai').last();

on('an answer shows the line out of the file it stands on, also after closing the app', async (s) => {
  await s.addPhone('chat'); put(s, 'offers.txt', OFFERS);
  s.ai([{ if: '.', say: 'Maju is cheaper: RM 171,200.' }], { boxes: FILES, acts: reads() });
  await s.ask('Which offer is cheaper?');
  for (const again of [false, true]) {
    if (again) { await s.page.reload(); await s.see('Maju is cheaper'); }
    assert.equal(await s.page.locator('.doubt').count(), 0); assert.equal(await s.page.getByText('Price: RM 171,200.00').isVisible(), false);
    assert.equal(await last(s).locator('summary').innerText(), 'From: offers.txt'); await last(s).locator('summary').tap();
    assert.equal(await last(s).locator('blockquote').innerText(), 'Price: RM 171,200.00'); assert.equal(await last(s).locator('figcaption').innerText(), 'offers.txt');
    await fits(s, 'proof'); await shot(s, 'proof');
  }
  assert.equal(s.asked().length, 1);
});

on('an invented date is taken out before the answer stays', async (s) => {
  await s.addPhone('chat'); put(s, 'offers.txt', OFFERS);
  s.ai([{ if: 'stands in no result', say: 'Maju is cheaper: RM 171,200.00.' }, { if: '.', say: 'Maju, RM 171,200.00, valid until 5 May 2027.' }], { boxes: FILES, acts: reads() });
  assert.match(await s.ask('Which offer is cheaper?'), /^Maju is cheaper: RM 171,200\.00\./); assert.equal(await s.page.getByText('5 May 2027').count(), 0); assert.equal(await s.page.locator('.doubt').count(), 0);
  assert.match(s.asked().at(-1).prompt, /"5 May 2027" stands in no result/);
});

on('what the AI insists on is underlined and the owner is told', async (s) => {
  await s.addPhone('chat'); put(s, 'offers.txt', OFFERS);
  s.ai([{ if: '.', say: 'Maju, **RM 171,200.00**, valid until **5 May 2027**.' }], { boxes: FILES, acts: reads() });
  const said = await s.ask('Which offer is cheaper?'); assert.match(said, /Check this yourself: 5 May 2027\. The PC did not find it in what was read\./);
  assert.deepEqual(await last(s).locator('mark').allInnerTexts(), ['5 May 2027']); await fits(s, 'doubt'); await shot(s, 'proof-doubt');
  await s.page.reload(); await s.see('Check this yourself'); assert.equal(s.asked().length, 3);
}, { device: { viewport: { width: 320, height: 568 } } });

on('a wrong sum is worked out by the PC and put right', async (s) => {
  await s.addPhone('chat'); put(s, 'offers.txt', OFFERS);
  s.ai([{ if: 'worked it out exactly', say: 'Maju is RM 13,300.00 cheaper.' }, { if: '.', say: 'Maju is RM 13,500.00 cheaper.' }], { boxes: FILES, acts: reads(), sums: [{ if: '13,500', say: '184500.00 - 171200.00' }] });
  assert.match(await s.ask('How much cheaper is Maju?'), /^Maju is RM 13,300\.00 cheaper\./); await last(s).locator('summary').tap();
  assert.equal(await last(s).locator('blockquote').innerText(), '184500.00 - 171200.00 = 13,300'); assert.equal(await last(s).locator('figcaption').innerText(), 'Worked out by the PC'); await shot(s, 'proof-sum');
});

on('the PC compares the values itself, and says so when the AI names another one', async (s) => {
  await s.addPhone('chat'); put(s, 'offers.txt', OFFERS); const values = [{ if: '.', say: 'Offer Binaan Jaya = RM 184,500.00\nOffer Maju = RM 171,200.00' }];
  s.ai([{ if: 'the one he asks for is Offer Maju', say: 'Maju is cheaper than Binaan Jaya.' }, { if: '.', say: 'Binaan Jaya is cheaper than Maju.' }], { boxes: FILES, acts: reads(), values });
  assert.match(await s.ask('Which offer is cheaper?'), /^Maju is cheaper than Binaan Jaya\./); assert.equal(await s.page.locator('.doubt').count(), 0);
  s.ai([{ if: '.', say: 'Binaan Jaya is cheaper.' }], { boxes: FILES, acts: reads(), values });
  assert.match(await s.ask('Which offer is the cheapest?'), /Check this yourself: the PC compared the values, the smallest first: Offer Maju: RM 171,200\.00; Offer Binaan Jaya: RM 184,500\.00\./);
});

on('general knowledge says that nothing was looked up, and a file it wrote is checked', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: '.', say: 'An offer for a job.' }]);
  assert.match(await s.ask('What does tender mean?'), /qwen3\.5:4b, own knowledge, not looked up in your files$/); assert.equal(await s.page.locator('details').count(), 0); await shot(s, 'proof-own');
  s.ai([{ if: '.', say: 'The letter is written.' }], { boxes: [{ if: '.', say: '{"box":"change"}' }], acts: [{ if: 'Result of write_file', say: act('answer') }, { if: '.', say: act('write_file', { file: 'documents/letter.txt', text: 'We pay RM 5,000 in 14 days.' }) }] });
  await s.page.getByLabel('Message').fill('Write Maju that we accept'); await s.tap('Send'); await s.page.getByText('Look at this first').waitFor(); assert.match(await s.page.locator('.ask .doubt').innerText(), /^Look at this first: RM 5,000, 14\. The PC did not find them in what was read or in your message\.$/); await fits(s, 'card'); await shot(s, 'proof-card');
  await s.tap('Yes, do it'); await s.see('Check the file it wrote'); await s.see('The letter is written.'); assert.match(readFileSync(join(s.root, 'home/Documents/letter.txt'), 'utf8'), /RM 5,000/);
});

on('a line out of a file is only ever text', async (s) => {
  await s.addPhone('chat'); put(s, 'offers.txt', OFFERS); const title = await s.page.title();
  s.ai([{ if: '.', say: 'There is a bold note about Maju.' }], { boxes: FILES, acts: reads() });
  await s.ask('Is there a note about Maju?'); await last(s).locator('summary').tap(); assert.match(await last(s).locator('.proof').innerText(), /<b>bold<\/b> note about Maju/);
  assert.equal(await s.page.locator('.proof img, .proof b').count(), 0); assert.equal(await s.page.title(), title);
});
