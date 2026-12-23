// A new phone takes over: the old one shows a code, the new one makes its own key, and the old one says yes with its face.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, writeFileSync, existsSync } from 'node:fs';
import { join } from 'node:path';
import { on as make } from './on.mjs';
import { HOST, LAPTOP, PHONE, NEW_PHONE, sleep } from './stage.mjs';

const { on, shot, fits } = make(test);
const phoneOf = (s) => JSON.parse(readFileSync(join(s.root, 'private/phone.json'), 'utf8'));
const note = (s, more = []) => writeFileSync(join(s.root, 'inbox/tailnet.json'), JSON.stringify({ readAt: new Date().toISOString(), devices: [
  { id: 'old', name: 'old-iphone', os: 'iOS', addresses: [PHONE], dns: 'old-iphone.tail1234.ts.net', online: true }, { id: 'new', name: 'new-pixel', os: 'android', addresses: [NEW_PHONE, 'fd7a:115c:a1e0::9'], dns: 'new-pixel.tail1234.ts.net', online: true }, ...more] }));
/** What the camera of the new phone reads from the code on the old one. The picture itself is read, not the page. */
async function scan(s) {
  if (await s.page.getByRole('button', { name: 'Move to a new phone' }).count()) await s.tap('Move to a new phone');
  await s.title('Move to a new phone'); await s.tap('Show the code');
  await s.page.getByRole('img', { name: 'Code for the camera of the new phone' }).waitFor();
  const link = await s.page.evaluate(async () => {
    const svg = document.querySelector('.scan'), copy = svg.cloneNode(true); copy.setAttribute('xmlns', 'http://www.w3.org/2000/svg'); copy.setAttribute('width', '900'); copy.setAttribute('height', '900');
    const n = Number(svg.getAttribute('viewBox').split(' ')[2]);
    // Each square of the code, dark or light.
    const dark = new Set([...svg.querySelector('path').getAttribute('d').matchAll(/M(\d+) (\d+)h1v1h-1z/g)].map((m) => `${m[1]},${m[2]}`));
    return { n, dark: [...dark] };
  });
  return read(link);
}
/** Reads a code of 25 to 177 squares: format, mask, order of the bits, blocks. Written for this test alone, so that a fault in the page's own code maker is seen. */
function read({ n, dark }) {
  const border = 3, size = n - 2 * border, on = new Set(dark), at = (x, y) => on.has(`${x + border},${y + border}`) ? 1 : 0, version = (size - 17) / 4;
  let format = 0; for (const [x, y] of [[0, 8], [1, 8], [2, 8], [3, 8], [4, 8], [5, 8], [7, 8], [8, 8], [8, 7], [8, 5], [8, 4], [8, 3], [8, 2], [8, 1], [8, 0]]) format = (format << 1) | at(x, y);
  format ^= 0x5412; const level = (format >> 13) & 3, mask = (format >> 10) & 7;
  assert.equal(level, 0, 'middle safety of the code');
  const centres = version === 1 ? [] : (() => { const c = Math.floor(version / 7) + 2, step = version === 32 ? 26 : Math.ceil((version * 4 + 4) / (c * 2 - 2)) * 2, r = [6]; for (let p = size - 7; r.length < c; p -= step) r.splice(1, 0, p); return r; })();
  const fixed = (x, y) => (x < 9 && y < 9) || (x >= size - 8 && y < 9) || (x < 9 && y >= size - 8) || x === 6 || y === 6 || (version >= 7 && ((x >= size - 11 && y < 6) || (y >= size - 11 && x < 6)))
    || centres.some((cy, i) => centres.some((cx, j) => !((i === 0 && j === 0) || (i === 0 && j === centres.length - 1) || (i === centres.length - 1 && j === 0)) && Math.abs(cx - x) <= 2 && Math.abs(cy - y) <= 2));
  const M = [(x, y) => (x + y) % 2, (x, y) => y % 2, (x) => x % 3, (x, y) => (x + y) % 3, (x, y) => (Math.floor(x / 3) + Math.floor(y / 2)) % 2, (x, y) => x * y % 2 + x * y % 3, (x, y) => (x * y % 2 + x * y % 3) % 2, (x, y) => ((x + y) % 2 + x * y % 3) % 2][mask];
  const bits = []; for (let right = size - 1, up = true; right >= 1; right -= 2, up = !up) { if (right === 6) right = 5; for (let v = 0; v < size; v++) for (const x of [right, right - 1]) { const y = up ? size - 1 - v : v; if (!fixed(x, y)) bits.push(at(x, y) ^ (M(x, y) === 0 ? 1 : 0)); } }
  const words = []; for (let i = 0; i + 8 <= bits.length; i += 8) words.push(parseInt(bits.slice(i, i + 8).join(''), 2));
  const ECC = [0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26][version], BLOCKS = [0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16][version];
  const short = Math.floor(words.length / BLOCKS), shorts = BLOCKS - words.length % BLOCKS, blocks = Array.from({ length: BLOCKS }, () => []);
  let k = 0; for (let i = 0; i < short - ECC + 1; i++) blocks.forEach((b, j) => { if (i < short - ECC || j >= shorts) b.push(words[k++]); });
  const data = blocks.flat().map((b) => b.toString(2).padStart(8, '0')).join('');
  assert.equal(data.slice(0, 4), '0100', 'bytes'); const wide = version < 10 ? 8 : 16, length = parseInt(data.slice(4, 4 + wide), 2);
  return Buffer.from(Array.from({ length }, (_, i) => parseInt(data.slice(4 + wide + i * 8, 12 + wide + i * 8), 2))).toString('utf8');
}

on('a new phone takes over in a minute, and the old one is out', async (s) => {
  note(s); await s.addPhone(); const old = phoneOf(s);
  const link = await scan(s); assert.match(link, new RegExp(`^https://${HOST}/#new=[\\w-]+$`));
  await fits(s, 'the code'); await shot(s, 'move-code');
  const n = await s.anotherPhone(NEW_PHONE, { userAgent: 'Mozilla/5.0 (Linux; Android 16; Pixel 10) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Mobile Safari/537.36' });
  await n.page.goto(link); await n.title('Take over your PCs'); await fits(n, 'new phone'); await shot(n, 'move-new');
  // Until the yes of the old phone nothing has changed.
  await n.tap('Make the key'); await n.see('Now tap “Yes, move it” on your old phone.'); assert.deepEqual(phoneOf(s), old);
  const code = await n.page.locator('.numbers .code').innerText(); assert.match(code, /^\d{4}$/);
  await s.see('“new-pixel” wants to take over.'); assert.equal(await s.page.locator('.ask .number').innerText(), code);
  await fits(s, 'the yes'); await shot(s, 'move-yes'); await shot(n, 'move-number'); await fits(n, 'the number');
  await s.tap('Yes, move it');
  await n.title('This is your phone now'); await s.title('Your new phone has taken over'); await shot(s, 'move-done'); await shot(n, 'move-here'); await fits(n, 'taken over');
  const now = phoneOf(s); assert.notEqual(now.credentialId, old.credentialId); assert.deepEqual([...now.addresses].sort(), [NEW_PHONE, 'fd7a:115c:a1e0::9'].sort());
  // The new one works.
  await n.tap('Open PC Remote'); await n.title('PC Remote'); await n.tap('Unlock'); await n.title('Chat'); assert.equal(new URL(n.page.url()).hash, '');
  await n.tap('PC'); await n.see('61°C'); await n.see('Android 16');
  // The old one does not get in any more, not even with its session of a minute ago.
  await sleep(6000); await s.title('Your new phone has taken over'); await s.tap('Back'); await s.title('The PC refused this phone'); await s.page.reload(); await s.title('The PC refused this phone'); assert.equal(await s.knock(PHONE), 404);
  // The code is used up.
  const third = await s.anotherPhone('100.101.102.111'); await third.page.goto(link).catch(() => {}); assert.equal(await s.knock('100.101.102.111'), 404);
}, { page: /ERR_|CORS policy|access control|Access-Control/, faults: /./ });

on('both PCs move with one code', async (s) => {
  const l = await s.another(); note(s, [{ id: 'l', name: 'laptop', os: 'windows', addresses: ['100.101.102.110'], dns: LAPTOP, online: true }]); note(l);
  await s.addPhone(); await s.tap('Add a PC or laptop'); await s.page.getByRole('button', { name: 'laptop, ready' }).waitFor({ timeout: 3000 }).catch(() => {});
  await s.page.getByLabel('Name of the PC').fill('laptop'); await s.page.getByLabel('Its setup code').fill(l.atPc('new-code')); await s.tap('Add it');
  await s.page.getByRole('navigation', { name: 'Your PCs' }).waitFor(); await s.see('61°C');
  const link = await scan(s), n = await s.anotherPhone(); await n.page.goto(link);
  await n.tap('Make the key for pc (1 of 2)'); await n.tap('Make the key for laptop (2 of 2)'); await n.see('Both phones must show the same number.');
  await shot(n, 'move-two'); await fits(n, 'two numbers');
  await fits(s, 'two yes'); await shot(s, 'move-two-yes');
  // He takes his time between the two. The first PC does not answer this phone any more by then.
  await s.page.getByRole('button', { name: 'Yes, move it' }).first().tap(); await s.see('Moved.'); await sleep(7000); await s.tap('Yes, move it'); await s.title('Your new phone has taken over');
  await n.title('This is your phone now'); await n.tap('Open PC Remote'); await n.tap('Unlock'); await n.title('Chat');
  // The list has come along, and the laptop opens with the new key.
  const nav = n.page.getByRole('navigation', { name: 'Your PCs' }); await nav.getByRole('button', { name: /laptop/ }).tap(); await n.tap('Unlock'); await n.title('Chat'); await n.tap('PC'); await n.see('61°C');
  for (const x of [s, l]) { assert.ok(phoneOf(x).addresses.includes(NEW_PHONE)); assert.equal(await x.knock(PHONE), 404); }
}, { page: /ERR_|CORS policy|access control|Access-Control/, faults: /./ });

on('a PC that was off is moved later, and the old phone can still do that', async (s) => {
  const l = await s.another(); note(s); note(l);
  await s.addPhone(); await s.tap('Add a PC or laptop'); await s.page.getByLabel('Name of the PC').fill('laptop'); await s.page.getByLabel('Its setup code').fill(l.atPc('new-code')); await s.tap('Add it');
  const nav = s.page.getByRole('navigation', { name: 'Your PCs' }); await nav.waitFor(); await s.see('61°C'); await s.ready();
  l.offline = true; for (const x of l.sockets) x.destroy(); await nav.getByRole('button', { name: /pc/ }).tap(); await s.see('61°C');
  let link = await scan(s); await s.see(/Not reached, so not moved: .*laptop/); await shot(s, 'move-one-off');
  const n = await s.anotherPhone(); await n.page.goto(link); await n.tap('Make the key'); await s.tap('Yes, move it'); await n.title('This is your phone now'); await n.tap('Open PC Remote'); await n.tap('Unlock'); await n.title('Chat');
  await s.tap('Back'); l.offline = false; await s.page.reload(); await nav.waitFor(); await nav.getByRole('button', { name: /laptop/ }).tap();
  await s.page.getByRole('button', { name: /^(Unlock|PC)$/ }).first().waitFor(); if (await s.page.getByRole('button', { name: 'Unlock' }).count()) await s.tap('Unlock');
  await s.tap('PC'); await s.see('61°C');
  link = await scan(s); await n.page.goto('about:blank'); await n.page.goto(link); await n.tap('Make the key'); await s.tap('Yes, move it'); await n.title('This is your phone now');
  await n.tap('Open PC Remote'); await n.page.getByRole('navigation', { name: 'Your PCs' }).getByRole('button', { name: /laptop/ }).tap(); await n.tap('Unlock'); await n.title('Chat');
}, { page: /ERR_|CORS policy|access control|Access-Control/, faults: /./ });

on('wrong, old and stolen codes get nothing', async (s) => {
  note(s); await s.addPhone(); const old = JSON.stringify(phoneOf(s));
  // Nobody asked for a move: a new phone does not even get the page.
  assert.equal(await s.knock(NEW_PHONE), 404);
  const link = await scan(s); assert.equal(await s.knock(NEW_PHONE), 200);
  const n = await s.anotherPhone();
  // While the way is open it gets the empty page and nothing of the PC.
  await n.open(); await n.title('Scan the code'); await shot(n, 'move-scan-first');
  for (const p of ['status', 'log', 'chats', 'live', 'pcs', 'move', 'alerts', 'brain']) assert.equal(await n.page.evaluate(async (x) => (await fetch(`/api/${x}`)).status, p), 404, p);
  for (const p of ['move/begin', 'move/plan', 'move/confirm', 'move/stop', 'sign-in/begin', 'setup/begin', 'chats', 'close', 'pcs']) assert.equal(await n.page.evaluate(async (x) => (await fetch(`/api/${x}`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: '{}' })).status, p), 404, p);
  // Broken links.
  for (const bad of ['', 'x', 'W10', btoa('[["a"]]').replace(/=+$/, ''), btoa('{"a":1}').replace(/=+$/, '')]) { await n.page.goto('about:blank'); await n.page.goto(`https://${HOST}/#new=${bad}`); await n.page.getByRole('heading', { level: 1 }).waitFor(); if (bad) await n.see('This link is not whole.'); }
  // A link with a wrong secret, five times. Then the way is shut, for the right code too.
  const wrong = `https://${HOST}/#new=${Buffer.from(JSON.stringify([[HOST, 'A'.repeat(22)]])).toString('base64url')}`;
  await n.page.goto('about:blank'); await n.page.goto(wrong); for (let i = 0; i < 4; i++) { await n.tap('Make the key'); await n.see('That code is wrong or too old.'); await sleep(200); }
  await n.tap('Make the key'); await sleep(500); assert.equal(await s.knock(NEW_PHONE), 404);
  await s.see('The ten minutes are over. Begin again.'); await shot(s, 'move-over');
  assert.equal(JSON.stringify(phoneOf(s)), old); void link;
}, { page: /ERR_|CORS policy|access control|Access-Control/, faults: /./ });

on('he says no, or his face says no, and everything stays as it was', async (s) => {
  note(s); await s.addPhone(); const old = JSON.stringify(phoneOf(s));
  let link = await scan(s); const n = await s.anotherPhone(); await n.page.goto(link); await n.tap('Make the key'); await s.see('wants to take over');
  await s.setFace(false); await s.tap('Yes, move it'); await s.see(/cancelled or took too long/); assert.equal(JSON.stringify(phoneOf(s)), old);
  await s.setFace(true); await s.tap('No, stop'); await n.see('or you said no'); assert.equal(JSON.stringify(phoneOf(s)), old); assert.equal(await s.knock(NEW_PHONE), 404);
  // The ten minutes run out while the new phone waits.
  link = await scan(s); await n.page.goto('about:blank'); await n.page.goto(link); await n.tap('Make the key'); await s.see('wants to take over');
  s.ahead(11); await n.see('The ten minutes are over'); assert.equal(JSON.stringify(phoneOf(s)), old);
}, { page: /ERR_|CORS policy|access control|Access-Control/, faults: /./ });

on('with administrator commands allowed the new phone can sign them too', async (s) => {
  note(s); await s.addPhone(); s.allowAdmin(); const pin = () => readFileSync(join(s.root, 'admin/phone.json'), 'utf8'); const before = pin();
  const link = await scan(s), n = await s.anotherPhone(); await n.page.goto(link); await n.tap('Make the key'); await s.tap('Yes, move it'); await n.title('This is your phone now');
  assert.notEqual(pin(), before); assert.equal(JSON.parse(pin()).phone.id ?? JSON.parse(pin()).phone.credentialId, phoneOf(s).credentialId);
  await n.tap('Open PC Remote'); await n.tap('Unlock'); await n.title('Chat');
  await n.tap('Screen'); await n.tap('Open the screen'); await n.page.getByRole('toolbar', { name: 'Screen tools' }).waitFor(); await shot(n, 'move-screen');
}, { page: /ERR_|CORS policy|access control|Access-Control/, faults: /./ });
