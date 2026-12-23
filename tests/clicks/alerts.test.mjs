// Alerts: the switch, and what the phone shows. Google's and Apple's own servers are not part of this test: the browser's address is a stand-in.
import { test, after } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { closeBrowser, sleep, ENGINE, HOST } from './stage.mjs';
import { on as make } from './on.mjs';
const { on, shot } = make(test);
after(closeBrowser);

const pretend = (s) => s.context.addInitScript(() => {
  const real = PushManager.prototype; let mine = null;
  const make = (key) => ({ endpoint: `https://fcm.googleapis.com/fcm/send/${key}`, getKey: (n) => { const a = new Uint8Array(n === 'auth' ? 16 : 65); if (n !== 'auth') a.set(Uint8Array.from(atob('BCVxsr7N/eNgVRqvHtD0zTZsEc6+VV+JvLexhqUzORcxaOzi6+AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4='), (c) => c.charCodeAt(0))); return a.buffer; }, unsubscribe: async () => { mine = null; localStorage.removeItem('push'); return true; } });
  real.getSubscription = async () => mine ?? (localStorage.getItem('push') ? (mine = make('kept')) : null);
  real.subscribe = async (o) => { if (new Uint8Array(o.applicationServerKey).length !== 65 || !o.userVisibleOnly) throw new Error('bad key'); localStorage.setItem('push', '1'); return (mine = make('new')); };
  Object.defineProperty(Notification, 'permission', { configurable: true, get: () => localStorage.getItem('allowed') ?? 'default' });
  Notification.requestPermission = async () => { localStorage.setItem('allowed', window.name === 'no' ? 'denied' : 'granted'); return Notification.permission; };
});

if (ENGINE === 'chromium') {
  on('the switch turns alerts on and off', async (s) => {
    await pretend(s); await s.addPhone(); await s.see('Off. The phone can tell you'); await shot(s, 'alerts');
    await s.tap('Turn on alerts');
    // The push service cannot be reached from the test, and the page says so instead of claiming success.
    await s.see(/alert service cannot be reached|alert service answered|do not take|does not take/);
    const kept = () => JSON.parse(readFileSync(join(s.root, 'private/push.json'), 'utf8'));
    await s.page.reload(); await s.home(); assert.ok(kept().privateKey);
    if (kept().endpoint) { await s.see('On. The phone is told'); await s.tap('Turn off alerts'); await s.see('Off. The phone can tell you'); assert.equal(kept().endpoint ?? null, null); }
  }, { faults: /push service answered/ });

  on('an alert shows only general words and opens the app', async (s) => {
    await s.context.grantPermissions(['notifications'], { origin: `https://${HOST}` }); await s.addPhone(); await s.ready();
    const versions = []; s.cdp.on('ServiceWorker.workerRegistrationUpdated', (e) => versions.push(...e.registrations)); await s.cdp.send('ServiceWorker.enable'); await sleep(500);
    await s.cdp.send('ServiceWorker.deliverPushMessage', { origin: `https://${HOST}`, registrationId: versions[0].registrationId, data: 'Something waits for your yes.' });
    let shown = []; for (let i = 0; i < 40 && shown.length === 0; i++) { await sleep(100); shown = await s.page.evaluate(async () => (await (await navigator.serviceWorker.ready).getNotifications()).map((n) => [n.title, n.body])); }
    assert.deepEqual(shown, [['PC Remote', 'Something waits for your yes.']]);
  });
}

on('without support the page says what to do', async (s) => {
  await s.context.addInitScript(() => { delete window.PushManager; }); await s.addPhone(); await s.see(/cannot show alerts|Home Screen first/);
});
