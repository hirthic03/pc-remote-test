// Several PCs in one app: two real gateways, each with its own name, key, log and memory.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, writeFileSync, existsSync, readdirSync } from 'node:fs';
import { join } from 'node:path';
import { hostname } from 'node:os';
import { on as make } from './on.mjs';
import { ENGINE, HOST, LAPTOP, NEW_PHONE, sleep } from './stage.mjs';

const { on, shot, fits } = make(test);
// Both gateways run on this one machine, so both have its name. The app then adds the name in the network.
// Two PCs that Windows calls the same: what tells them apart stands in front, so that it is seen also when the rest does not fit.
const [ONE, TWO] = [`pc (${hostname()})`, `laptop (${hostname()})`];
const which = (s, name) => s.page.getByRole('navigation', { name: 'Your PCs' }).getByRole('button', { name, exact: true });
const events = (s) => readdirSync(join(s.root, 'private/log')).map((f) => readFileSync(join(s.root, 'private/log', f), 'utf8')).join('\n');
/** The note of Tailscale names the second PC. */
const known = (s, devices) => writeFileSync(join(s.root, 'inbox/tailnet.json'), JSON.stringify({ readAt: new Date().toISOString(), devices: [
  { id: 'phone', name: 'iphone', os: 'iOS', addresses: ['100.101.102.103'], dns: 'iphone.tail1234.ts.net', online: true }, ...devices] }));
const laptop = { id: 'l', name: 'laptop', os: 'windows', addresses: ['100.101.102.110'], dns: LAPTOP, online: true };

async function add(s, code, name) {
  await s.tap('Add a PC or laptop');
  if (name) await s.page.getByLabel('Name of the PC').fill(name);
  await s.page.getByLabel('Its setup code').fill(code);
  await s.tap('Add it');
}
async function two(s) {
  const l = await s.another(); known(s, [laptop]);
  await s.addPhone(); await add(s, l.atPc('new-code'));
  await which(s, TWO).waitFor(); await s.title(TWO);
  s.allowAdmin(); l.allowAdmin();
  return l;
}

on('a second PC is found, added with its code, and both are one tap away', async (s) => {
  const l = await s.another(); known(s, [laptop, { ...laptop, id: 'old', name: 'old-pc', dns: 'old.tail1234.ts.net', online: false }, { ...laptop, id: 'mac', name: 'mac', os: 'macOS', dns: 'mac.tail1234.ts.net' }]);
  const code = l.atPc('new-code');
  await s.addPhone(); await s.tap('Add a PC or laptop');
  // It is found by itself, and because it waits for its code it is chosen already.
  await s.page.getByRole('button', { name: 'laptop, ready' }).waitFor();
  assert.equal(await s.page.getByLabel('Name of the PC').inputValue(), LAPTOP);
  assert.equal(await s.page.getByRole('button', { name: /old-pc|mac/ }).count(), 0);
  await fits(s, 'add a PC'); await shot(s, 'pc-add');
  await s.page.getByLabel('Its setup code').fill(code); await s.tap('Add it');
  await which(s, TWO).waitFor(); await s.title(TWO); await s.see('61°C');
  await shot(s, 'pc-two'); await fits(s, 'two PCs');
  // The list lies at the first PC, and each PC has its own phone record with the address of the app.
  assert.deepEqual(JSON.parse(readFileSync(join(s.root, 'private/pcs.json'), 'utf8')).map((p) => p.host), [LAPTOP]);
  assert.equal(JSON.parse(readFileSync(join(l.root, 'private/phone.json'), 'utf8')).host, HOST);
  // And back, and after a new start he is where he was.
  await which(s, ONE).tap(); await s.title(ONE); await which(s, TWO).tap(); await s.title(TWO);
  await s.page.reload(); await which(s, TWO).waitFor(); assert.equal(await which(s, TWO).getAttribute('aria-current'), 'true');
  await s.title('Chat');
});

on('a message to one PC never reaches the other one', async (s) => {
  const l = await two(s);
  s.ai([{ if: '.', say: 'Here speaks the first one.', delayMs: 150 }]); l.ai([{ if: '.', say: 'Here speaks the laptop.' }]);
  await which(s, ONE).tap(); await s.title(ONE); await s.tap('Chat'); await s.title('Chat');
  await s.page.getByLabel('Message').fill('What time is it at home, please tell me in many words?'); await s.tap('Send');
  // While the first one is still speaking he goes to the other one and asks there.
  await sleep(400); await which(s, TWO).tap(); await s.title('Chat');
  assert.match(await s.ask('What does the laptop say today?'), /Here speaks the laptop/);
  assert.equal(await s.page.getByText('Here speaks the first one').count(), 0);
  await which(s, ONE).tap(); await s.see('Here speaks the first one.');
  assert.equal(await s.page.getByText('the laptop say').count(), 0);
  const said = (x) => JSON.stringify(x.asked());
  assert.ok(said(s).includes('at home') && !said(s).includes('laptop say')); assert.ok(said(l).includes('laptop say') && !said(l).includes('at home'));
  // Quickly there and back, ten times. What is typed lands where he is.
  for (let i = 0; i < 5; i++) { await which(s, TWO).tap(); await which(s, ONE).tap(); }
  await which(s, TWO).tap(); await s.title('Chat'); await s.ask('And now something else for you?');
  assert.ok(said(l).includes('something else') && !said(s).includes('something else'));
});

on('files of the second PC come from the second PC', async (s) => {
  const l = await two(s);
  writeFileSync(join(s.root, 'home/Documents/same.txt'), 'from the first'); writeFileSync(join(l.root, 'home/Documents/same.txt'), 'from the laptop');
  await s.tap('Files'); await s.title('Files'); await s.tap('Open my files'); await s.see('My folder');
  await s.page.getByRole('button', { name: /^Documents/ }).tap(); await s.page.getByRole('button', { name: /^same\.txt/ }).tap();
  const [d] = await Promise.all([s.page.waitForEvent('download'), s.tap('Download')]);
  assert.equal(new URL(d.url()).host, LAPTOP);
  assert.equal(readFileSync(await d.path(), 'utf8'), 'from the laptop');
  // Upload to the laptop lies on the laptop alone.
  await s.page.locator('input[type=file]').first().setInputFiles({ name: 'up.txt', mimeType: 'text/plain', buffer: Buffer.from('to the laptop') });
  for (let i = 0; i < 50 && !existsSync(join(l.root, 'home/Documents/up.txt')); i++) await sleep(100);
  assert.equal(readFileSync(join(l.root, 'home/Documents/up.txt'), 'utf8'), 'to the laptop'); assert.ok(!existsSync(join(s.root, 'home/Documents/up.txt')));
});

on('both screens live next to each other, and a tap works on one alone', async (s) => {
  const l = await two(s);
  await s.tap('Screen'); await s.title('Screen'); await s.tap('See your PCs together'); await s.title('Your PCs');
  for (const n of [ONE, TWO]) { await s.page.getByRole('region', { name: n }).getByRole('button', { name: 'Open' }).tap(); await s.page.getByRole('region', { name: n }).getByText('Live', { exact: true }).waitFor(); }
  // Both show a picture at the same time.
  const lit = () => s.page.evaluate(() => [...document.querySelectorAll('.tile canvas')].map((c) => { const d = c.getContext('2d').getImageData(c.width / 4, c.height / 4, 60, 60).data; return d.some((v, i) => i % 4 !== 3 && v > 0); }));
  for (let i = 0; i < 40 && !(await lit()).every(Boolean); i++) await sleep(150);
  assert.deepEqual(await lit(), [true, true]); assert.deepEqual([s.lines.size, l.lines.size], [1, 1]);
  await fits(s, 'the wall'); await shot(s, 'pc-wall');
  await s.page.getByRole('button', { name: `Work on ${TWO}` }).tap();
  await s.page.getByText(TWO).first().waitFor(); await s.page.getByRole('toolbar', { name: 'Screen tools' }).waitFor(); await sleep(800);
  await shot(s, 'pc-glass');
  const before = s.did().length;
  await s.page.getByRole('application').tap({ position: { x: 190, y: 420 } }); await sleep(600);
  assert.ok(l.did().some((d) => /down|press|button/i.test(d)), l.did().slice(-5).join()); assert.equal(s.did().length, before);
  // Closing it leads back to both, and they are live again.
  await s.tap('Close the screen'); await s.title('Your PCs');
  for (const n of [ONE, TWO]) await s.page.getByRole('region', { name: n }).getByText('Live', { exact: true }).waitFor();
  // One PC goes off: the other one goes on.
  l.offline = true; for (const x of l.sockets) x.destroy();
  await s.page.getByRole('region', { name: TWO }).getByText('Joining…').waitFor(); await s.page.getByRole('region', { name: ONE }).getByText('Live', { exact: true }).waitFor();
  l.offline = false; await s.page.getByRole('region', { name: TWO }).getByText('Live', { exact: true }).waitFor({ timeout: 20_000 });
  await s.tap('Back'); await s.title('Screen');
}, { page: /WebSocket|ERR_/ });

on('one PC is off: the page says so, and the other one works', async (s) => {
  const l = await two(s); await s.ready();
  l.offline = true; for (const x of l.sockets) x.destroy();
  await s.page.reload(); await s.title(`Can’t reach ${TWO}`); await fits(s, 'one is off'); await shot(s, 'pc-off');
  await which(s, ONE).tap(); await s.title('Chat'); await s.tap('PC'); await s.see('61°C'); await s.see('Off, or it does not answer this phone');
  // Now the first PC is off, the one that the app comes from. The app still opens, and the laptop works.
  l.offline = false; s.setOffline(true);
  await s.page.reload(); await s.title(`Can’t reach ${ONE}`); await which(s, TWO).tap(); await s.title('Chat'); await s.tap('PC'); await s.title(TWO); await s.see('61°C');
  // Even locked, he gets into the laptop without the first PC.
  await s.tap('Lock'); await s.title(TWO); await s.tap('Unlock'); await s.title(TWO); await s.see('61°C');
  // The list is changed while the first PC is off. It hears of it later.
  await s.tap(`Remove ${TWO} from the list`); await s.tap('Take it off');
  await s.title('Can’t reach the PC'); s.setOffline(false); await s.tap('Try again'); await s.title('My PC');
  for (let i = 0; i < 40 && JSON.parse(readFileSync(join(s.root, 'private/pcs.json'), 'utf8')).length; i++) await sleep(100);
  assert.deepEqual(JSON.parse(readFileSync(join(s.root, 'private/pcs.json'), 'utf8')), []);
}, { page: /ERR_|WebSocket/ });

on('wrong names and codes add nothing and say why', async (s) => {
  const l = await s.another(); s.pcs['nobody.tail1234.ts.net'] = { offline: true }; await s.addPhone(); const code = l.atPc('new-code');
  await add(s, code, 'evil.example.com'); await s.see('That is no PC of your private network.');
  await s.page.getByLabel('Name of the PC').fill('evil.tail9999.ts.net'); await s.tap('Add it'); await s.see('That is no PC of your private network.');
  await s.page.getByLabel('Name of the PC').fill('pc'); await s.tap('Add it'); await s.see('That PC is on your list already.');
  await s.page.getByLabel('Name of the PC').fill('nobody'); await s.tap('Add it'); await s.see(/That PC cannot be reached/);
  await s.page.getByLabel('Name of the PC').fill('laptop'); await s.page.getByLabel('Its setup code').fill('AAAA-BBBB-CCCC'); await s.tap('Add it'); await s.see(/code/i);
  assert.ok(!existsSync(join(l.root, 'private/phone.json'))); assert.equal(await s.page.getByRole('navigation', { name: 'Your PCs' }).count(), 0);
  // His face says no: nothing is added. Then it says yes.
  await s.setFace(false); await s.page.getByLabel('Its setup code').fill(code); await s.tap('Add it'); await s.see(/cancelled or took too long/); assert.ok(!existsSync(join(l.root, 'private/phone.json')));
  await s.setFace(true); await s.tap('Add it'); await which(s, TWO).waitFor();
}, { page: /ERR_|CORS|Access-Control/ });

on('other websites and other PCs get nothing from the second PC', async (s) => {
  const l = await two(s);
  // From a page of the first PC the browser may read the laptop. From any other address it may not, whatever it asks.
  const { request } = await import('node:http');
  const ask = (headers, method = 'GET', path = '/api/state') => new Promise((r) => { const q = request({ host: '127.0.0.1', port: l.port, path, method, headers: { host: LAPTOP, 'x-forwarded-for': '100.101.102.103', 'x-forwarded-proto': 'https', 'tailscale-user-login': 'owner@example.com', ...headers } }, (a) => { a.resume(); r([a.statusCode, a.headers['access-control-allow-origin'] ?? null]); }); q.end(); });
  assert.deepEqual(await ask({ origin: `https://${HOST}`, 'sec-fetch-site': 'same-site' }), [200, `https://${HOST}`]);
  assert.deepEqual(await ask({ origin: `https://${HOST}`, 'access-control-request-method': 'POST' }, 'OPTIONS', '/api/chats'), [204, `https://${HOST}`]);
  for (const origin of ['https://evil.example.com', 'https://third.tail1234.ts.net', `http://${HOST}`, `https://${HOST}.evil.com`, `https://${HOST}:444`, 'null', `https://a.b.tail1234.ts.net`, `https://${HOST}, https://evil.example.com`]) {
    for (const [method, path] of [['OPTIONS', '/api/chats'], ['POST', '/api/chats']]) assert.deepEqual(await ask({ origin, 'content-type': 'application/json' }, method, path), [404, null], `${method} ${origin}`);
    assert.equal((await ask({ origin, 'sec-fetch-site': 'cross-site' }))[0], 404, origin);
    assert.equal((await ask({ origin }))[1], null, origin);
  }
  assert.equal(await l.knock(NEW_PHONE), 404);
  // The first PC does not let the laptop's address in: the phone was added with the first one.
  assert.match(events(l), /another website/);
}, { faults: /./ });

// Only Chrome's engine lets a test deliver an alert.
if (ENGINE === 'chromium') on('an alert of the second PC names it and opens it', async (s) => {
  const l = await two(s); await which(s, ONE).tap(); await s.title(ONE);
  const r = await s.page.evaluate(async (host) => { const x = await navigator.serviceWorker.register('/sw.js', { scope: `/at/${host}/` }); const w = x.active ?? x.waiting ?? x.installing; if (w.state !== 'activated') await new Promise((d) => w.addEventListener('statechange', () => w.state === 'activated' && d())); return x.scope; }, LAPTOP);
  assert.equal(r, `https://${HOST}/at/${LAPTOP}/`);
  await s.context.grantPermissions(['notifications'], { origin: `https://${HOST}` });
  const all = []; s.cdp.on('ServiceWorker.workerRegistrationUpdated', (e) => all.push(...e.registrations)); await s.cdp.send('ServiceWorker.enable'); await sleep(500);
  const reg = all.find((x) => x.scopeURL.includes('/at/'));
  await s.cdp.send('ServiceWorker.deliverPushMessage', { origin: `https://${HOST}`, registrationId: reg.registrationId, data: 'Something waits for your yes.' }); await sleep(600);
  const shown = await s.page.evaluate(async (h) => (await (await navigator.serviceWorker.getRegistration(`/at/${h}/`)).getNotifications()).map((n) => n.title), LAPTOP);
  assert.deepEqual(shown, ['PC Remote, laptop']);
  // What the helper says when it is tapped.
  const w = s.context.serviceWorkers().find((x) => x.url().endsWith('/sw.js'));
  assert.ok(w); await s.page.evaluate((h) => navigator.serviceWorker.dispatchEvent(new MessageEvent('message', { data: { at: h } })), LAPTOP);
  await s.title('Chat'); assert.equal(await which(s, TWO).getAttribute('aria-current'), 'true');
  void l;
});
