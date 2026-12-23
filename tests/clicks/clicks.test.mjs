// Clicks through every screen and every button, on the real gateway, at phone size.
import { test, after } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { ENGINE, GOOD, closeBrowser, sleep } from './stage.mjs';
import { on as make } from './on.mjs';
const { on, shot, fits } = make(test);
after(closeBrowser);

on('a sign-in to the private network that ends soon is told in time', async (s) => {
  const ends = new Date(Date.now() + 9 * 86_400_000).toISOString();
  writeFileSync(join(s.root, 'inbox/tailnet.json'), JSON.stringify({ readAt: new Date().toISOString(), devices: [], keyEnds: ends }));
  await s.addPhone(); await s.see('Disable key expiry'); assert.equal(await s.page.getByRole('note').filter({ hasText: 'private network' }).count(), 1); await shot(s, 'notice'); await fits(s, 'notice');
});

on('a new local AI is told on the page', async (s) => {
  writeFileSync(join(s.root, 'private/main-model.json'), JSON.stringify({ model: 'AtomicChat/N', name: 'DeepSeek-V5-Flash-0110 Uncensored, Q2_K-Fast', changed_at: new Date(Date.now() - 36e5).toISOString(), replaced: { name: 'DeepSeek-V4.1-Flash-1214 Uncensored, IQ2_XXS' } }));
  await s.addPhone(); await s.see('Your local AI was updated on'); await s.see('DeepSeek-V5-Flash-0110 Uncensored, Q2_K-Fast took the place of DeepSeek-V4.1-Flash-1214'); await shot(s, 'new-ai'); await fits(s, 'new-ai');
});

on('a stranger sees an empty page', async (s) => {
  await s.open().catch(() => {}); // Chrome shows its own "no such page", because the answer is empty.
  assert.deepEqual(s.requests.filter((r) => !/favicon|apple-touch/.test(r.path)).map((r) => [r.path, r.status]), [['/', 404]]);
  assert.equal(await s.page.getByText('PC Remote').count(), 0);
});

on('setup: the button waits for a whole code, a wrong code is explained, the right one lets you in', async (s) => {
  const code = s.atPc('new-code');
  await s.open(); await s.title('Add this phone'); await shot(s, 'setup');
  const box = s.page.getByLabel('Setup code'), go = s.page.getByRole('button', { name: 'Add this phone' });
  assert.equal(await go.isDisabled(), true);
  await box.fill('ABCD-EFGH-JKM'); assert.equal(await go.isDisabled(), true);
  await box.fill('ABCD-EFGH-JKMN'); assert.equal(await go.isDisabled(), false);
  await go.tap(); await s.see('That code is wrong or too old'); await shot(s, 'setup-wrong');
  // Typed by hand, in small letters, without the dashes, and sent with the keyboard's own button.
  await box.fill(''); await box.pressSequentially(code.replaceAll('-', '').toLowerCase()); await box.press('Enter');
  await s.home(); await s.see('61°C');
});

on('setup: a cancelled Face ID can be tried again', async (s) => {
  const code = s.atPc('new-code');
  await s.open(); await s.title('Add this phone'); await s.setFace(false);
  await s.page.getByLabel('Setup code').fill(code); await s.tap('Add this phone');
  await s.see('was cancelled or took too long');
  await s.setFace(true); await s.tap('Add this phone'); await s.home();
});

on('setup: five wrong codes end it, and the page says why', async (s) => {
  s.atPc('new-code'); await s.open(); await s.title('Add this phone');
  for (let i = 0; i < 5; i++) {
    await s.page.getByLabel('Setup code').fill('AAAA-AAAA-AAAA');
    await s.tap('Add this phone'); await s.see('That code is wrong or too old');
    await s.page.waitForFunction(() => !document.querySelector('button').disabled);
  }
  await s.tap('Add this phone'); await s.see('The PC refused this phone.');
  await s.ready(); await s.page.reload(); await s.title('The PC refused this phone'); await shot(s, 'refused');
});

on('home shows the real numbers', async (s) => {
  await s.addPhone();
  for (const text of ['Working', '6 of 600', 'qwen3.5:9b', '6.7 GB of 8.0 GB', '97%', '23%', '42.5 GB free of 63.7 GB', /^Live, /, /^On for /]) await s.see(text);
  await s.see(/Disk .*/); await shot(s, 'home');
});

on('home keeps itself up to date', async (s) => {
  await s.addPhone();
  s.machine({ ...GOOD, gpu: 'NVIDIA GeForce RTX 5060 Ti, 72, 50, 4000, 8151, 90' }); s.worker({ done: 7 });
  await s.see('72°C'); await s.see('7 of 600');
});

on('trouble is shown in plain words', async (s) => {
  await s.addPhone();
  s.machine({ ...GOOD, gpu: 'NVIDIA GeForce RTX 5060 Ti, 84, 99, 8000, 8151, 170' }); await s.see('Too hot');
  s.worker({ beatAt: new Date(Date.now() - 400_000).toISOString() }); await s.see('Silent'); await s.see('No sign of life for 6 min'); await shot(s, 'trouble');
  s.worker({}, 120); await s.see('the helper in your Windows session is not running');
  s.worker({ problem: 'No heartbeat file was found.' }); await s.page.getByRole('heading', { name: 'Night worker' }).waitFor({ state: 'detached' });
  s.machine({ ...GOOD, gpu: null }); await s.see('The graphics card did not answer.');
});

on('every other word of the worker is shown as it is', async (s) => {
  await s.addPhone(); const none = { job: null, model: null, done: null, total: null };
  s.worker({ ...none, note: 'between jobs' }); await s.see('Between jobs'); assert.equal(await s.page.getByText('of 600').count(), 0);
  s.worker({ ...none, note: 'no job waiting (exam jobs are held: core tests failed)' }); await s.see('No job waiting (exam jobs are held: core tests failed)');
  // Stopped on purpose is not an alarm, however long ago.
  s.worker({ ...none, note: 'stopped: a STOP file is present', beatAt: new Date(Date.now() - 7_300_000).toISOString() });
  await s.see('Stopped: a STOP file is present'); await s.see('Since 2 h 1 min.'); assert.equal(await s.page.getByText('Silent').count(), 0); await shot(s, 'stopped-worker');
});

on('lock and unlock', async (s) => {
  await s.addPhone(); await s.tap('Lock'); await s.title('PC Remote'); await shot(s, 'locked');
  await s.page.reload(); await s.title('PC Remote');
  await s.setFace(false); await s.tap('Unlock'); await s.see('was cancelled or took too long');
  await s.setFace(true); await s.tap('Unlock'); await s.home();
  await s.page.reload(); await s.home(); await s.see('61°C');
});

on('two quick taps on unlock start one sign-in', async (s) => {
  await s.addPhone(); await s.tap('Lock'); await s.title('PC Remote'); s.requests.length = 0;
  await s.page.evaluate(() => { const b = document.querySelector('button'); b.click(); b.click(); b.click(); });
  await s.home();
  assert.equal(s.requests.filter((r) => r.path === '/api/sign-in/begin').length, 1);
});

on('the log opens, is checked, and refreshes', async (s) => {
  await s.addPhone(); await s.see(/whole, \d+ lines/);
  await s.page.locator('summary').filter({ hasText: /^Log/ }).tap(); await s.see(/adding this phone/);
  const lines = await s.page.locator('.log li').count(); await shot(s, 'log');
  assert.equal(await s.knock('100.64.0.77'), 404);
  await s.tap('Refresh'); await s.see('another device');
  assert.ok(await s.page.locator('.log li').count() > lines);
});

on('a rewritten log raises the alarm until you accept it', async (s) => {
  await s.addPhone(); await s.see(/whole, \d+ lines/);
  await s.down(); s.atPc('new-log'); await s.up();
  await s.page.reload(); await s.title('PC Remote'); await s.tap('Unlock'); await s.home();
  await s.see(/shorter than it was|was changed since/); await shot(s, 'alarm');
  await s.page.reload(); await s.home(); await s.see(/shorter than it was|was changed since/);
  await s.tap('It was me, trust it from now'); await s.see(/whole, \d+ lines/);
  await s.page.reload(); await s.home(); await s.see(/whole, \d+ lines/);
  assert.equal(await s.page.getByRole('alert').count(), 0);
});

on('a damaged log raises the alarm and says what to do', async (s) => {
  await s.addPhone(); await s.see(/whole, \d+ lines/);
  const file = join(s.root, 'private/log/log.jsonl');
  writeFileSync(file, readFileSync(file, 'utf8').replace('a setup code was tried', 'nothing was tried here'));
  await s.page.reload(); await s.home(); await s.see('does not hold together'); await s.see('at the PC');
  assert.equal(await s.page.getByRole('button', { name: /trust it/ }).count(), 0);
});

on('closing the door: ask first, keep it open, then close, then open it at the PC', async (s) => {
  await s.addPhone(); await s.tap('Close the door'); await s.see('Close the door?'); await shot(s, 'close-ask');
  await s.tap('Keep it open'); assert.equal(await s.page.getByRole('alertdialog').count(), 0); await s.see('61°C');
  await s.tap('Close the door'); await s.tap('Yes, close it'); await s.title('The door is closed'); await shot(s, 'closed'); await s.ready();
  await s.page.reload(); await s.title('The PC refused this phone');
  await s.tap('Try again'); await s.title('The PC refused this phone');
  assert.equal(s.atPc('open-door'), 'The door is open again.');
  await s.tap('Try again'); await s.title('PC Remote'); await s.tap('Unlock'); await s.home();
});

on('a phone removed at the PC is out at once', async (s) => {
  await s.addPhone(); s.atPc('forget-phone'); await s.title('The PC refused this phone');
  const code = s.atPc('new-code'); await s.tap('Try again'); await s.title('Add this phone');
  await s.page.getByLabel('Setup code').fill(code); await s.tap('Add this phone'); await s.home();
});

on('the session ends after 15 quiet minutes', async (s) => {
  await s.addPhone(); s.ahead(16); await s.title('PC Remote'); s.worker({}); await s.tap('Unlock'); await s.home(); await s.see('Working');
});

on('the program on the PC stops and comes back', async (s) => {
  await s.addPhone(); await s.down(); await s.see('this app is not running there'); await shot(s, 'stopped');
  await s.up(); await s.title('PC Remote'); await s.tap('Unlock'); await s.home();
});

on('no connection at all: the app still opens and says so', async (s) => {
  // Right after the setup, without a second visit.
  await s.addPhone(); await s.ready();
  s.setOffline(true); await s.see('The PC cannot be reached.');
  if (ENGINE === 'chromium') { await s.page.reload(); await s.title('Can’t reach the PC'); await shot(s, 'away'); await s.tap('Try again'); await s.title('Can’t reach the PC'); }
  s.setOffline(false);
  if (ENGINE === 'chromium') await s.tap('Try again');
  await s.home(); await s.see(/^Live, /);
});

on('one look every five seconds, never two loops, none while hidden', async (s) => {
  await s.addPhone();
  const hide = (v) => s.page.evaluate((h) => {
    Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => (h ? 'hidden' : 'visible') });
    document.dispatchEvent(new Event('visibilitychange'));
  }, v);
  const looks = () => s.requests.filter((r) => r.path === '/api/status').length;
  for (let i = 0; i < 6; i++) { await hide(true); await hide(false); }
  await sleep(1000); s.requests.length = 0; await sleep(15_500);
  assert.ok(looks() >= 2 && looks() <= 4, `${looks()} looks in 15 seconds`);
  await hide(true); await sleep(1000); s.requests.length = 0; await sleep(7000); assert.equal(looks(), 0);
  await hide(false); await sleep(1500); assert.equal(looks(), 1);
});

on('it can be installed on the Home Screen', async (s) => {
  await s.addPhone();
  const m = await s.page.evaluate(async () => (await fetch('/app.webmanifest')).json());
  assert.equal(m.display, 'standalone');
  for (const icon of [...m.icons.map((i) => i.src), '/icon-180.png']) {
    const size = await s.page.evaluate((src) => new Promise((r, j) => { const i = new Image(); i.onload = () => r(i.naturalWidth); i.onerror = j; i.src = src; }), icon);
    assert.equal(size, Number(icon.match(/\d+/)[0]));
  }
  if (ENGINE === 'chromium') assert.deepEqual((await s.cdp.send('Page.getInstallabilityErrors')).installabilityErrors.map((e) => e.errorId).filter((id) => id !== 'in-incognito'), []);
});

for (const [name, device] of Object.entries({
  'small phone': { viewport: { width: 320, height: 568 } }, 'large phone': { viewport: { width: 430, height: 932 } },
  'dark phone': { colorScheme: 'dark' }, 'phone on its side': { viewport: { width: 844, height: 390 } },
})) on(`${name}: nothing is cut off, everything can be tapped and read`, async (s) => {
  const code = s.atPc('new-code'); await s.open(); await s.title('Add this phone'); await fits(s, 'setup');
  await s.page.getByLabel('Setup code').fill(code); await s.tap('Add this phone'); await s.home(); await s.see('61°C');
  await s.see(/whole, \d+ lines/); await s.page.locator('summary').filter({ hasText: /^Log/ }).tap(); await s.tap('Close the door'); await fits(s, 'home'); await shot(s, name.replaceAll(' ', '-'));
  await s.tap('Keep it open'); await s.tap('Lock'); await s.title('PC Remote'); await fits(s, 'locked');
}, { device });
