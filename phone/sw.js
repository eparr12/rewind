// The phone app's service worker. It keeps the app's own files on the phone, so the app opens with no signal, and
// answers for them and for the pictures from what's saved (ADR-0023). app.js saves catalog.json and the pictures.

// The first eight hex digits of a SHA-256 over the files below, one after another. A phone looks for a new version only
// by whether this file has changed, so a change to any of those has to change it too: the phone app's tests fail, and
// give the right stamp, when this one is stale. A phone checks the files it's sent against it too, in save().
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

// Saves this version only when the files that came make its stamp (ADR-0024). On the NAS, a power cut can leave one of
// them empty, and a Close Out that stopped partway leaves some from another version. Once saved, they'd stay for good:
// the next Close Out puts them right on the NAS, but this file stays the same, so the phone would never fetch them
// again. When this throws, nothing is saved, the phone goes on with the version it has, and the browser tries again at
// the next opening.
//
// 'reload' goes past the browser's own cache. Without it, a new version could get the old app.js from there, since the
// NAS sends no Cache-Control and the browser then decides how long a file stays fresh.
async function save() {
  const answers = await Promise.all(files.map(file => fetch(file, { cache: 'reload' })));
  const bodies = await Promise.all(answers.map(answer => answer.clone().arrayBuffer()));
  if (await stampOf(bodies) !== stamp) {
    throw new Error(`The files on the NAS aren't the ones version ${stamp} was made from.`);
  }

  const cache = await caches.open(thisApp);
  await Promise.all(files.map((file, i) => cache.put(file, answers[i])));
  await self.skipWaiting();
}

async function stampOf(bodies) {
  const hash = [...new Uint8Array(await crypto.subtle.digest('SHA-256', await new Blob(bodies).arrayBuffer()))]
    .map(byte => byte.toString(16).padStart(2, '0'))
    .join('');
  return hash.slice(0, 8);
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
