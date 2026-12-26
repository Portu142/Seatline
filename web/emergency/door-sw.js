/*
 * Takes the door's worker, and all that it saved, off every phone. It is not published from here: docs/deployment.md
 * ("Taking the offline door off the phones") says when and how.
 */
self.addEventListener('install', () => void self.skipWaiting())
self.addEventListener('activate', (event) => event.waitUntil(leave()))

async function leave() {
  for (const name of await caches.keys()) if (name.startsWith('seatline-door-')) await caches.delete(name)
  await self.registration.unregister()
}

// The open door page asks what is saved.
self.addEventListener('message', (event) => event.ports[0]?.postMessage({ page: false, reader: false }))
