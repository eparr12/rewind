// The phone app with no signal (Build Plan 7.3), and how a new version of it gets onto a phone.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { until } from './browser.js';
import { neverAnswer } from './nas.js';
import {
  comeOnline, dateIs, describeApp, drawnPictures, hasRows, isDrawn, rows, savedPictures, search, shown, statusBar,
  titles, untilSaved, version, visitOnce,
} from './setup.js';

describeApp('offline', setUp => {
  // The step's "Done when", for each way a NAS can be out of reach.
  for (const [way, loseTheNas] of [
    ['TheNasGone', nas => nas.unplug()],
    ['ANasThatNeverAnswers', nas => nas.instead.set('*', neverAnswer)],
  ]) {
    test(`Open_With${way}_ShowsEveryRowAndPicture`, async t => {
      const { nas, phone } = await setUp(t, [
        { title: 'Jaws', year: 1975, minutes: 124 },
        { title: 'Rocky II', year: 1979, minutes: 119 },
        { title: 'The Rock', year: null, rating: null, minutes: null, picture: null },
      ]);
      await visitLongAgo(phone, nas);
      loseTheNas(nas);

      const app = await phone.open(nas.address);

      await app.until('both pictures are drawn', drawnPictures, 2);
      assert.deepEqual(await app.run(rows), [
        ['Jaws', '1975 · PG · 124 min'],
        ['Rocky II', '1979 · PG · 119 min'],
        ['The Rock', ''],
      ]);
      assert.deepEqual(await statusBar(app), ['3 movies', 'Catalog: Thu, Dec 31']);
    });

    test(`Search_With${way}_FindsTheMovies`, async t => {
      const { nas, phone } = await setUp(t, [{ title: 'Jaws' }, { title: 'Rocky II' }, { title: 'The Rock' }]);
      await visitLongAgo(phone, nas);
      loseTheNas(nas);
      const app = await phone.open(nas.address);
      await app.until('the list', hasRows);

      await search(app, 'rock');

      assert.deepEqual(await titles(app), ['Rocky II', 'The Rock']);
      assert.deepEqual(await statusBar(app), ['2 of 3 movies', 'Catalog: Thu, Dec 31']);
    });
  }

  // A picture loads as it comes near the screen. On the first visit, the phone can be out of reach by then.
  test('Scroll_WithTheNasGoneSinceTheFirstVisit_DrawsThePictures', async t => {
    const { nas, phone } = await setUp(t, Array.from({ length: 60 }, (_, i) => ({ title: `Rocky ${i + 1}` })));
    const app = await phone.open(nas.address);
    await app.until('the app itself is saved', version);
    await until('every picture is saved', async () => (await app.run(savedPictures)).length === 60);
    await app.send('Network.setCacheDisabled', { cacheDisabled: true });
    nas.unplug();

    await app.run(() => { document.querySelector('#movies li:last-child').scrollIntoView(); });

    await app.until('the last picture is drawn', isDrawn, nas.catalog.movies.at(-1).thumb);
  });

  test('Open_OnAPhone_AsksTheBrowserToKeepWhatsSaved', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);

    const app = await phone.open(nas.address, {
      before: () => { navigator.storage.persist = () => { globalThis.asked = true; }; },
    });

    await app.until('it asks', () => globalThis.asked);
  });

  // On a slow phone with a long list, the new version can be there before the app gets round to its service worker.
  test('Open_WithANewVersionOnTheNas_RunsTheOldOneAndSavesTheNew', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    await visitOnce(phone, nas);
    const old = await nas.stamp();
    await nas.updateApp('app.js', text => `${text}\ndocument.title = 'The new version';\n`);

    const app = await phone.open(nas.address, { before: neverGetRoundToTheWorker });

    await app.until('only the new version is saved', isTheOnlyVersion, await nas.stamp());
    assert.equal(await app.until('the version', version), `Version ${old}`);
    assert.equal(await app.run(() => document.title), 'Rewind Video');
  });

  test('Open_AfterTheOneThatFoundANewVersion_RunsIt', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    await visitOnce(phone, nas);
    await nas.updateApp('app.js', text => `${text}\ndocument.title = 'The new version';\n`);
    const finder = await phone.open(nas.address);
    await finder.until('only the new version is saved', isTheOnlyVersion, await nas.stamp());
    await closeLongAgo(finder);
    nas.unplug();

    const app = await phone.open(nas.address);

    await app.until('the new version runs', () => document.title === 'The new version');
    assert.equal(await app.until('the version', version), `Version ${await nas.stamp()}`);
    assert.deepEqual(await titles(app), ['Jaws']);
  });

  // The browser looks for a new version only as the app opens, and this one was open already.
  test('Open_AfterACatalogTheOldVersionDidntKnow_ShowsItInTheNew', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    const old = await phone.open(nas.address);
    await untilSaved(old, nas);
    await nas.updateApp('app.js', text => text.replace('knownVersion = 1', 'knownVersion = 2'));
    await nas.closeOut([{ title: 'Jaws' }, { title: 'Rocky II' }], 2);
    await old.run(comeOnline);
    await old.until('only the new version is saved', isTheOnlyVersion, await nas.stamp());
    await old.close();

    const app = await phone.open(nas.address);

    await app.until('the new catalog', dateIs, 'Fri, Jan 1');
    assert.equal(await shown(app, '#needs-updating'), null);
  });
});

async function visitLongAgo(phone, nas) {
  const app = await phone.open(nas.address);
  await untilSaved(app, nas);
  await closeLongAgo(app);
}

// By the time the app opens again, the browser's own cache has nothing of it left. Otherwise that could answer for
// something the app never saved.
async function closeLongAgo(app) {
  await app.send('Network.clearBrowserCache');
  await app.close();
}

// These run in the page.

function neverGetRoundToTheWorker() {
  const never = new Promise(() => {});
  navigator.serviceWorker.register = () => never;
  Object.defineProperty(navigator.serviceWorker, 'ready', { value: never });
}

// Whether the app with this stamp is the only one this phone has saved.
async function isTheOnlyVersion(stamp) {
  const saved = (await caches.keys()).filter(name => name.startsWith('rewind-app-'));
  return saved.length === 1 && saved[0] === `rewind-app-${stamp}`;
}
