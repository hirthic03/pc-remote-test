// The live screen on the phone: seeing, tapping, dragging, scrolling, typing, permission windows, and everything that can go wrong with the line, the PC and the lock.
// The gateway, its helpers, the pipes, the engine that packs the pictures and the page are the real ones. Only the desktop is a pretend one.
import { test, after } from 'node:test';
import assert from 'node:assert/strict';
import { closeBrowser, sleep, ENGINE } from './stage.mjs';
import { on as make } from './on.mjs';
const { on, shot, fits } = make(test);
after(closeBrowser);
const until = async (what, look, ms = 15_000) => { for (const end = Date.now() + ms; Date.now() < end; await sleep(80)) if (await look()) return; throw new Error(`Never came: ${what}`); };

/** Opens the screen with the face. */
async function open(s) {
  s.allowAdmin(); await s.tap('Screen'); await s.title('Screen'); await s.tap('Open the screen');
  await s.page.getByRole('application').waitFor(); await until('a picture', () => pixel(s, 1000, 1070).then((p) => p[2] > 0));
}
/** The colour at a point of the PC's screen, as the phone has drawn it. */
const pixel = (s, x, y) => s.page.evaluate(([px, py]) => { const c = document.querySelector('.surface canvas'); return c && c.width > px ? [...c.getContext('2d').getImageData(px, py, 1, 1).data] : [0, 0, 0, 0]; }, [x, y]);
const near = (a, b, d = 6) => a.slice(0, 3).every((v, i) => Math.abs(v - b[i]) <= d);
/** Where a point of the PC lies on the glass now. */
const glass = (s, x, y) => s.page.evaluate(([px, py]) => { const c = document.querySelector('.surface canvas'), m = new DOMMatrix(getComputedStyle(c).transform), p = m.transformPoint(new DOMPoint(px, py)); return [p.x, p.y]; }, [x, y]);
/** Fingers. Each step: how many milliseconds later, and where every finger is. An empty place means it is lifted. */
const fingers = (s, steps) => s.page.evaluate(async (all) => {
  const t = document.querySelector('.surface'), box = t.getBoundingClientRect(), here = new Map();
  const say = (type, id, [x, y]) => t.dispatchEvent(new PointerEvent(type, { bubbles: true, cancelable: true, pointerId: id, pointerType: 'touch', isPrimary: id === 1, clientX: box.left + x, clientY: box.top + y, button: 0, buttons: 1 }));
  for (const [wait, ...places] of all) {
    await new Promise((r) => setTimeout(r, wait));
    places.forEach((p, i) => { const id = i + 1; if (p && !here.has(id)) say('pointerdown', id, p); else if (p) say('pointermove', id, p); else if (here.has(id)) say('pointerup', id, here.get(id)); if (p) here.set(id, p); else here.delete(id); });
  }
}, steps);
const tapAt = async (s, x, y) => { const p = await glass(s, x, y); await fingers(s, [[0, p], [60, null]]); };
const GREEN = [30, 142, 62], GREY = [154, 160, 166];
const tool = (s, name) => s.page.getByRole('button', { name, exact: true }).tap();

on('he sees the PC to the last point and taps on it', async (s) => {
  await s.addPhone('chat'); await open(s);
  await fits(s, 'screen'); await shot(s, 'live');
  // Exact: what arrives is what the PC shows, without the small faults of a packed photo.
  await until('exact colours', async () => near(await pixel(s, 1000, 700), [27, 79, 114], 0) && near(await pixel(s, 160, 590), GREY, 0));
  assert.equal(await s.page.evaluate(() => { const c = document.querySelector('.surface canvas'); return `${c.width}x${c.height}`; }), '1920x1080');
  await tapAt(s, 230, 604); await until('the button is green', async () => near(await pixel(s, 160, 590), GREEN));
  assert.match(s.did().join('\n'), /button 0 down 2(29|30|31),60[345]\nbutton 0 up/);
  assert.equal(await s.page.locator('nav.tabs').count(), 0, 'the whole phone is the PC');
});

on('fingers do what a mouse does: right click, double click, drag, scroll, zoom', async (s) => {
  await s.addPhone('chat'); await open(s);
  const at = await glass(s, 960, 540);
  await fingers(s, [[0, at], [600, null]]); await until('a right click', () => s.did().some((l) => l.startsWith('button 1 down')));
  await fingers(s, [[0, at], [50, null], [90, [at[0] + 6, at[1] + 4]], [50, null]]);
  await until('a double click', () => s.did().filter((l) => l.startsWith('button 0 down')).length >= 2);
  const downs = s.did().filter((l) => l.startsWith('button 0 down')); assert.equal(downs.at(-1), downs.at(-2), 'both at the same point');
  // Hold, then pull: the box goes along.
  const [box, to] = [await glass(s, 980, 560), await glass(s, 1500, 800)];
  await fingers(s, [[0, box], [520, box], ...Array.from({ length: 12 }, (_, i) => [16, [box[0] + (to[0] - box[0]) * (i + 1) / 12, box[1] + (to[1] - box[1]) * (i + 1) / 12]]), [30, null]]);
  await until('the box was moved', async () => near(await pixel(s, 1500, 790), [244, 180, 0]) && near(await pixel(s, 920, 510), [27, 79, 114]));
  // One finger that slides turns the wheel, in the direction of the finger.
  const list = await glass(s, 1100, 200);
  await fingers(s, [[0, list], ...Array.from({ length: 10 }, (_, i) => [16, [list[0], list[1] - (i + 1) * 9]]), [20, null]]);
  await until('it scrolled down', () => s.did().some((l) => /^wheel 0 [1-9]/.test(l)));
  // Two fingers: larger. And a tap still hits what it shows.
  const size = async () => (await glass(s, 100, 0))[0] - (await glass(s, 0, 0))[0], before = await size();
  await fingers(s, [[0, [170, 300], [220, 300]], ...Array.from({ length: 12 }, (_, i) => [16, [170 - i * 9, 300], [220 + i * 9, 300]]), [20, null, null]]);
  await until('it is larger', async () => await size() > before * 2); await shot(s, 'live-zoomed');
  await tool(s, 'Whole picture'); await until('whole again', async () => Math.abs(await size() - before) < 0.5);
  // No button may stay down, whatever the fingers did.
  assert.equal(s.did().filter((l) => /^button \d down/.test(l)).length, s.did().filter((l) => /^button \d up/.test(l)).length);
});

on('mouse mode: the finger slides, the arrow moves, a tap clicks where the arrow is', async (s) => {
  await s.addPhone('chat'); await open(s); await s.page.getByRole('button', { name: /Change to mouse/ }).tap(); await s.see('Mouse: slide to move the arrow');
  const start = s.did().length;
  await fingers(s, [[0, [100, 400]], ...Array.from({ length: 20 }, (_, i) => [16, [100 + i * 6, 400]]), [20, null]]); await fingers(s, [[400, [300, 200]], [50, null]]);
  await until('a click', () => s.did().slice(start).some((l) => l.startsWith('button 0 down')));
  const [, x] = /down (\d+),/.exec(s.did().slice(start).find((l) => l.startsWith('button 0 down'))); assert.ok(Number(x) > 500, `the arrow went right: ${x}`);
  await fingers(s, [[500, [100, 300], [160, 300]], ...Array.from({ length: 10 }, (_, i) => [16, [100, 300 - i * 9], [160, 300 - i * 9]]), [20, null, null]]);
  await until('two fingers scroll', () => s.did().some((l) => l.startsWith('wheel')));
  await fingers(s, [[500, [100, 300], [160, 300]], [60, null, null]]); await until('two fingers tap: right click', () => s.did().some((l) => l.startsWith('button 1 down')));
});

on('typing: letters, other scripts, corrections, special keys and whole texts, and nothing of it is written down', async (s) => {
  await s.addPhone('chat'); await open(s); await tool(s, 'Keyboard');
  const field = s.page.getByRole('textbox', { name: 'Type on the PC' });
  await field.pressSequentially('Hemlig99!'); await until('it is typed', () => s.did().filter((l) => l === 'typed 1').length >= 9);
  // What the phone's keyboard does when it corrects a word: the old letters go, the new ones come.
  await field.evaluate((f) => { f.value = f.value.slice(0, -3) + '7 வணக்கம்'; f.dispatchEvent(new InputEvent('input', { bubbles: true })); });
  await until('the correction', () => s.did().filter((l) => l === 'key 8 down').length === 3);
  await field.press('Backspace'); await until('delete', () => s.did().filter((l) => l === 'key 8 down').length === 4);
  await tool(s, 'Special keys'); await fits(s, 'keys'); await shot(s, 'live-keys');
  await tool(s, 'Ctrl'); await tool(s, 'Alt'); await tool(s, 'Del');
  await until('three keys together', () => /key 17 down\nkey 18 down\nkey 46 down\nkey 46 up\nkey 18 up\nkey 17 up/.test(s.did().join('\n')));
  assert.equal(await s.page.getByRole('button', { name: 'Ctrl', exact: true }).getAttribute('aria-pressed'), 'false', 'held for one key only');
  await tool(s, 'F5'); await until('F5', () => s.did().includes('key 116 down'));
  await tool(s, 'More'); await fits(s, 'more'); await shot(s, 'live-more'); await tool(s, 'Send text to the PC');
  await s.page.getByLabel('Text for the PC').fill('A long letter from the phone.\nSecond line.'); await tool(s, 'Type it letter by letter'); await until('the letter', () => s.did().includes('typed 42'));
  await tool(s, 'More'); await tool(s, 'Send text to the PC'); await s.page.getByLabel('Text for the PC').fill('Pasted words'); await tool(s, 'Paste it there'); await until('pasted', () => /key 17 down\nkey 86 down/.test(s.did().join('\n')));
  const { spawnSync } = await import('node:child_process');
  const left = spawnSync('grep', ['-rlE', 'Hemlig|வணக்கம்|long letter|Pasted words', s.root], { encoding: 'utf8' }).stdout.trim();
  assert.equal(left, '', 'what was typed lies nowhere on the disk');
}, { quiet: true });

on('permission windows and the sign-in screen are there too, and the PC can be locked and opened again', async (s) => {
  await s.addPhone('chat'); await open(s);
  s.desk('secure'); await s.see('Windows asks for you: permission or sign-in'); await until('its button', async () => near(await pixel(s, 700, 660), [0, 103, 192])); await fits(s, 'secure'); await shot(s, 'live-secure');
  s.desk('secure', false); await until('back again', async () => near(await pixel(s, 1000, 700), [27, 79, 114]));
  await tool(s, 'More'); await tool(s, 'Lock the PC'); await s.see('Windows asks for you: permission or sign-in');
  await tool(s, 'Keyboard'); await s.page.getByRole('textbox', { name: 'Type on the PC' }).pressSequentially('pw'); await tool(s, 'Special keys'); await tool(s, 'Enter');
  await until('it is open again', async () => near(await pixel(s, 1000, 700), [27, 79, 114]));
  await tool(s, 'More'); await tool(s, 'Ctrl+Alt+Del'); await until('the service pressed it', () => s.did().filter((l) => l === 'lock').length === 2);
});

on('two monitors, a very large one, and a PC that changes its size', async (s) => {
  await s.addPhone('chat'); s.desk('two'); await open(s);
  await tool(s, 'More'); await tool(s, 'Screen 2'); await until('the second one', async () => near(await pixel(s, 1000, 900), [74, 35, 90]));
  // The mouse goes to the second monitor, not to the same place on the first.
  await tapAt(s, 640, 700); await until('a click over there', () => s.did().some((l) => /button 0 down 25(59|60|61),(699|700|701)/.test(l)));
  await tool(s, 'More'); await tool(s, 'Screen 1'); s.desk('size', '3840x2160');
  await until('4K', () => s.page.evaluate(() => document.querySelector('.surface canvas').width === 3840), 30_000); await until('exact', async () => near(await pixel(s, 3000, 1900), [27, 79, 114], 0), 30_000); await shot(s, 'live-4k');
  s.desk('size', '1280x720'); await until('small', () => s.page.evaluate(() => document.querySelector('.surface canvas').width === 1280)); await tapAt(s, 230, 604); await until('taps still hit', async () => near(await pixel(s, 160, 590), GREEN));
});

on('the line breaks, again and again: the picture comes back by itself and no key stays down', async (s) => {
  await s.addPhone('chat'); await open(s);
  const drag = await glass(s, 980, 560); await fingers(s, [[0, drag], [520, drag], [30, [drag[0] + 20, drag[1]]]]); await until('it drags', () => s.did().at(-1)?.startsWith('button 0 down'));
  for (const l of s.lines) l.socket.destroy();
  await s.page.evaluate(() => document.querySelector('.surface').dispatchEvent(new PointerEvent('pointerup', { bubbles: true, pointerId: 1, pointerType: 'touch', clientX: 200, clientY: 300 })));
  await until('the button was let go', () => s.did().some((l) => l.startsWith('button 0 up'))); assert.match(s.did().at(-1), /^left down:\s*$/);
  await s.see('The line broke. Joining again…'); await until('back', async () => await s.page.getByText('The line broke').count() === 0 && s.lines.size === 1);
  for (let i = 0; i < 4; i++) { for (const l of s.lines) l.socket.destroy(); await sleep(250); }
  // In a tunnel for a while.
  s.offline = true; for (const l of s.lines) l.socket.destroy(); for (const x of s.sockets) x.destroy(); await sleep(4000); s.offline = false;
  await until('back after the tunnel', () => s.lines.size === 1, 20_000);
  await tapAt(s, 230, 604); await until('and it works', async () => near(await pixel(s, 160, 590), GREEN));
}, { page: /WebSocket connection to .* failed|ERR_/ });

on('a slow line gets fewer pictures and never old ones', async (s) => {
  await s.addPhone('chat'); await open(s); s.desk('film'); s.slow = 250_000; await sleep(6000);
  const [line] = [...s.lines], had = line.down; await sleep(4000); assert.ok(line.down - had < 1_600_000, `${line.down - had} bytes in 4 seconds`);
  s.desk('film', false); const t = Date.now(); await tapAt(s, 230, 604); await until('the tap shows', async () => near(await pixel(s, 160, 590), GREEN, 40), 20_000); assert.ok(Date.now() - t < 12_000, `${Date.now() - t} ms`);
  s.slow = 0; await until('sharp again', async () => near(await pixel(s, 1000, 700), [27, 79, 114], 0), 30_000);
});

on('without his face nobody sees the screen, and with it only as long as he wants', async (s) => {
  await s.addPhone('chat'); await s.tap('Screen'); await s.see('Run "Allow admin" once at the PC.'); await fits(s, 'not allowed'); await shot(s, 'screen-off');
  await s.tap('Open the screen'); await s.page.getByRole('alert').waitFor(); assert.equal(s.lines.size, 0);
  s.allowAdmin(); await s.setFace(false); await s.tap('Open the screen'); await s.page.getByRole('alert').getByText('Face ID or fingerprint was cancelled').waitFor(); await s.setFace(true);
  // A page that asks for the line without having opened the PC.
  const ask = () => s.page.evaluate(() => new Promise((r) => { const w = new WebSocket(`wss://${location.host}/api/live/line`); w.onopen = () => r('open'); w.onerror = () => r('refused'); }));
  assert.equal(await ask(), 'refused');
  // A signature for something else, or for other words, opens nothing.
  const said = await s.page.evaluate(async () => { const post = async (p, b) => { const r = await fetch(`/api/${p}`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(b) }); return [r.status, await r.json()]; };
    const [, plan] = await post('live/plan', {}); const bad = await post('live/start', { plan: plan.plan, proof: { id: 'AA', rawId: 'AA', type: 'public-key', response: { authenticatorData: 'AA', clientDataJSON: 'AA', signature: 'AA', userHandle: null } } }); const again = await post('live/start', { plan: plan.plan, proof: {} }); const none = await post('live/start', {}); return [bad, again, none, await post('live/attention', {})]; });
  assert.deepEqual(said.map(([c]) => c), [409, 409, 400, 409]); assert.match(said[0][1].message, /signature is not right/); assert.match(said[1][1].message, /does not wait here any more/);
  s.desk('broken'); await s.tap('Open the screen'); await s.page.getByRole('alert').getByText('Windows did not start the live screen').waitFor(); s.desk('broken', false);
  await open(s);
  // Another website that tries to use the open PC gets nothing, and neither does another device or person.
  const from = async (headers) => { const { request } = await import('node:http'); return new Promise((r) => { const q = request({ host: '127.0.0.1', port: s.port, path: '/api/live/line', headers: { host: 'pc.tail1234.ts.net', connection: 'Upgrade', upgrade: 'websocket', 'sec-websocket-version': '13', 'sec-websocket-key': 'dGhlIHNhbXBsZSBub25jZQ==', 'x-forwarded-proto': 'https', 'x-forwarded-for': s.from, 'tailscale-user-login': s.login, origin: 'https://pc.tail1234.ts.net', cookie: s.cookie, ...headers } }, (a) => { r(a.statusCode); a.resume(); }); q.on('upgrade', (a, x) => { x.destroy(); r(101); }); q.end(); }); };
  s.cookie = (await s.context.cookies()).map((c) => `${c.name}=${c.value}`).join('; ');
  assert.deepEqual([await from({ origin: 'https://evil.example' }), await from({ origin: '' }), await from({ 'x-forwarded-for': '100.99.1.1' }), await from({ 'tailscale-user-login': 'else@example.com' }), await from({ cookie: '' })], [404, 404, 404, 404, 401]);
  await s.page.getByRole('button', { name: 'Close the screen' }).tap(); await s.title('Screen'); await s.see('The PC is open for this phone.'); await s.tap('Close the PC again'); await until('it is closed', async () => await ask() === 'refused');
}, { page: /handshake: Unexpected response code: 409|status of 4\d\d/ });

on('Lock on the phone, and the closed door, end the screen at once', async (s) => {
  await s.addPhone('chat'); await open(s); await s.page.getByRole('button', { name: 'Close the screen' }).tap(); await s.home(); await s.tap('Lock'); await s.title('PC Remote');
  await s.tap('Unlock'); await s.title('Chat'); await s.tap('Screen'); await s.title('Screen'); await sleep(500); assert.equal(await s.page.getByText('The PC is open for this phone.').count(), 0);
  await open(s); const { writeFileSync } = await import('node:fs'); const { join } = await import('node:path'); writeFileSync(join(s.root, 'private/closed.json'), '{}');
  await until('no line is left', () => s.lines.size === 0); await until('he is told', async () => await s.page.getByRole('application').count() === 0 || await s.page.getByText('The line broke').count() === 1);
}, { faults: /./ });

on('no picture for a while, and a helper that ends', async (s) => {
  await s.addPhone('chat'); await open(s); s.desk('none'); await s.see('The PC shows no picture just now'); await shot(s, 'live-none'); s.desk('none', false); await until('it is back', async () => await s.page.getByText('shows no picture').count() === 0);
  s.desk('patience'); await s.page.getByRole('button', { name: 'Close the screen' }).tap(); await tapOpen(s); await s.page.getByRole('button', { name: 'Close the screen' }).tap();
});
const tapOpen = async (s) => { await s.title('Screen'); await s.tap('Open the screen'); await s.page.getByRole('application').waitFor(); await sleep(600); };
void ENGINE;
