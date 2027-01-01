// The phone app's window: what it says, what a finger and the keyboard do in it, and whether it fits the phone.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { dateIs, describeApp, hasRows, offersTryAgain, search, shown, statusBar, titles, version } from './setup.js';

describeApp('window', setUp => {
  test('Open_WithAnEmptyCatalog_SaysSo', async t => {
    const { nas, phone } = await setUp(t, []);

    const app = await phone.open(nas.address);

    await app.until('the catalog', dateIs, 'Thu, Dec 31');
    assert.equal(await shown(app, '#message'), 'No movies in the catalog yet.');
    assert.deepEqual(await statusBar(app), ['0 movies', 'Catalog: Thu, Dec 31']);
  });

  test('Open_WithHtmlInATitle_ShowsItAsText', async t => {
    const title = '<b>Jaws</b><img src="x" onerror="document.title = \'It ran\'">';
    const { nas, phone } = await setUp(t, [{ title }]);

    const app = await phone.open(nas.address);

    await app.until('the list', hasRows);
    assert.deepEqual(await titles(app), [title]);
  });

  test('Search_WithNoMatch_SaysSo', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    const app = await phone.open(nas.address);
    await app.until('the list', hasRows);

    await search(app, ' titanic ');

    assert.equal(await shown(app, '#message'), 'No title we own has "titanic" in it.');
    assert.equal(await shown(app, '#count'), '0 of 1 movie');
    assert.equal(await app.run(offersTryAgain), false);
  });

  test('Search_WithNoMatchForTwoWords_SaysToTryFewer', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    const app = await phone.open(nas.address);
    await app.until('the list', hasRows);

    await search(app, 'jaws <b>two</b>');

    assert.equal(await shown(app, '#message'), 'No title we own has "jaws <b>two</b>" in it. Try fewer words.');
  });

  test('Search_FarDownTheList_StartsAtTheTop', async t => {
    const { nas, phone } = await setUp(t, Array.from({ length: 30 }, (_, i) => ({ title: `Rocky ${i + 1}` })));
    const app = await phone.open(nas.address);
    await app.until('the list', hasRows);
    await app.run(() => { document.getElementById('list').scrollTop = 500; });

    await search(app, 'rocky');

    assert.equal(await app.run(() => document.getElementById('list').scrollTop), 0);
  });

  test('Clear_WithSomethingTyped_ShowsEveryMovie', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }, { title: 'Rocky II' }]);
    const app = await phone.open(nas.address);
    await app.until('the list', hasRows);
    await search(app, 'rocky');

    await app.tap('#clear');

    assert.deepEqual(await titles(app), ['Jaws', 'Rocky II']);
    assert.equal(await shown(app, '#count'), '2 movies');
    assert.equal(await app.run(() => document.activeElement.id), 'typed'); // so the keyboard stays, for the next title
  });

  test('SearchKey_WhileTyping_OnlyPutsTheKeyboardAway', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    const app = await phone.open(nas.address);
    await app.until('the list', hasRows);
    await search(app, 'jaws');
    await app.run(() => { addEventListener('submit', event => { globalThis.stays = event.defaultPrevented; }); });

    await app.pressSearch();

    assert.ok(await app.run(() => globalThis.stays), 'the key opens the page afresh, with nothing typed');
    assert.notEqual(await app.run(() => document.activeElement.id), 'typed');
  });

  // As soon as a finger's on it, so the list can be scrolled. After a tap, the browser does that by itself.
  test('TouchingTheList_WhileTyping_PutsTheKeyboardAway', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    const app = await phone.open(nas.address);
    await app.until('the list', hasRows);
    await search(app, 'jaws');

    await app.touch('#list');

    assert.notEqual(await app.run(() => document.activeElement.id), 'typed');
  });

  test('About_OnItsButton_ShowsTmdbsCreditAndTheVersion', async t => {
    const { nas, phone } = await setUp(t);
    const app = await phone.open(nas.address);
    await app.until('the version', version);

    await app.tap('#about-button');

    const text = await shown(app, '#about');
    assert.match(text,
      /This product uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB\./);
    assert.match(text, new RegExp(`Version ${await nas.stamp()}`));
    await app.until('TMDB\'s logo is there', () => document.querySelector('#about img').naturalWidth > 0);
  });

  test('Ok_InAbout_ClosesIt', async t => {
    const { nas, phone } = await setUp(t);
    const app = await phone.open(nas.address);
    await app.until('Try Again', offersTryAgain);
    await app.tap('#about-button');

    await app.tap('#about button');

    assert.equal(await shown(app, '#about'), null);
  });

  for (const [width, height] of [[390, 844], [360, 720], [844, 390]]) {
    test(`Window_At${width}By${height}_FillsThePhone`, async t => {
      const movies = Array.from({ length: 30 }, (_, i) => ({ title: `Rocky ${i + 1}` }));
      const long = { title: 'Supercalifragilistic'.repeat(5), picture: null };
      const { nas, phone } = await setUp(t, [long, ...movies]);
      const app = await phone.open(nas.address);
      await app.resize(width, height);
      await app.until('the list', hasRows);

      assert.deepEqual(await app.run(windowBox), [0, 0, width, height]);
      assert.deepEqual(await app.run(overflows, 'html'), { down: false, sideways: false });
      assert.deepEqual(await app.run(overflows, '#list'), { down: true, sideways: false });
      assert.deepEqual(await app.run(pictureWidths), [48]);
    });

    test(`Buttons_At${width}By${height}_FitAFinger`, async t => {
      const { nas, phone } = await setUp(t);
      const app = await phone.open(nas.address);
      await app.resize(width, height);
      await app.until('Try Again', offersTryAgain);

      const inTheWindow = await app.run(touchAreas);
      await app.tap('#about-button');
      const inAbout = await app.run(touchAreas);

      assert.deepEqual(inTheWindow.map(area => area.name), ['About Rewind Video', 'typed', 'Clear', 'Try Again']);
      assert.deepEqual(inAbout.map(area => area.name), ['OK']);
      const tooSmall = [...inTheWindow, ...inAbout].filter(area => area.width < 44 || area.height < 44);
      assert.deepEqual(tooSmall, []);
    });
  }

  test('Window_BetweenAClockAndAHomeBar_CoversNeither', async t => {
    const { nas, phone } = await setUp(t);
    const app = await phone.open(nas.address);
    await app.until('Try Again', offersTryAgain);

    const insets = { top: 47, right: 20, bottom: 34, left: 10 };
    await app.send('Emulation.setSafeAreaInsetsOverride', { insets });

    assert.deepEqual(await app.run(windowBox), [10, 47, 390 - 10 - 20, 844 - 47 - 34]);
  });

  // Safari zooms the page in on a text box whose text is smaller than this.
  test('Text_InTheWindowAndAbout_IsAtLeast16Pixels', async t => {
    const { nas, phone } = await setUp(t, [{ title: 'Jaws' }]);
    const app = await phone.open(nas.address);
    await app.until('the list', hasRows);
    await app.tap('#about-button');

    const sizes = await app.run(() => [...document.querySelectorAll('body *')]
      .filter(element => element.checkVisibility())
      .map(element => parseFloat(getComputedStyle(element).fontSize)));

    assert.ok(Math.min(...sizes) >= 16, `the smallest is ${Math.min(...sizes)} px`);
  });
});

// These run in the page.

function windowBox() {
  const { x, y, width, height } = document.querySelector('.app').getBoundingClientRect();
  return [x, y, width, height];
}

function pictureWidths() {
  return [...new Set([...document.querySelectorAll('.picture')].map(picture => picture.offsetWidth))];
}

// Which ways there's more in an element than it has room for.
function overflows(selector) {
  const { scrollHeight, clientHeight, scrollWidth, clientWidth } = document.querySelector(selector);
  return { down: scrollHeight > clientHeight, sideways: scrollWidth > clientWidth };
}

// How much of the screen counts as a touch on each button and text box, through its middle. One that's off the screen
// or behind a dialog takes none, so it isn't here.
function touchAreas() {
  return [...document.querySelectorAll('button, input')].flatMap(element => {
    const box = element.getBoundingClientRect();
    const reach = (stepX, stepY) => {
      let pixels = 0;
      while (document.elementFromPoint(
        box.x + box.width / 2 + stepX * pixels, box.y + box.height / 2 + stepY * pixels) === element) {
        pixels++;
      }
      return pixels;
    };
    const width = reach(-1, 0) + reach(1, 0) - 1; // the middle counts once
    const height = reach(0, -1) + reach(0, 1) - 1;
    return width > 0 ? [{ name: element.ariaLabel ?? (element.textContent || element.id), width, height }] : [];
  });
}
