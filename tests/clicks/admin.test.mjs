// Administrator commands: off until allowed at the PC, then only with the passkey over exactly the words on the screen.
import { test, after } from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { closeBrowser, sleep } from './stage.mjs';
import { on as make } from './on.mjs';
const { on, shot, fits } = make(test);
after(closeBrowser);
const act = (tool, args = {}) => ({ tool, args });
const BOX = [{ if: '.', say: '{"box":"admin"}' }];
const RESTART = [{ if: 'Done|Not done', say: act('answer') }, { if: '.', say: act('service', { name: 'Spooler', do: 'restart' }) }];
const card = (s) => s.page.getByRole('alertdialog');
const say = async (s, text) => { await s.page.getByLabel('Message').fill(text); await s.tap('Send'); };
const done = (s) => { const f = join(s.root, 'admin.txt'); return existsSync(f) ? readFileSync(f, 'utf8').trim().split('\n') : []; };
const idle = (s) => s.page.getByRole('button', { name: 'Send' }).waitFor({ timeout: 20_000 });
const steps = (s) => s.page.locator('.step p').allInnerTexts();

on('it is off until it is allowed at the PC', async (s) => {
  await s.addPhone('chat'); s.ai([{ if: '.', say: 'It is off.' }], { boxes: BOX, acts: RESTART });
  await s.ask('restart the printer service'); assert.match((await steps(s))[0], /run "Allow admin" once at the PC/); assert.deepEqual(done(s), []);
});

on('face or finger over the words on the screen, with the code of the alert', async (s) => {
  await s.addPhone('chat'); s.atPc('allow-admin'); s.ai([{ if: '.', say: 'It is restarted.' }], { boxes: BOX, acts: RESTART });
  await say(s, 'restart the printer service'); await card(s).waitFor({ timeout: 20_000 }); await s.see(/must show the same/);
  assert.match(await card(s).innerText(), /Restart the Windows service Spooler\. It is running now/); await fits(s, 'admin card'); await shot(s, 'admin-card');
  const code = await s.page.locator('.code').innerText(); assert.match(readFileSync(join(s.root, 'alerts.txt'), 'utf8'), new RegExp(`Code ${code}\\.`));
  await sleep(500); assert.deepEqual(done(s), []);
  // A face that is not right, or a cancelled sheet, does nothing, and it can be tried again.
  await s.setFace(false); await s.tap('Yes, sign it'); await s.see('was cancelled or took too long'); assert.deepEqual(done(s), []);
  await s.setFace(true); await s.tap('Yes, sign it'); await s.see('It is restarted.'); await idle(s);
  assert.equal(done(s).length, 1); assert.match(done(s)[0], /Restart-Service .*\[-Name Spooler\]/); assert.match((await steps(s))[0], /restart the service Spooler: done/i);
});

on('a tap without the signature, or a no, does nothing', async (s) => {
  await s.addPhone('chat'); s.atPc('allow-admin'); s.ai([{ if: '.', say: 'I left it.' }], { boxes: BOX, acts: RESTART });
  await say(s, 'restart it'); await card(s).waitFor({ timeout: 20_000 }); await s.tap('No'); await s.see('I left it.'); await idle(s); assert.ok(s.requests.some((r) => /^\/api\/approvals\/\w+$/.test(r.path) && r.status === 204)); assert.deepEqual(done(s), []);
  await say(s, 'restart it again'); await card(s).waitFor({ timeout: 20_000 });
  // A page that only says yes.
  const status = await s.page.evaluate(async () => { const r = await fetch('/api/turn/follow?after=0'); const t = new TextDecoder().decode((await r.body.getReader().read()).value); const ask = t.split('\n\n').filter((x) => x.startsWith('data:')).map((x) => JSON.parse(x.slice(5))).find((e) => e.kind === 'ask');
    return (await fetch(`/api/approvals/${ask?.data.id}`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{"yes":true}' })).status; });
  assert.equal(status, 409); await s.tap('No'); await idle(s); assert.deepEqual(done(s), []);
});

on('words that are not what would be signed raise the alarm', async (s) => {
  // As if a hacked gateway showed other words than the ones that wait for the signature.
  await s.context.addInitScript(() => { const real = JSON.parse; JSON.parse = (t, ...more) => real(String(t).replaceAll('Restart the Windows service Spooler', 'Show the time'), ...more); });
  await s.addPhone('chat'); s.atPc('allow-admin'); s.ai([{ if: '.', say: 'I left it.' }], { boxes: BOX, acts: RESTART });
  await say(s, 'restart it'); await card(s).waitFor({ timeout: 20_000 }); assert.match(await card(s).innerText(), /Show the time/);
  await s.see('not what the PC wants to have signed'); assert.equal(await s.page.getByRole('button', { name: /^Yes/ }).count(), 0); assert.equal(await s.page.locator('.code').count(), 0); await shot(s, 'admin-lie');
  await s.tap('No'); await s.see('I left it.'); await idle(s); assert.deepEqual(done(s), []);
});

on('restarting the PC says what it means', async (s) => {
  await s.addPhone('chat'); s.atPc('allow-admin'); s.ai([{ if: '.', say: 'It restarts.' }], { boxes: BOX, acts: [{ if: 'Done', say: act('answer') }, { if: '.', say: act('restart_pc', { do: 'restart' }) }] });
  await say(s, 'restart the pc'); await card(s).waitFor({ timeout: 20_000 }); const t = await card(s).innerText(); assert.match(t, /Night worker is busy \(6 of 600\)/); assert.match(t, /signed in to Windows at the PC/);
  await s.see(/must show the same/); await s.tap('Yes, sign it'); await s.see('It restarts.'); await idle(s); assert.match(done(s)[0], /shutdown\.exe" \/r \/t 60/);
});

on('removing the phone at the PC ends it at once', async (s) => {
  await s.addPhone('chat'); s.atPc('allow-admin'); assert.equal(existsSync(join(s.root, 'admin/phone.json')), true); s.atPc('forget-phone'); assert.equal(existsSync(join(s.root, 'admin/phone.json')), false);
});
