// The phone app with no signal (Build Plan 7.3), and how a new version of it gets onto a phone.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { until } from './browser.js';
import { neverAnswer } from './nas.js';
import {
  comeOnline, dateIs, describeApp, drawnPictures, hasRows, isDrawn, rows, savedPictures, search, shown, statusBar,
  titles, untilSaved, version, visitOnce,
} from './setup.js';

// What a new version of app.js ends with, which tells it from the old one.
const newTitle = `\ndocument.title = 'The new version';\n`;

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
    await nas.updateApp('app.js', text => text + newTitle);

    const app = await phone.open(nas.address, { before: neverGetRoundToTheWorker });

    await app.until('only the new version is saved', isTheOnlyVersion, await nas.stamp());
    assert.equal(await app.until('the version', version), `Version ${old}`);
    assert.equal(await app.run(() => document.title), 'Rewind Video');
  });

  test('Open_AfterTheOneThatFoundANewVersion_RunsIt', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    await visitOnce(phone, nas);
    await nas.updateApp('app.js', text => text + newTitle);
    const finder = await phone.open(nas.address);
    await finder.until('only the new version is saved', isTheOnlyVersion, await nas.stamp());
    await closeLongAgo(finder);
    nas.unplug();

    const app = await phone.open(nas.address);

    await app.until('the new version runs', () => document.title === 'The new version');
    assert.equal(await app.until('the version', version), `Version ${await nas.stamp()}`);
    assert.deepEqual(await titles(app), ['Jaws']);
  });

  // On the NAS, a power cut can leave one of a new version's files empty, or as it was before. Once saved, it would stay
  // on the phone for good (ADR-0024).
  for (const [spoiled, spoil] of [
    ['AnEmptyFile', () => ''],
    ['AnOldFile', text => text.replace(newTitle, '')],
  ]) {
    test(`Open_AfterANewVersionWith${spoiled}_RunsTheOldOne`, async t => {
      const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
      await visitOnce(phone, nas);
      const old = await nas.stamp();
      await nas.updateApp('app.js', text => text + newTitle);
      await nas.changeApp('app.js', spoil);
      await openLookAndClose(phone, nas);
      nas.unplug();

      const app = await phone.open(nas.address);

      await app.until('the list', hasRows);
      assert.equal(await app.until('the version', version), `Version ${old}`);
      assert.deepEqual(await app.run(savedVersions), [old]);
    });

    test(`Open_TheSecondTimeAfter${spoiled}IsMended_RunsTheNewVersion`, async t => {
      const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
      await visitOnce(phone, nas);
      await nas.updateApp('app.js', text => text + newTitle);
      const whole = await nas.changeApp('app.js', spoil);
      await openLookAndClose(phone, nas);
      await nas.changeApp('app.js', () => whole);
      await openLookAndClose(phone, nas);

      const app = await phone.open(nas.address);

      await app.until('the new version runs', () => document.title === 'The new version');
      assert.equal(await app.until('the version', version), `Version ${await nas.stamp()}`);
    });
  }

  // A Close Out that stopped partway left the new app.js there, and the old sw.js. The next one brings the new sw.js.
  test('FirstVisit_ToHalfANewVersion_SavesNothingUntilItsWhole', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    await nas.changeApp('app.js', text => text + newTitle);
    const first = await phone.open(nas.address);
    await first.run(lookForANewVersion);
    const savedAtFirst = await first.run(savedVersions);
    await first.close();
    await nas.updateApp('app.js', text => text);

    const next = await phone.open(nas.address);

    await next.until('the app itself is saved', version);
    assert.deepEqual([savedAtFirst, await next.run(savedVersions)], [[], [await nas.stamp()]]);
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

async function openLookAndClose(phone, nas) {
  const app = await phone.open(nas.address);
  await app.run(lookForANewVersion);
  await closeLongAgo(app);
}

// These run in the page.

// Has the browser look for a new version, and waits until it has saved the one it found, or given it up. It does both by
// itself as the app opens, but then nothing says when it's done.
async function lookForANewVersion() {
  const registration = await navigator.serviceWorker.register('sw.js');
  if (registration.active !== null) {
    await registration.update(); // on a first visit, registering it has looked already
  }

  const found = registration.installing;
  while (found !== null && found.state !== 'activated' && found.state !== 'redundant') {
    await new Promise(changed => { found.addEventListener('statechange', changed, { once: true }); });
  }
}

// The stamp of each version of the app this phone has saved.
async function savedVersions() {
  const prefix = 'rewind-app-';
  return (await caches.keys()).filter(name => name.startsWith(prefix)).map(name => name.slice(prefix.length));
}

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
