// Jarvis Alerts in the background: shows each notification, keeps the last 20 on the phone, and tells the server it arrived.
self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', e => e.waitUntil(clients.claim()));

async function keep(n) {
  const store = await caches.open('alerts');
  const old = await store.match('/kept').then(r => r ? r.json() : []);
  await store.put('/kept', new Response(JSON.stringify([n, ...old.filter(o => o.id !== n.id)].slice(0, 20))));
  for (const page of await clients.matchAll()) page.postMessage('new');
}

self.addEventListener('push', e => {
  let n;
  try { n = e.data.json(); } catch { n = { id: '', title: 'Jarvis', body: 'Something happened. Ask me what.', at: Date.now() / 1000 }; }
  e.waitUntil((async () => {
    await self.registration.showNotification(n.title, { body: n.body, tag: n.tag || n.id, icon: '/icon.png' });
    await keep(n).catch(() => {});
    // Only reaches the server while Tailscale is on; the notification itself doesn't need that.
    await fetch('/arrived', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ id: n.id }) }).catch(() => {});
  })());
});

self.addEventListener('notificationclick', e => {
  e.notification.close();
  e.waitUntil(clients.matchAll({ type: 'window' }).then(all => all.length ? all[0].focus() : clients.openWindow('/')));
});
