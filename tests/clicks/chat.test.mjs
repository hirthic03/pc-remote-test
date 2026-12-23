// The conversation, clicked through on the real gateway and the real supervisor. Only the AI itself is a stand-in that says what the test tells it to.
import { test, after } from 'node:test';
import assert from 'node:assert/strict';
import { closeBrowser, sleep, GOOD, HOST, ENGINE } from './stage.mjs';
import { on as make } from './on.mjs';
const { on, shot, fits } = make(test);
after(closeBrowser);

const box = (s) => s.page.getByLabel('Message');
const ask = async (s, text) => { await box(s).fill(text); await s.tap('Send'); };
const idle = (s) => s.page.getByRole('button', { name: 'Send' }).waitFor({ timeout: 20_000 });
const bubbles = (s) => s.page.locator('.thread article').allInnerTexts();
const LONG = Array.from({ length: 60 }, (_, i) => `word${i}`).join(' ');

on('ask, watch the answer come, and find it again after a reload', async (s) => {
  await s.addPhone('chat'); await s.see('Ask anything'); await shot(s, 'chat-empty');
  assert.equal(await s.page.getByRole('button', { name: 'Send' }).isDisabled(), true);
  s.ai([{ if: 'capital of Malaysia', say: 'It is **Kuala Lumpur**.\n\n1. Kuala Lumpur\n2. Putrajaya is the seat of government', delayMs: 60 }]);
  await ask(s, 'What is the capital of Malaysia?');
  await s.see('What is the capital of Malaysia?'); await s.page.getByRole('button', { name: 'Stop' }).waitFor(); await s.see('It is'); await shot(s, 'chat-writing');
  await idle(s); assert.equal(await box(s).inputValue(), '');
  const first = await bubbles(s); assert.match(first[1], /It is Kuala Lumpur\./); assert.match(first[1], /qwen3\.5:4b/);
  assert.equal(await s.page.locator('.thread ol li').count(), 2); assert.equal(await s.page.locator('.thread b').first().innerText(), 'Kuala Lumpur'); await shot(s, 'chat-answered');
  await s.page.reload(); await s.see('It is'); assert.deepEqual(await bubbles(s), first);
  s.ai([{ if: 'and of Japan', say: 'Tokyo.' }]); await ask(s, 'And of Japan?'); await s.see('Tokyo.'); await idle(s);
  const prompt = s.asked().at(-1).prompt; assert.match(prompt, /Kuala Lumpur/); assert.match(prompt, /capital of Malaysia/);
});

on('the AI wakes up when the app opens, before anything is asked', async (s) => {
  s.ai([{ if: '.', say: 'Fast.' }], { slowStartMs: 1500 });
  await s.addPhone('chat'); await sleep(3500); await s.home(); await s.see('qwen3.5:4b. Awake.'); await s.see('qwen3.5:9b. Asleep'); await s.see('The Night worker is using the graphics card.');
});

on('a slow start is explained while you wait', async (s) => {
  s.ai([{ if: '.', say: 'Here I am.' }], { slowStartMs: 4000 });
  await s.addPhone('chat'); await ask(s, 'hello'); await s.see('Waking up the AI.'); await shot(s, 'chat-waking'); await s.see('Here I am.'); await idle(s);
});

on('stop keeps what was said, and the next question works', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: '.', say: LONG, delayMs: 100 }]);
  await ask(s, 'tell me a lot'); await s.see('word5'); await s.tap('Stop'); await idle(s); await s.see('(Stopped.)');
  assert.doesNotMatch((await bubbles(s))[1], /word50/);
  s.ai([{ if: '.', say: 'Short.' }]); await ask(s, 'now short'); await s.see('Short.');
});

on('a broken connection in the middle: the answer is whole and there once', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: '.', say: LONG, delayMs: 100 }]);
  await ask(s, 'go'); await s.see('word5'); s.setOffline(true); await s.see('The connection broke.'); await shot(s, 'chat-broken'); await sleep(1500); s.setOffline(false);
  await idle(s); const b = await bubbles(s); assert.equal(b.length, 2); assert.ok(b[1].startsWith(LONG), b[1]);
  assert.equal(await s.page.getByRole('alert').count(), 0);
});

on('locking the phone or reloading in the middle loses nothing', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: '.', say: LONG, delayMs: 80 }]);
  await ask(s, 'go'); await s.see('word5'); await s.page.reload(); await s.see('word8');
  const hide = (v) => s.page.evaluate((h) => { Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => (h ? 'hidden' : 'visible') }); document.dispatchEvent(new Event('visibilitychange')); }, v);
  await hide(true); await sleep(500); await hide(false);
  await idle(s); const b = await bubbles(s); assert.equal(b.length, 2); assert.ok(b[1].startsWith(LONG), b[1]);
});

on('several chats: open, rename by first question, delete with a question first', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: 'apples', say: 'Red.' }, { if: 'pears', say: 'Green.' }]);
  await ask(s, 'What colour are apples?'); await s.see('Red.'); await idle(s);
  await s.tap('New'); await s.see('Ask anything'); await ask(s, 'What colour are pears?'); await s.see('Green.'); await idle(s);
  await s.tap('Chats'); await s.title('Chats'); await shot(s, 'chat-list');
  assert.equal(await s.page.locator('.chats li').count(), 2);
  await s.page.getByRole('button', { name: /^What colour are apples/ }).tap(); await s.see('Red.'); assert.equal(await s.page.getByText('Green.').count(), 0);
  await s.tap('Chats'); await s.tap('Delete What colour are apples?'); await shot(s, 'chat-delete'); await s.tap('Keep it'); assert.equal(await s.page.locator('.chats li').count(), 2);
  await s.tap('Delete What colour are apples?'); await s.tap('Yes, delete it'); await s.page.waitForFunction(() => document.querySelectorAll('.chats li').length === 1);
  await s.tap('Back'); await s.see('Ask anything');
  await s.page.reload(); await s.title('Chat'); await s.tap('Chats'); await s.title('Chats'); assert.equal(await s.page.locator('.chats li').count(), 1);
});

on('when the AI cannot start, the reason is shown and it can be tried again', async (s) => {
  s.ai([], { badModel: true }); await s.addPhone('chat');
  await ask(s, 'hello'); await s.see('The AI on the PC cannot start.'); await idle(s); await shot(s, 'chat-failed');
  await s.home(); await s.see('Not working');
  s.ai([{ if: '.', say: 'Better now.' }]); s.ahead(6); s.worker({});
  await s.tap('Chat'); await ask(s, 'and now?'); await s.see('Better now.');
}, { faults: /has a problem/ });

on('when the AI dies in the middle it starts the answer again', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: '.', say: 'wrong half of an answer', delayMs: 300, dieAfter: 3 }]);
  await ask(s, 'hello'); await s.see('wrong half'); s.ai([{ if: '.', say: 'The right one.' }]);
  await s.see('The right one.'); await idle(s); assert.equal(await s.page.getByText('wrong half').count(), 0);
}, { faults: /has a problem/ });

on('the program on the PC ends in the middle: said honestly, ask again', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: '.', say: LONG, delayMs: 200 }]);
  await ask(s, 'long story'); await s.see('word3'); await s.down(); await s.up();
  await s.title('PC Remote'); await s.tap('Unlock'); await s.title('Chat'); await s.see('ended before this was answered'); await idle(s);
});

on('what the AI writes is only ever text', async (s) => {
  await s.addPhone('chat');
  s.ai([{ if: '.', say: '<img src=x onerror="document.title=1"><script>document.title=2</script> [click](https://evil.example/?q=secret) ![p](https://evil.example/p.png)\n```html\n<b>code</b>\n```\nend' }]);
  await ask(s, 'show me'); await s.see('end'); await idle(s);
  assert.equal(await s.page.locator('.thread img, .thread a, .thread script').count(), 0); assert.equal(await s.page.locator('.thread pre').innerText(), '<b>code</b>'); assert.notEqual(await s.page.title(), '2');
});

on('the main brain takes over when the worker is stopped, and leaves when you say so', async (s) => {
  s.machine({ ...GOOD, gpu: 'NVIDIA GeForce RTX 5060 Ti, 40, 1, 500, 8151, 20' }); s.worker({ note: 'stopped: a STOP file is present', job: null, model: null });
  s.ai([{ if: '.', say: 'Big thoughts.' }], {}, 'main');
  await s.addPhone('chat'); await sleep(3000); await ask(s, 'hello'); await s.see('Big thoughts.'); await idle(s); assert.match((await bubbles(s))[1], /qwen3\.5:9b/);
  await s.home(); await s.see('qwen3.5:9b. Awake.'); await shot(s, 'brains'); await s.tap('Free the graphics card'); await s.see('You freed the graphics card.');
  s.worker({ note: 'stopped: a STOP file is present', job: null, model: null }); await s.tap('Chat'); await ask(s, 'and now?'); await s.see('Hello from the small AI.');
});

on('a very long question is cut at the limit, line breaks stay', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: '.', say: 'Read.' }]);
  await box(s).fill('first line\nsecond line\n' + 'x'.repeat(9000)); assert.equal((await box(s).inputValue()).length <= 9100, true);
  await box(s).fill('first line\nsecond line'); await s.tap('Send'); await s.see('Read.');
  assert.match(s.asked().at(-1).prompt, /first line\nsecond line/);
});

for (const [name, device] of Object.entries({ 'small phone': { viewport: { width: 320, height: 568 } }, 'dark phone': { colorScheme: 'dark' }, 'phone on its side': { viewport: { width: 844, height: 390 } } }))
  on(`chat on a ${name}: nothing is cut off, everything can be tapped and read`, async (s) => {
    await s.addPhone('chat'); await fits(s, 'empty');
    s.ai([{ if: '.', say: `Averyveryverylongwordwithoutanyspaceinitthatwouldbreakthepageifitwerenotwrappedproperlyatall and C:\\Users\\O_Q\\Dev\\some\\very\\long\\path\\that\\goes\\on\\and\\on\\file.txt\n\n- one\n- two\n\n\`\`\`\n${'a wide line of code '.repeat(12)}\n\`\`\`\n\n${LONG}` }]);
    await ask(s, 'aVeryLongQuestionWithoutSpaces'.repeat(8)); await s.see('word59'); await idle(s); await fits(s, 'conversation'); await shot(s, `chat-${name.replaceAll(' ', '-')}`);
    // The newest words are in view and the box to type in is never pushed away.
    const b = await box(s).boundingBox(), h = await s.page.evaluate(() => innerHeight); assert.ok(b.y + b.height <= h + 1, `${b.y + b.height} of ${h}`);
    const last = await s.page.locator('.thread article').last().boundingBox(); assert.ok(last.y + last.height <= b.y + 1, 'the end of the answer is hidden');
    await s.tap('Chats'); await s.title('Chats'); await s.page.getByRole('button', { name: /^Delete / }).tap(); await fits(s, 'list');
  }, { device });
