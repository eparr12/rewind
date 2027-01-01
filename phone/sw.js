// The phone app's service worker. It keeps the app's own files on the phone, so the app opens with no signal, and
// answers for them and for the pictures from what's saved (ADR-0023). app.js saves catalog.json and the pictures.

// The first eight hex digits of a SHA-256 over the files below, one after another. A phone looks for a new version only
// by whether this file has changed, so a change to any of those has to change it too: the phone app's tests fail, and
// give the right stamp, when this one is stale.
const stamp = '430ca56e';

const files = [
  'index.html',
  'app.css',
  'app.js',
  'catalog.js',
  '98.css',
  'ms_sans_serif.woff2',
  'ms_sans_serif_bold.woff2',
  'tmdb-logo.svg',
  'manifest.json',
  'icon-180.png',
  'icon-192.png',
  'icon-512.png',
];

// One cache for each version of the app. app.js's own caches have other names.
const appCaches = 'rewind-app-';
const thisApp = appCaches + stamp;

self.addEventListener('install', event => event.waitUntil(save()));
self.addEventListener('activate', event => event.waitUntil(takeOver()));

self.addEventListener('fetch', event => {
  if (!event.request.url.endsWith('/catalog.json')) {
    event.respondWith(answer(event.request));
  }
});

// app.js asks which version is running, for About.
self.addEventListener('message', event => event.source.postMessage(stamp));

// 'reload' goes past the browser's own cache. Without it, a new version could save the old app.js and keep it for good,
// since the NAS sends no Cache-Control and the browser then decides how long a file stays fresh.
async function save() {
  const cache = await caches.open(thisApp);
  await cache.addAll(files.map(file => new Request(file, { cache: 'reload' })));
  await self.skipWaiting();
}

async function takeOver() {
  const names = await caches.keys();
  await Promise.all(names
    .filter(name => name.startsWith(appCaches) && name !== thisApp)
    .map(name => caches.delete(name)));
  await self.clients.claim();
}

// What's saved, then the NAS. A folder's address means its index.html, as it does on the NAS.
async function answer(request) {
  const file = new URL(request.url).pathname.endsWith('/') ? 'index.html' : request;
  const app = await caches.open(thisApp);
  return await app.match(file) ?? await caches.match(request) ?? await fetch(request);
}
