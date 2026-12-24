// Keeps the app's own shell, so that it can open and explain itself when the PC is off or the door is closed.
// Answers from the PC (everything under /api/) are never kept.
const SHELL = 'shell-2';
self.addEventListener('install', (e) => {
  self.skipWaiting();
  // The first visit already stores everything, so that a closed door right after the setup is explained too.
  e.waitUntil((async () => {
    const cache = await caches.open(SHELL);
    const page = await fetch('/');
    if (!page.ok) throw new Error('The shell is not available now.');
    const parts = (await page.clone().text()).match(/(?<=(?:src|href)=")\/[^"]+(?=")/g) ?? [];
    await cache.put('/', page);
    await cache.addAll(parts);
  })());
});
self.addEventListener('activate', (e) => e.waitUntil((async () => {
  for (const name of await caches.keys()) if (name !== SHELL) await caches.delete(name);
  await self.clients.claim();
})()));

const ending = (path) => path.slice(path.lastIndexOf('.'));
async function keep(cache, key, path, reply) {
  await cache.put(key, reply);
  if (!path.startsWith('/assets/')) return;
  // One script and one style sheet per version: the ones of an older version are dropped.
  for (const old of await cache.keys()) {
    const p = new URL(old.url).pathname;
    if (p.startsWith('/assets/') && p !== path && ending(p) === ending(path)) await cache.delete(old);
  }
}

self.addEventListener('fetch', (e) => {
  const url = new URL(e.request.url);
  if (e.request.method !== 'GET' || url.origin !== location.origin || url.pathname.startsWith('/api/')) return;
  e.respondWith((async () => {
    const cache = await caches.open(SHELL);
    const key = e.request.mode === 'navigate' ? '/' : url.pathname;
    let reply = null;
    try { reply = await fetch(e.request); } catch { /* The PC cannot be reached. */ }
    if (reply?.ok) {
      const copy = reply.clone();
      e.waitUntil(keep(cache, key, url.pathname, copy));
      return reply;
    }
    return (await cache.match(key)) ?? reply ?? Response.error();
  })());
});

// The alert itself says nothing about what waits. That is only shown inside the app, after Face ID or fingerprint.
// A helper with an address like /at/laptop.tail1234.ts.net/ belongs to another PC of the owner, and its alerts name that PC.
const pc = /\/at\/([a-z0-9.-]+)\/$/.exec(self.registration.scope)?.[1] ?? null;
self.addEventListener('push', (e) => {
  let text = 'Something waits for you.', tag = '';
  try { text = e.data?.text() || text; } catch { /* Then the general words. */ }
  // A reminder comes with a name of its own, so that two of them stand side by side.
  try { const own = JSON.parse(text); if (typeof own?.text === 'string') { text = own.text; tag = `-${String(own.tag).slice(0, 60)}`; } } catch { /* Plain words. */ }
  e.waitUntil(self.registration.showNotification(pc ? `PC Remote, ${pc.split('.')[0]}` : 'PC Remote', { body: text, tag: `pc-remote${pc ?? ''}${tag}`, renotify: true, icon: '/icon-192.png', badge: '/icon-192.png' }));
});
self.addEventListener('notificationclick', (e) => {
  e.notification.close();
  e.waitUntil((async () => {
    const at = pc ?? location.host;
    const open = (await self.clients.matchAll({ type: 'window', includeUncontrolled: true }))[0];
    if (open) { open.postMessage({ at }); await open.focus(); } else await self.clients.openWindow(`/#at=${at}`);
  })());
});
