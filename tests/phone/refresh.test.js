// How the phone app gets a newer catalog from the NAS, and its pictures, and what it does when either doesn't come.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { until } from './browser.js';
import { neverAnswer } from './nas.js';
import {
  comeOnline, dateIs, describeApp, drawnPictures, hasRows, isDrawn, offersTryAgain, refreshTwice, savedPictures, search,
  shown, statusBar, titles, untilSaved, version, visitOnce,
} from './setup.js';

describeApp('refresh', setUp => {
  test('Open_AfterACloseOut_ShowsTheNewCatalog', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    await visitOnce(phone, nas);
    await nas.closeOut([{ title: 'Jaws' }, { title: 'Rocky II' }]);

    const app = await phone.open(nas.address);

    await app.until('the new catalog', dateIs, 'Fri, Jan 1');
    assert.deepEqual(await titles(app), ['Jaws', 'Rocky II']);
  });

  test('ComingIntoView_AfterACloseOut_ShowsTheNewCatalog', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    const app = await phone.open(nas.address);
    await untilSaved(app, nas);
    const other = await phone.open('about:blank');
    await app.until('the other page hides the app', () => document.visibilityState === 'hidden');
    await nas.closeOut([{ title: 'Jaws' }, { title: 'Rocky II' }]);

    await other.close();

    await app.until('the new catalog', dateIs, 'Fri, Jan 1');
    assert.deepEqual(await titles(app), ['Jaws', 'Rocky II']);
    await refreshTwice(app, nas);
    assert.equal(nas.timesAskedFor('/catalog.json'), 4); // as it opened, as it came back, and refreshTwice's
  });

  test('ComingOnline_AfterACloseOut_ShowsTheNewCatalog', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    const app = await phone.open(nas.address);
    await untilSaved(app, nas);
    await app.setOnline(false);
    await nas.closeOut([{ title: 'Jaws' }, { title: 'Rocky II' }]);

    await app.setOnline(true);

    await app.until('the new catalog', dateIs, 'Fri, Jan 1');
    assert.deepEqual(await titles(app), ['Jaws', 'Rocky II']);
  });

  test('Refresh_WithTheSameCatalog_LeavesTheListAlone', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    const app = await phone.open(nas.address);
    await untilSaved(app, nas);
    await app.run(() => { globalThis.drawn = [...document.querySelectorAll('#movies li, #movies img')]; });

    await refreshTwice(app, nas);

    assert.deepEqual(await app.run(() => globalThis.drawn.map(element => element.isConnected)), [true, true]);
  });

  test('Refresh_WithTheSameCatalog_AsksForNothingElse', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }, { title: 'The Rock', picture: null }]);
    const app = await phone.open(nas.address);
    await untilSaved(app, nas);
    nas.asked.length = 0;

    await refreshTwice(app, nas);

    assert.deepEqual(nas.asked, ['/catalog.json', '/catalog.json']);
  });

  // Even while the new pictures are still on their way.
  test('Refresh_WithSomethingTyped_KeepsTheSearch', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }, { title: 'Rocky II' }]);
    const app = await phone.open(nas.address);
    await untilSaved(app, nas);
    await search(app, 'rocky');
    await nas.closeOut([{ title: 'Jaws' }, { title: 'Rocky II' }, { title: 'Rocky III' }]);
    nas.instead.set(`/${nas.catalog.movies[2].thumb}`, neverAnswer);

    await app.run(comeOnline);

    await app.until('the new catalog', dateIs, 'Fri, Jan 1');
    assert.deepEqual(await titles(app), ['Rocky II', 'Rocky III']);
  });

  test('Refresh_WithAReplacedPicture_ShowsTheNewOneAndDropsTheOld', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws', picture: 'the old poster' }]);
    await visitOnce(phone, nas);
    await nas.closeOut([{ title: 'Jaws', picture: 'the new poster' }]);

    const app = await phone.open(nas.address);

    await app.until('the new picture is drawn', isDrawn, nas.catalog.movies[0].thumb);
    assert.deepEqual(await app.run(savedPictures), [nas.catalog.movies[0].thumb]);
  });

  test('Refresh_WithARetiredMovie_DropsItsPicture', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }, { title: 'Rocky II' }]);
    await visitOnce(phone, nas);
    await nas.closeOut([{ title: 'Jaws' }]);
    const app = await phone.open(nas.address);

    await refreshTwice(app, nas);

    assert.deepEqual(await app.run(savedPictures), [nas.catalog.movies[0].thumb]);
  });

  test('Refresh_WithAMovieThatCameBack_SavesItsPictureAgain', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }, { title: 'Rocky II' }]);
    const app = await phone.open(nas.address);
    await untilSaved(app, nas);
    await nas.closeOut([{ title: 'Jaws' }]);
    await refreshTwice(app, nas);
    await nas.closeOut([{ title: 'Jaws' }, { title: 'Rocky II' }]);

    await refreshTwice(app, nas);

    assert.deepEqual(await app.run(savedPictures), nas.catalog.movies.map(movie => movie.thumb));
  });

  test('Refresh_WithAPictureTheNasDoesntHave_ShowsTheOthers', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }, { title: 'Rocky II' }, { title: 'The Rock' }]);
    const [jaws, rocky, rock] = nas.catalog.movies;
    await nas.remove(rocky.thumb);

    const app = await phone.open(nas.address);

    await app.until('the last picture is drawn', isDrawn, rock.thumb);
    assert.deepEqual(await app.run(savedPictures), [jaws.thumb, rock.thumb]);
    assert.deepEqual(await titles(app), ['Jaws', 'Rocky II', 'The Rock']);
  });

  // ADR-0020: a power cut can leave an empty file on the NAS under the right name, until the next Close Out mends it.
  test('Refresh_OnceAnEmptyPictureIsMended_ShowsIt', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    const { thumb } = nas.catalog.movies[0];
    await nas.write(thumb, '');
    await nas.age();
    const app = await phone.open(nas.address);
    await refreshTwice(app, nas);
    assert.deepEqual(await app.run(savedPictures), []);
    await nas.closeOut([{ title: 'Jaws' }]);

    await app.run(comeOnline);

    await app.until('the picture is drawn', isDrawn, thumb);
  });

  test('Refresh_AfterTheNasWentAwayPartway_GetsTheRest', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }, { title: 'Rocky II' }, { title: 'The Rock' }]);
    const [jaws, rocky, rock] = nas.catalog.movies;
    nas.instead.set(`/${rocky.thumb}`, request => request.socket.destroy());
    const app = await phone.open(nas.address);
    await refreshTwice(app, nas);
    assert.deepEqual(await app.run(savedPictures), [jaws.thumb]);
    assert.equal(nas.timesAskedFor(`/${rock.thumb}`), 0);
    nas.instead.clear();

    await app.run(comeOnline);

    await app.until('every picture is drawn', drawnPictures, 3);
  });

  test('Open_WithThePicturesStillToCome_ShowsTheTitlesAndGrayBoxes', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }, { title: 'Rocky II' }]);
    nas.instead.set(`/${nas.catalog.movies[0].thumb}`, neverAnswer);
    const first = await phone.open(nas.address);
    await first.until('the app itself is saved', version);
    await until('the NAS is asked for a picture', () => nas.timesAskedFor(`/${nas.catalog.movies[0].thumb}`) > 0);
    nas.instead.set('*', neverAnswer);

    const app = await phone.open(nas.address);

    await app.until('the list', hasRows);
    assert.deepEqual(await titles(app), ['Jaws', 'Rocky II']);
    assert.equal(await app.run(() => document.querySelectorAll('#movies img').length), 0);
  });

  // Each answer brings a new catalog, and nothing is wrong with it apart from what the name says.
  for (const [answer, spoil] of [
    ['AVersionItDoesntKnow', (nas, movies) => nas.closeOut(movies, 2)],
    ['HalfACatalog', async (nas, movies) => {
      await nas.closeOut(movies);
      const whole = JSON.stringify(nas.catalog);
      await nas.write('catalog.json', whole.slice(0, whole.length / 2));
    }],
    ['A500', async (nas, movies) => {
      await nas.closeOut(movies);
      nas.instead.set('/catalog.json', (_, response) => response.writeHead(500).end(JSON.stringify(nas.catalog)));
    }],
  ]) {
    test(`Refresh_With${answer}_KeepsTheSavedCatalog`, async t => {
      const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
      await visitOnce(phone, nas);
      await spoil(nas, [{ title: 'Jaws' }, { title: 'Rocky II' }]);
      const app = await phone.open(nas.address);

      await refreshTwice(app, nas);

      assert.deepEqual(await titles(app), ['Jaws']);
      assert.deepEqual(await statusBar(app), ['1 movie', 'Catalog: Thu, Dec 31']);
    });
  }

  test('Refresh_WithAVersionItDoesntKnow_SaysToOpenItAgain', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    const app = await phone.open(nas.address);
    await untilSaved(app, nas);
    assert.equal(await shown(app, '#needs-updating'), null);
    await nas.closeOut([{ title: 'Jaws' }], 2);

    await refreshTwice(app, nas);

    assert.equal(await shown(app, '#needs-updating'), 'This app needs updating. Close it, then open it again.');
  });

  test('Open_WithOnlyAVersionItDoesntKnow_SaysToOpenItAgain', async t => {
    const { nas, phone } = await setUp(t);
    await nas.closeOut([{ title: 'Jaws' }], 2);

    const app = await phone.open(nas.address);

    await until('it says so', () => shown(app, '#needs-updating'));
    assert.equal(await shown(app, '#message'), null);
    assert.equal(await app.run(offersTryAgain), false);
  });

  test('Open_WithASavedCatalogItCantRead_GetsAnother', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    const first = await phone.open(nas.address);
    await untilSaved(first, nas);
    await first.run(() => caches.open('rewind-catalog').then(saved => saved.put('catalog.json', new Response('{"mo'))));
    await first.close();

    const app = await phone.open(nas.address);

    await app.until('the list', hasRows);
    assert.deepEqual(await titles(app), ['Jaws']);
    assert.equal(phone.errors.splice(0).length, 1); // which the browser logs
  });

  test('Open_ForTheFirstTime_SaysItsGettingTheCatalog', async t => {
    const { nas, phone } = await setUp(t);
    nas.instead.set('/catalog.json', neverAnswer);

    const app = await phone.open(nas.address);

    await until('the NAS is asked', () => nas.timesAskedFor('/catalog.json') > 0);
    assert.equal(await shown(app, '#message'), 'Getting the catalog...');
    assert.equal(await app.run(offersTryAgain), false);
  });

  test('Open_WithNoCatalogAnywhere_SaysToCheckTailscale', async t => {
    const { nas, phone } = await setUp(t);

    const app = await phone.open(nas.address);

    await app.until('Try Again', offersTryAgain);
    assert.equal(await shown(app, '#message'),
      'There\'s no catalog on this phone yet. Check that Tailscale is on, then try again.');
    assert.deepEqual(await statusBar(app), ['', '']);
  });

  test('TryAgain_OnceTheresACatalog_ShowsIt', async t => {
    const { nas, phone } = await setUp(t);
    const app = await phone.open(nas.address);
    await app.until('Try Again', offersTryAgain);
    await nas.closeOut([{ title: 'Jaws' }]);

    await app.tap('#try-again');

    await app.until('the list', hasRows);
    assert.deepEqual(await titles(app), ['Jaws']);
    assert.equal(await shown(app, '#message'), null);
  });

  test('Refresh_WithNoAnswerIn15Seconds_GivesUp', async t => {
    const { nas, phone } = await setUp(t);
    nas.instead.set('/catalog.json', neverAnswer);
    const app = await phone.open(nas.address, { before: holdTimeLimits });
    await until('the NAS is asked', () => nas.timesAskedFor('/catalog.json') > 0);
    assert.deepEqual(await app.run(() => globalThis.limits.map(limit => limit.milliseconds)), [15_000]);

    await app.run(passTheLastLimit);

    await app.until('Try Again', offersTryAgain);
  });

  test('Refresh_AskedForWhileAnotherWaits_AsksOnceMoreAfterwards', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    await visitOnce(phone, nas);
    nas.asked.length = 0;
    nas.instead.set('/catalog.json', neverAnswer);
    const app = await phone.open(nas.address, { before: holdTimeLimits });
    await until('the NAS is asked', () => nas.timesAskedFor('/catalog.json') > 0);
    await app.run(comeOnline);
    await app.run(comeOnline);
    nas.instead.clear();
    await nas.closeOut([{ title: 'Jaws' }, { title: 'Rocky II' }]);

    await app.run(passTheLastLimit);

    await app.until('the new catalog', dateIs, 'Fri, Jan 1');
    await refreshTwice(app, nas);
    assert.equal(nas.timesAskedFor('/catalog.json'), 4); // the one that waited, the one after it, and refreshTwice's
  });
});

// These run in the page.

// Stands in for AbortSignal.timeout, so a test can let a time limit pass without waiting for it (TEST-4).
function holdTimeLimits() {
  globalThis.limits = [];
  AbortSignal.timeout = milliseconds => {
    const controller = new AbortController();
    const pass = () => controller.abort(new DOMException('Time is up.', 'TimeoutError'));
    globalThis.limits.push({ milliseconds, pass });
    return controller.signal;
  };
}

function passTheLastLimit() {
  globalThis.limits.at(-1).pass();
}
