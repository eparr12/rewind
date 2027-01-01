// What the browser tests share: a browser for each file of them, a phone and a NAS for each test, and what a test looks
// for on the phone's screen.
import assert from 'node:assert/strict';
import { after, before, describe } from 'node:test';
import { Browser, findBrowser, until } from './browser.js';
import { Nas } from './nas.js';

const testsAtOnce = 2;

// Gives a file's tests a browser, and setUp, which gives each one a phone that has never seen the app and a NAS with
// some movies, or with no catalog yet. A test fails if the app throws anything. With no browser they're all skipped,
// but not on CI, or they could stop running there and nobody would know.
export function describeApp(name, defineTests) {
  const program = findBrowser();
  const onCi = process.env.CI !== undefined;
  const skip = program === null && !onCi ? 'There\'s no Chrome or Edge on this PC.' : false;

  describe(name, { skip, concurrency: testsAtOnce }, () => {
    let browser;

    before(async () => {
      assert.notEqual(program, null, 'There\'s no Chrome or Edge here, so nothing would test the phone app.');
      browser = await Browser.start(program);
    });

    after(() => browser?.stop());

    defineTests(async (t, movies) => {
      const phone = await browser.newPhone();
      t.after(() => phone.forget());
      const nas = await Nas.start(movies);
      t.after(() => nas.stop());
      t.after(() => assert.deepEqual(phone.errors, []));
      return { nas, phone };
    });
  });
}

// Waits until the phone has all it needs with no signal: the app's own files, and every picture.
export async function untilSaved(app, nas) {
  const pictures = nas.catalog.movies.filter(movie => movie.thumb !== null).length;
  await app.until('the app itself is saved', version);
  await app.until('every picture is drawn', drawnPictures, pictures);
}

export async function visitOnce(phone, nas) {
  const app = await phone.open(nas.address);
  await untilSaved(app, nas);
  await app.close();
}

// Asks the NAS twice more. There's only ever one request at a time, so once the second one gets there, the app has done
// all it does with the first, and with any before it.
export async function refreshTwice(app, nas) {
  for (const time of ['once more', 'and again']) {
    const before = nas.timesAskedFor('/catalog.json');
    await app.run(comeOnline);
    await until(`the NAS is asked ${time}`, () => nas.timesAskedFor('/catalog.json') > before);
  }
}

export async function search(app, text) {
  await app.tap('#typed');
  await app.type(text);
}

export async function titles(app) {
  return (await app.run(rows)).map(([title]) => title);
}

// What an element says, or null when it isn't on the screen.
export function shown(app, selector) {
  return app.run(selector => {
    const element = document.querySelector(selector);
    return element.checkVisibility() ? element.innerText : null;
  }, selector);
}

export async function statusBar(app) {
  return [await shown(app, '#count'), await shown(app, '#date')];
}

// The rest run in the page, through app.run or app.until.

export function rows() {
  return [...document.querySelectorAll('#movies li')]
    .filter(row => row.checkVisibility())
    .map(row => [...row.querySelectorAll('p')].map(line => line.textContent));
}

export function hasRows() {
  return document.querySelectorAll('#movies li').length > 0;
}

export function drawnPictures(count) {
  return [...document.querySelectorAll('#movies img')].filter(image => image.naturalWidth > 0).length === count;
}

export function isDrawn(picture) {
  return [...document.querySelectorAll('#movies img')]
    .some(image => image.naturalWidth > 0 && image.src.endsWith(`/${picture}`));
}

export async function savedPictures() {
  const saved = await (await caches.open('rewind-pictures')).keys();
  return saved.map(request => new URL(request.url).pathname.slice(1));
}

export function dateIs(day) {
  return document.getElementById('date').textContent === `Catalog: ${day}`;
}

export function version() {
  return document.getElementById('version').textContent || null;
}

export function offersTryAgain() {
  return document.getElementById('try-again').checkVisibility();
}

export function comeOnline() {
  window.dispatchEvent(new Event('online'));
}
