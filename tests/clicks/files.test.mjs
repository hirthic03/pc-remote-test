// Files between the PC and the phone, as he does it with his fingers: every kind of phone, whole files only, and what happens when something breaks in the middle.
import { test, after } from 'node:test';
import assert from 'node:assert/strict';
import { createHash, randomBytes } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, readdirSync, rmSync, statSync, utimesSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { spawnSync } from 'node:child_process';
import { closeBrowser, sleep } from './stage.mjs';
import { on as make } from './on.mjs';
const { on, shot, fits } = make(test);
after(closeBrowser);
const until = async (what, look, ms = 20_000) => { for (const end = Date.now() + ms; Date.now() < end; await sleep(80)) if (await look()) return; throw new Error(`Never came: ${what}`); };
const sum = (b) => createHash('sha256').update(b).digest('hex');
const LOST = { page: /ERR_|Failed to fetch|NetworkError/ };

async function openFiles(s, page = 'Files') {
  s.allowAdmin(); await s.tap(page); await s.title('Files'); await s.tap('Open my files'); await s.see('My folder');
}
const put = (s, name, what) => { const p = join(s.root, 'home', name); mkdirSync(join(p, '..'), { recursive: true }); writeFileSync(p, what); return p; };
const row = (s, name) => s.page.getByRole('listitem').filter({ has: s.page.getByText(name, { exact: true }) });
const tapRow = (s, name) => row(s, name).getByRole('button').first().tap();
/** A phone of a certain kind: what it can do, and whether the app stands on its Home Screen. */
const kind = (s, { iphone }) => s.context.addInitScript((i) => {
  if (i) {
    Object.defineProperty(navigator, 'userAgent', { get: () => 'Mozilla/5.0 (iPhone; CPU iPhone OS 18_7 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Mobile/15E148' });
    Object.defineProperty(navigator, 'standalone', { get: () => true });
  }
  window.shared = []; navigator.canShare = (d) => Array.isArray(d?.files) && d.files.length > 0;
  navigator.share = async ({ files }) => { if (!navigator.userActivation.isActive) throw new DOMException('no tap', 'NotAllowedError'); if (window.shareCancelled) throw new DOMException('no', 'AbortError'); const b = new Uint8Array(await files[0].arrayBuffer()), h = await crypto.subtle.digest('SHA-256', b); window.shared.push({ name: files[0].name, type: files[0].type, size: b.length, sum: Array.from(new Uint8Array(h), (x) => x.toString(16).padStart(2, '0')).join('') }); };
}, iphone);

on('Android: he finds a file, takes it, and gets exactly that file', async (s) => {
  const photo = randomBytes(5_300_000); put(s, 'Documents/Clinic/photo of the shop.jpg', photo); put(s, 'Documents/Clinic/மாலை offer (final).txt', 'Price: RM 12,480.00'); put(s, 'Documents/.env', 'only for him');
  await s.addPhone('chat'); await openFiles(s); await fits(s, 'places'); await shot(s, 'files-places');
  await tapRow(s, 'Documents'); await s.title('Documents'); await tapRow(s, 'Clinic'); await s.title('Clinic'); await fits(s, 'folder'); await shot(s, 'files-folder');
  await tapRow(s, 'photo of the shop.jpg'); await fits(s, 'choice');
  const [d] = await Promise.all([s.page.waitForEvent('download'), s.tap('Download')]);
  assert.equal(d.suggestedFilename(), 'photo of the shop.jpg'); assert.equal(sum(readFileSync(await d.path())), sum(photo));
  await s.see('It is in the downloads of your phone'); await fits(s, 'ready'); await shot(s, 'files-ready'); await s.tap('Done');
  await tapRow(s, 'மாலை offer (final).txt'); const [t] = await Promise.all([s.page.waitForEvent('download'), s.tap('Download')]); assert.equal(t.suggestedFilename(), 'மாலை offer (final).txt'); assert.equal(readFileSync(await t.path(), 'utf8'), 'Price: RM 12,480.00');
  // What the AI may never open is his own all the same.
  await s.page.getByRole('button', { name: 'Back' }).tap(); await s.title('Documents'); await tapRow(s, '.env'); const [e] = await Promise.all([s.page.waitForEvent('download'), s.tap('Download')]); assert.equal(readFileSync(await e.path(), 'utf8'), 'only for him');
});

on('iPhone: the file is loaded into the app and handed over, and the app is never stranded on a download page', async (s) => {
  const what = randomBytes(9_100_000); put(s, 'Documents/report.pdf', what); put(s, 'Documents/empty.txt', ''); await kind(s, { iphone: true });
  await s.addPhone('chat'); await openFiles(s); await tapRow(s, 'Documents'); let downloads = 0; s.page.on('download', () => downloads++);
  await tapRow(s, 'report.pdf'); await s.tap('Download'); await s.page.getByRole('button', { name: 'Save to this phone' }).waitFor(); await fits(s, 'iphone ready'); await shot(s, 'files-iphone');
  assert.match(await s.page.getByRole('link', { name: 'Download in Safari' }).getAttribute('href'), /^x-safari-https:\/\/pc\.tail1234\.ts\.net\/api\/take\/[0-9a-f]{64}\/report\.pdf$/);
  // He closes the sheet of the phone: nothing is lost, and he can tap again.
  await s.page.evaluate(() => { window.shareCancelled = true; }); await s.tap('Save to this phone'); await sleep(300); await s.page.evaluate(() => { window.shareCancelled = false; }); await s.tap('Save to this phone'); await s.see('report.pdf was handed over.');
  assert.deepEqual(await s.page.evaluate(() => window.shared), [{ name: 'report.pdf', type: 'application/pdf', size: what.length, sum: sum(what) }]);
  await tapRow(s, 'empty.txt'); await s.tap('Download'); await s.page.getByRole('link', { name: 'Download in Safari' }).waitFor(); assert.equal(await s.page.getByRole('button', { name: 'Save to this phone' }).count(), 0);
  assert.equal(downloads, 0); assert.equal(new URL(s.page.url()).pathname, '/');
});

on('iPhone: the line breaks in the middle, and the file still arrives whole. Stop really stops', async (s) => {
  const what = randomBytes(24_000_000); put(s, 'Documents/film.mov', what); await kind(s, { iphone: true });
  await s.addPhone('chat'); await openFiles(s); await tapRow(s, 'Documents'); await tapRow(s, 'film.mov');
  let pieces = 0; const count = () => { pieces = s.requests.filter((r) => r.path.startsWith('/api/take/')).length; return pieces; };
  await s.tap('Download'); await until('the first pieces', () => count() >= 2); s.setOffline(true); await sleep(2500); s.offline = false;
  await s.page.getByRole('button', { name: 'Save to this phone' }).waitFor({ timeout: 40_000 }); await s.tap('Save to this phone'); await s.see('film.mov was handed over.');
  assert.equal(await s.page.evaluate(() => window.shared[0].sum), sum(what));
  await tapRow(s, 'film.mov').catch(() => {}); if (await s.page.getByRole('button', { name: 'Download', exact: true }).count() === 0) await tapRow(s, 'film.mov');
  await s.tap('Download'); await s.page.getByRole('button', { name: 'Stop' }).tap(); await sleep(500); const now = count(); await sleep(1500); assert.ok(count() <= now + 1); assert.equal(await s.page.getByRole('button', { name: 'Save to this phone' }).count(), 0);
}, LOST);

on('the file changes, goes away or ends while it is fetched: never half a file and never a mixture', async (s) => {
  const p = put(s, 'Documents/book.xlsx', randomBytes(20_000_000)); await kind(s, { iphone: true });
  await s.addPhone('chat'); await openFiles(s); await tapRow(s, 'Documents'); await tapRow(s, 'book.xlsx'); await s.tap('Download');
  await until('the first piece', () => s.requests.some((r) => r.path.startsWith('/api/take/'))); writeFileSync(p, randomBytes(20_000_000)); utimesSync(p, new Date(), new Date(Date.now() + 60_000));
  await s.page.getByRole('alert').getByText(/line broke, or the file changed/).waitFor({ timeout: 80_000 }); assert.equal(await s.page.getByRole('button', { name: 'Save to this phone' }).count(), 0);
  rmSync(p); await tapRow(s, 'book.xlsx'); if (await s.page.getByRole('button', { name: 'Download', exact: true }).count() === 0) await tapRow(s, 'book.xlsx'); await s.tap('Download'); await s.page.getByRole('alert').getByText('That is not there any more.').waitFor();
}, { ...LOST, faults: /download broke off|changed on the PC/ });

on('a download with the phone’s own program: parts, a wrong part, an old address, somebody else', async (s) => {
  const what = randomBytes(3_000_000); const p = put(s, 'Documents/a.bin', what); await s.addPhone('chat'); await openFiles(s);
  const url = await s.page.evaluate(async (path) => (await (await fetch('/api/files/download', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ path }) })).json()).url, p);
  const { request } = await import('node:http');
  // Without any session, as the download program of a phone comes.
  const get = (headers = {}, path = url, method = 'GET') => new Promise((r, j) => { const q = request({ host: '127.0.0.1', port: s.port, path, method, headers: { host: 'pc.tail1234.ts.net', 'x-forwarded-proto': 'https', 'x-forwarded-for': s.from, 'tailscale-user-login': s.login, ...headers } }, (a) => { const b = []; a.on('data', (d) => b.push(d)); a.on('end', () => r({ code: a.statusCode, h: a.headers, body: Buffer.concat(b) })); a.on('error', j); }); q.on('error', j); q.end(); });
  const whole = await get(); assert.equal(whole.code, 200); assert.equal(sum(whole.body), sum(what)); assert.match(whole.h['content-disposition'], /^attachment/); assert.equal(whole.h['accept-ranges'], 'bytes');
  const mark = whole.h.etag, head = await get({}, url, 'HEAD'); assert.deepEqual([head.code, head.h['content-length'], head.body.length], [200, '3000000', 0]);
  const some = await get({ range: 'bytes=1000-1999' }); assert.deepEqual([some.code, some.h['content-range'], some.body.equals(what.subarray(1000, 2000))], [206, 'bytes 1000-1999/3000000', true]);
  const rest = await get({ range: 'bytes=2999000-', 'if-range': mark }); assert.ok(rest.code === 206 && rest.body.equals(what.subarray(2_999_000)));
  const other = await get({ range: 'bytes=2999000-', 'if-range': '"another"' }); assert.ok(other.code === 200 && other.body.length === what.length, 'another version: the whole file');
  const last = await get({ range: 'bytes=-10' }); assert.ok(last.body.equals(what.subarray(-10)));
  for (const range of ['bytes=3000000-', 'bytes=9-3', 'bytes=0-1,5-9', 'lines=1-2', 'bytes=x']) { const r = await get({ range }); assert.ok(r.code === 416 || r.code === 200 && r.body.length === what.length, `${range}: ${r.code}`); }
  assert.equal((await get({}, url.replace(/take\/./, (m) => m.slice(0, -1) + (m.at(-1) === '0' ? '1' : '0')))).code, 410); assert.equal((await get({ 'x-forwarded-for': '100.99.1.1' })).code, 404); assert.equal((await get({ 'tailscale-user-login': 'x@example.com' })).code, 404); assert.equal((await get({}, '/api/take/../chats')).code, 401);
  s.ahead(25); assert.equal((await get()).code, 410); s.ahead(0);
  // Without the face there is nothing at all.
  await s.page.evaluate(() => fetch('/api/live/stop', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{}' })); assert.equal((await get()).code, 410);
  assert.deepEqual(await s.page.evaluate(async () => { const r = await fetch('/api/files/places', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{}' }); return [r.status, (await r.json()).message]; }), [409, 'Open the PC first, with your face or finger.']);
  await tapRow(s, 'Documents').catch(() => {}); await s.page.getByRole('button', { name: 'Open my files' }).waitFor();
}, { page: /./ });

on('a folder and several files at once, as a zip', async (s) => {
  put(s, 'Documents/Clinic/a.txt', 'one'); put(s, 'Documents/Clinic/deep/b.txt', 'two'); put(s, 'Documents/c.txt', 'three'); put(s, 'Documents/d.txt', 'four');
  await s.addPhone('chat'); await openFiles(s); await tapRow(s, 'Documents'); await s.page.getByRole('button', { name: 'More for Clinic' }).tap(); await fits(s, 'folder choice'); await shot(s, 'files-more');
  const [z] = await Promise.all([s.page.waitForEvent('download'), s.tap('Download as zip')]); assert.equal(z.suggestedFilename(), 'Clinic.zip'); const list = (f) => spawnSync('unzip', ['-Z1', f], { encoding: 'utf8' }).stdout.trim().split('\n').sort(); assert.deepEqual(list(await z.path()), ['Clinic/a.txt', 'Clinic/deep/b.txt']); assert.match(spawnSync('unzip', ['-t', await z.path()], { encoding: 'utf8' }).stdout, /No errors detected/);
  await s.tap('Done'); await s.tap('Select'); await s.page.getByRole('checkbox', { name: 'Select c.txt' }).check(); await tapRow(s, 'd.txt').catch(() => {}); if (!await s.page.getByRole('checkbox', { name: 'Select d.txt' }).isChecked()) await s.page.getByRole('checkbox', { name: 'Select d.txt' }).check(); await fits(s, 'select'); await shot(s, 'files-select');
  const [y] = await Promise.all([s.page.waitForEvent('download'), s.tap('Download 2 as zip')]); assert.deepEqual(list(await y.path()), ['c.txt', 'd.txt']);
});

on('from the phone to the PC: a large file through a broken line, the same name again, and a full disk', async (s) => {
  mkdirSync(join(s.root, 'home/Documents'), { recursive: true }); const film = randomBytes(12_000_000); await s.addPhone('chat'); await openFiles(s); await tapRow(s, 'Documents'); await s.title('Documents');
  const pick = s.page.locator('input[type=file]'), here = join(s.root, 'home/Documents');
  await pick.setInputFiles({ name: 'IMG_1.mov', mimeType: 'video/quicktime', buffer: film });
  await until('it began', () => s.requests.some((r) => r.path.startsWith('/api/files/put/'))); s.setOffline(true); await sleep(1500); s.offline = false;
  await s.page.getByText('IMG_1.mov is on your PC.').waitFor({ timeout: 40_000 }); assert.equal(sum(readFileSync(join(here, 'IMG_1.mov'))), sum(film)); await shot(s, 'files-sent');
  await pick.setInputFiles([{ name: 'IMG_1.mov', mimeType: 'video/quicktime', buffer: Buffer.from('another') }, { name: 'a:b?.txt', mimeType: 'text/plain', buffer: Buffer.from('signs') }]);
  await s.see('a_b_.txt is on your PC.'); assert.equal(readFileSync(join(here, 'IMG_1 (2).mov'), 'utf8'), 'another'); assert.equal(sum(readFileSync(join(here, 'IMG_1.mov'))), sum(film)); assert.deepEqual(readdirSync(here).filter((n) => n.includes('from-phone')), []);
}, LOST);

on('new folder, new name, recycle bin: only with his taps, and nothing is overwritten', async (s) => {
  put(s, 'Documents/a.txt', 'A'); put(s, 'Documents/b.txt', 'B'); await s.addPhone('chat'); await openFiles(s); await tapRow(s, 'Documents'); const here = join(s.root, 'home/Documents');
  await s.tap('New folder'); await s.page.getByLabel('Name of the folder').fill('Bills 2027'); await fits(s, 'new folder'); await s.tap('Make it'); await s.see('The folder is made.'); assert.ok(statSync(join(here, 'Bills 2027')).isDirectory());
  await tapRow(s, 'a.txt'); await s.tap('Rename'); await s.page.getByLabel('New name').fill('b.txt'); await s.page.locator('form').getByRole('button', { name: 'Rename' }).tap(); await s.page.getByRole('alert').getByText('Something with that name is there already.').waitFor(); assert.equal(readFileSync(join(here, 'b.txt'), 'utf8'), 'B');
  await s.page.getByLabel('New name').fill('a new.txt'); await s.page.locator('form').getByRole('button', { name: 'Rename' }).tap(); await s.see('Renamed.'); assert.equal(readFileSync(join(here, 'a new.txt'), 'utf8'), 'A');
  await tapRow(s, 'b.txt'); await s.tap('Put in the recycle bin'); await s.see('b.txt is in the recycle bin of the PC.'); assert.ok(!existsSync(join(here, 'b.txt')) && readFileSync(join(s.root, 'bin/b.txt'), 'utf8') === 'B');
});

on('finding: in this folder, in all folders below, and in a folder with thousands of files', async (s) => {
  put(s, 'Documents/x/y/Offer Puan Aminah.docx', 'O'); put(s, 'Documents/other.txt', 'x'); mkdirSync(join(s.root, 'home/Documents/many')); for (let i = 0; i < 4100; i++) writeFileSync(join(s.root, 'home/Documents/many', `scan ${String(i).padStart(4, '0')}.pdf`), '');
  await s.addPhone('chat'); await openFiles(s); await tapRow(s, 'Documents'); await s.title('Documents'); await s.page.getByLabel('Find in this folder').fill('aminah'); await s.see('Nothing here has that in its name.'); await s.tap('Look in all folders below too'); await s.title('“aminah”'); await s.see('x › y'); await fits(s, 'found'); await shot(s, 'files-found');
  await tapRow(s, 'Offer Puan Aminah.docx'); const [d] = await Promise.all([s.page.waitForEvent('download'), s.tap('Download')]); assert.equal(readFileSync(await d.path(), 'utf8'), 'O');
  await s.page.getByRole('button', { name: 'Back' }).tap(); await s.title('Documents'); await tapRow(s, 'many'); await s.title('many'); await s.see('There are too many things in this folder'); const all = new Set(); void all;
  await s.page.getByLabel('Find in this folder').fill('4099'); await s.page.getByRole('button', { name: 'Find on the PC' }).tap(); await s.see('scan 4099.pdf');
});
