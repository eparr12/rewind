// Drives headless Chrome or Edge over its debugging protocol, with nothing from npm. Each Phone is a browser profile of
// its own, so what one test saves is never there for another. Opening an address is tapping the app's icon, and closing
// the page is swiping the app away.
import { spawn } from 'node:child_process';
import { existsSync } from 'node:fs';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { delimiter, join } from 'node:path';

const limit = 10_000; // milliseconds a test waits for what it expects, or for the browser to do something
const startLimit = 60_000; // and for the browser to start, which can take over 10 seconds on CI
const pollEvery = 10;
const timeZone = 'America/New_York'; // the phones', whatever this PC's is
const language = 'de-DE'; // the phones' too, since the app reads the same in any

// Chrome or Edge, or null with neither. Chrome goes first, since Edge signs in with the PC's Windows account as it
// starts, even with a profile of its own.
export function findBrowser() {
  const onWindows = process.platform === 'win32';
  const folders = onWindows
    ? [process.env.ProgramFiles, process.env['ProgramFiles(x86)'], process.env.LOCALAPPDATA]
    : process.env.PATH.split(delimiter);
  const programs = onWindows
    ? ['Google\\Chrome\\Application\\chrome.exe', 'Microsoft\\Edge\\Application\\msedge.exe']
    : ['google-chrome', 'chromium', 'chromium-browser', 'microsoft-edge'];
  return programs
    .flatMap(program => folders.filter(folder => folder).map(folder => join(folder, program)))
    .find(existsSync) ?? null;
}

// Waits until a check gives something other than null, undefined or false, and gives that back.
export async function until(what, check, within = limit) {
  const end = Date.now() + within;
  let found = await check();
  while (found === null || found === undefined || found === false) {
    if (Date.now() > end) {
      throw new Error(`Waited ${within / 1000} seconds, and still not: ${what}`);
    }
    await new Promise(done => { setTimeout(done, pollEvery); });
    found = await check();
  }
  return found;
}

export class Browser {
  #program;
  #ended;
  #profile;
  #socket;
  #asked = new Map();
  #lastId = 0;
  #listeners = new Map(); // what each page wants to hear, by its session

  static async start(path) {
    const browser = new Browser();
    browser.#profile = await mkdtemp(join(tmpdir(), 'rewind-phone-browser-'));
    browser.#program = spawn(path, [
      '--headless',
      '--remote-debugging-port=0',
      `--user-data-dir=${browser.#profile}`,
      '--no-first-run',
      '--no-default-browser-check',
      '--disable-sync',
    ], { stdio: ['ignore', 'ignore', 'pipe'] });
    browser.#ended = new Promise(resolve => { browser.#program.once('exit', resolve); });
    try {
      await browser.#connect();
    } catch (error) {
      await browser.#end(0);
      throw error;
    }
    return browser;
  }

  // The browser says where it listens on its error output, once.
  async #connect() {
    let said = '';
    this.#program.stderr.on('data', data => { said += data; });
    const address = await until(
      'the browser listens', () => /DevTools listening on (ws:\S+)/.exec(said)?.[1], startLimit);
    this.#socket = new WebSocket(address);
    this.#socket.addEventListener('message', event => this.#hear(JSON.parse(event.data)));
    await until('the browser takes commands', () => this.#socket.readyState === WebSocket.OPEN);
  }

  #hear({ id, result, error, method, params, sessionId }) {
    if (id === undefined) {
      const hear = this.#listeners.get(sessionId);
      if (typeof hear === 'function') {
        hear(method, params);
      }
      return;
    }

    const { resolve, reject, asked, late } = this.#asked.get(id);
    this.#asked.delete(id);
    clearTimeout(late);
    if (error === undefined) {
      resolve(result);
    } else {
      reject(new Error(`${asked}: ${error.message}`));
    }
  }

  // Sends a command, and gives back its answer. Opening a page whose files never come gets none.
  send(method, params = {}, sessionId = undefined) {
    const id = ++this.#lastId;
    return new Promise((resolve, reject) => {
      const late = setTimeout(() => reject(new Error(`${method}: no answer in ${limit / 1000} seconds`)), limit);
      this.#asked.set(id, { resolve, reject, asked: method, late });
      this.#socket.send(JSON.stringify({ id, method, params, sessionId }));
    });
  }

  listen(sessionId, hear) {
    this.#listeners.set(sessionId, hear);
  }

  async newPhone() {
    const { browserContextId } = await this.send('Target.createBrowserContext');
    return new Phone(this, browserContextId);
  }

  async stop() {
    await Promise.all([this.send('Browser.close'), this.#end(limit)]);
  }

  // Waits until the browser is gone, and kills it when it's still there after so many milliseconds: a file of tests
  // can't end before its browser does.
  async #end(within) {
    const late = setTimeout(() => this.#program.kill('SIGKILL'), within);
    await this.#ended;
    clearTimeout(late);
    await rm(this.#profile, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 });
  }
}

class Phone {
  errors = []; // whatever the app threw and didn't catch

  #browser;
  #profile;

  constructor(browser, profile) {
    this.#browser = browser;
    this.#profile = profile;
  }

  // Opens an address in a new page, 390 × 844 with touch, as on an iPhone. A script given here runs before the page's
  // own.
  async open(address, { before } = {}) {
    const { targetId } = await this.#browser.send('Target.createTarget', {
      url: 'about:blank', browserContextId: this.#profile,
    });
    const { sessionId } = await this.#browser.send('Target.attachToTarget', { targetId, flatten: true });
    this.#browser.listen(sessionId, (method, { exceptionDetails }) => {
      if (method === 'Runtime.exceptionThrown') {
        this.errors.push(describe(exceptionDetails));
      }
    });
    const page = new Page(this.#browser, targetId, sessionId);
    await page.resize(390, 844);
    await page.send('Emulation.setTouchEmulationEnabled', { enabled: true });
    await page.send('Emulation.setTimezoneOverride', { timezoneId: timeZone });
    await page.send('Emulation.setLocaleOverride', { locale: language });
    await page.send('Network.enable');
    await page.send('Page.enable');
    await page.send('Runtime.enable');
    if (before !== undefined) {
      await page.send('Page.addScriptToEvaluateOnNewDocument', { source: `(${before})()` });
    }
    await page.send('Page.navigate', { url: address });
    await page.until('the page is there', isThere, address);
    return page;
  }

  forget() {
    return this.#browser.send('Target.disposeBrowserContext', { browserContextId: this.#profile });
  }
}

class Page {
  #browser;
  #target;
  #session;

  constructor(browser, target, session) {
    this.#browser = browser;
    this.#target = target;
    this.#session = session;
  }

  send(method, params) {
    return this.#browser.send(method, params, this.#session);
  }

  resize(width, height) {
    return this.send('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 3, mobile: true });
  }

  // Runs a function in the page, and gives back what it returns.
  async run(script, ...given) {
    const { result, exceptionDetails } = await this.send('Runtime.evaluate', {
      expression: `(${script})(...${JSON.stringify(given)})`, awaitPromise: true, returnByValue: true,
    });
    if (exceptionDetails !== undefined) {
      throw new Error(describe(exceptionDetails));
    }
    return result.value;
  }

  // Waits until a function gives something in the page.
  until(what, script, ...given) {
    return until(what, () => this.run(script, ...given));
  }

  // Puts a finger down on the middle of an element.
  async touch(selector) {
    const point = await this.run(selector => {
      const { x, y, width, height } = document.querySelector(selector).getBoundingClientRect();
      return { x: x + width / 2, y: y + height / 2 };
    }, selector);
    await this.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [point] });
  }

  async tap(selector) {
    await this.touch(selector);
    await this.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
  }

  // Types into whatever has the focus.
  type(text) {
    return this.send('Input.insertText', { text });
  }

  // The keyboard's Search key, which the page sees as Enter.
  async pressSearch() {
    const key = { key: 'Enter', code: 'Enter', windowsVirtualKeyCode: 13 };
    await this.send('Input.dispatchKeyEvent', { type: 'keyDown', text: '\r', ...key });
    await this.send('Input.dispatchKeyEvent', { type: 'keyUp', ...key });
  }

  // Turns airplane mode off or on.
  setOnline(online) {
    return this.send('Network.emulateNetworkConditions', {
      offline: !online, latency: 0, downloadThroughput: -1, uploadThroughput: -1,
    });
  }

  close() {
    return this.#browser.send('Target.closeTarget', { targetId: this.#target });
  }
}

// Runs in the page. Until then it's still the empty one before it, or only part of its elements are there.
function isThere(address) {
  return location.href === address && document.readyState !== 'loading';
}

function describe({ exception, text }) {
  return exception?.description ?? text;
}
