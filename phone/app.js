// The phone app's window (ADR-0023). It opens on the catalog this phone has saved, then asks the NAS for a newer one
// and saves that, with its pictures. What needs no page is in catalog.js, and sw.js keeps the app's own files.
import { dayOf, factsOf, matches, searchable } from './catalog.js';

const catalogFile = 'catalog.json';
const knownVersion = 1; // of its format (catalog-json.md)
const answerLimit = 15_000; // milliseconds, for each file the NAS is asked for

// sw.js deletes the app's old files, and never these two.
const savedCatalog = await caches.open('rewind-catalog');
const savedPictures = await caches.open('rewind-pictures');

const typed = document.getElementById('typed');
const needsUpdating = document.getElementById('needs-updating');
const list = document.getElementById('list');
const movies = document.getElementById('movies');
const noMovies = document.getElementById('no-movies');
const message = document.getElementById('message');
const tryAgain = document.getElementById('try-again');
const count = document.getElementById('count');
const date = document.getElementById('date');
const about = document.getElementById('about');
const version = document.getElementById('version');

let catalog = null; // the one on the screen, or null while this phone has none
let rows = []; // one for each of its movies, in the file's order
let pictures = new Set(); // the address of each picture this phone has saved
let unknownVersion = false; // the NAS's catalog is in a format this app doesn't know
let asking = false;
let askAgain = false;

typed.addEventListener('input', search);
document.getElementById('clear').addEventListener('click', () => {
  typed.value = '';
  search();
  typed.focus();
});

// The keyboard's Search key puts the keyboard away, and so does touching the list. The search has run already.
document.getElementById('search').addEventListener('submit', event => {
  event.preventDefault();
  typed.blur();
});
list.addEventListener('pointerdown', () => typed.blur());

tryAgain.addEventListener('click', refresh);
document.getElementById('about-button').addEventListener('click', () => about.showModal());
askTheVersion();

// The saved catalog goes on the screen before anything asks for a newer one, so it can never take the newer one's
// place. Even a saved one that can't be read mustn't stop the asking, or this phone would never get another.
try {
  await showSaved();
} finally {
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible') {
      refresh();
    }
  });
  window.addEventListener('online', refresh);
  refresh();
  keepOnThisPhone();
}

async function showSaved() {
  pictures = new Set((await savedPictures.keys()).map(request => request.url));
  const saved = await savedCatalog.match(catalogFile);
  if (saved !== undefined) {
    show(await saved.json());
  }
}

// Asks the service worker which version of the app this is, for About. The one that served this page is asked before
// the list is drawn, since it can't answer once a newer version has taken its place. The first visit waits for one.
async function askTheVersion() {
  const { serviceWorker } = navigator;
  serviceWorker.addEventListener('message', event => {
    version.textContent = `Version ${event.data}`;
  });
  const worker = serviceWorker.controller ?? (await serviceWorker.ready).active;
  worker.postMessage('version');
}

// Has the service worker save the app's own files, and asks the browser to keep all that's saved, since it can be
// months between two thrift stores.
function keepOnThisPhone() {
  navigator.serviceWorker.register('sw.js');
  navigator.storage.persist();
}

// Asks the NAS for a newer catalog, one request at a time. When it's told to while it's already asking, such as when
// the phone comes back online while a request waits on a signal that's gone, it asks once more afterwards.
async function refresh() {
  if (asking) {
    askAgain = true;
    return;
  }

  asking = true;
  draw();
  try {
    do {
      askAgain = false;
      await askTheNas();
    } while (askAgain);
  } finally {
    asking = false;
    draw();
  }
}

// A new catalog is saved before its pictures, so the titles never wait for them.
async function askTheNas() {
  const newest = await fetchCatalog();
  if (newest === null) {
    return;
  }

  unknownVersion = newest.version !== knownVersion;
  if (unknownVersion) {
    // The NAS may have a newer app that knows it. The browser looks for one only as the app opens, so look now, or
    // closing it and opening it once wouldn't be enough.
    navigator.serviceWorker.ready.then(registration => registration.update());
    return;
  }

  if (newest.generatedAt !== catalog?.generatedAt) {
    await savedCatalog.put(catalogFile, new Response(JSON.stringify(newest)));
    show(newest);
  }
  await savePictures();
}

// Asks the NAS for a file. Without 'no-cache', the browser can go on using a copy of its own for days, since the NAS
// sends no Cache-Control.
function ask(address) {
  return fetch(address, { cache: 'no-cache', signal: AbortSignal.timeout(answerLimit) });
}

// The NAS's catalog, or null when no good one came: no answer in time, an error, or half a file.
async function fetchCatalog() {
  try {
    const response = await ask(catalogFile);
    return response.status === 200 ? await response.json() : null;
  } catch (error) {
    console.warn('No catalog came from the NAS.', error);
    return null;
  }
}

// Drops each saved picture the catalog no longer names, since TMDB lets nothing of theirs be kept for more than six
// months (ADR-0019), then saves each one it names that isn't here yet.
async function savePictures() {
  const named = new Set(rows.map(row => row.address));
  for (const address of [...pictures].filter(address => !named.has(address))) {
    await savedPictures.delete(address);
    pictures.delete(address);
  }

  try {
    for (const row of rows.filter(row => row.address !== null && !pictures.has(row.address))) {
      await savePicture(row);
    }
  } catch (error) {
    console.warn('The NAS stopped answering, so the other pictures wait for the next refresh.', error);
  }
}

// Saves a picture if what came is the whole of it, since a saved one is never asked for again. The answer for one the
// NAS doesn't have isn't, and nor is an empty file that a power cut left there (ADR-0020).
async function savePicture(row) {
  const response = await ask(row.address);
  const copy = response.clone();
  if (await isWhole(row.address, await response.arrayBuffer())) {
    await savedPictures.put(row.address, copy);
    pictures.add(row.address);
    showPicture(row);
  }
}

// A picture's name ends in the first eight hex digits of its bytes' SHA-256 (catalog-json.md).
async function isWhole(address, bytes) {
  const hash = [...new Uint8Array(await crypto.subtle.digest('SHA-256', bytes))]
    .map(byte => byte.toString(16).padStart(2, '0'))
    .join('');
  return address.endsWith(`-${hash.slice(0, 8)}.jpg`);
}

function show(newCatalog) {
  catalog = newCatalog;
  rows = catalog.movies.map(rowFor);
  movies.replaceChildren(...rows.map(row => row.element));
  date.textContent = `Catalog: ${dayOf(catalog.generatedAt)}`;
  draw();
}

function rowFor(movie) {
  const element = document.createElement('li');
  const picture = textIn('div', 'picture', ''); // a gray box, until there's a picture to put in it
  const words = document.createElement('div');
  words.append(textIn('p', 'movie-title', movie.title), textIn('p', 'movie-facts', factsOf(movie)));
  element.append(picture, words);

  const address = movie.thumb === null ? null : new URL(movie.thumb, document.baseURI).href;
  const row = { title: searchable(movie.title), element, picture, address };
  if (pictures.has(address)) {
    showPicture(row);
  }
  return row;
}

// Text only ever goes in as text, never as HTML (UI-10).
function textIn(tag, className, text) {
  const element = document.createElement(tag);
  element.className = className;
  element.textContent = text;
  return element;
}

function showPicture(row) {
  const image = document.createElement('img');
  image.loading = 'lazy'; // only those near the screen load, or the list would wait for hundreds of them
  image.src = row.address;
  image.alt = '';
  row.picture.replaceChildren(image);
}

function search() {
  draw();
  list.scrollTop = 0;
}

// Draws the movies that match what's typed, how many there are, and what there is to say when there are none.
function draw() {
  const wanted = searchable(typed.value);
  for (const row of rows) {
    row.element.hidden = !matches(row.title, wanted);
  }

  const found = rows.filter(row => !row.element.hidden).length;
  const all = rows.length === 1 ? '1 movie' : `${rows.length} movies`;
  if (catalog !== null) {
    count.textContent = wanted.words.length === 0 ? all : `${found} of ${all}`;
  }

  message.textContent = messageFor(found, wanted);
  noMovies.hidden = message.textContent === '';
  tryAgain.hidden = catalog !== null || asking;
  needsUpdating.hidden = !unknownVersion;
}

function messageFor(found, wanted) {
  if (catalog === null && asking) {
    return 'Getting the catalog...';
  }

  if (catalog === null) {
    return unknownVersion
      ? '' // the line above the list says what to do
      : 'There\'s no catalog on this phone yet. Check that Tailscale is on, then try again.';
  }

  if (rows.length === 0) {
    return 'No movies in the catalog yet.';
  }

  if (found > 0) {
    return '';
  }

  const none = `No title we own has "${typed.value.trim()}" in it.`;
  return wanted.words.length > 1 ? `${none} Try fewer words.` : none;
}
