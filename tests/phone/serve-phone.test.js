// tools/serve-phone.js: that it answers as the NAS does, and serves nothing it shouldn't.
import assert from 'node:assert/strict';
import fs, { mkdir, mkdtemp, rm, stat, utimes, writeFile } from 'node:fs/promises';
import { createServer, request } from 'node:http';
import { syncBuiltinESMExports } from 'node:module';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { after, before, describe, test } from 'node:test';
import { answer } from '../../tools/serve-phone.js';

const answerLimit = 10_000; // milliseconds

describe('serve-phone', () => {
  let folder;
  let catalog;
  let server;

  before(async () => {
    folder = await mkdtemp(join(tmpdir(), 'rewind-serve-phone-'));
    catalog = join(folder, 'outbox');
    await mkdir(join(folder, 'phone', 'folder'), { recursive: true });
    await mkdir(join(catalog, 'thumbs'), { recursive: true });
    await writeFile(join(folder, 'phone', 'index.html'), '<p>The app');
    await writeFile(join(folder, 'phone', 'app.js'), 'export {};');
    await writeFile(join(catalog, 'catalog.json'), '{}');
    await writeFile(join(catalog, 'last-nas-copy.txt'), 'the register\'s own');
    await writeFile(join(catalog, 'thumbs', '578-c5ff25bd.jpg'), 'a poster');
    await writeFile(join(folder, 'secret.txt'), 'nobody\'s business');
    server = createServer((asked, response) => answer(asked, response, join(folder, 'phone'), catalog));
    await new Promise(listening => { server.listen(0, '127.0.0.1', listening); });
  });

  after(async () => {
    server.close();
    server.closeAllConnections();
    await rm(folder, { recursive: true, maxRetries: 20, retryDelay: 100 });
  });

  // Sends the path as it is. fetch would take the .. out of one first.
  function ask(path, { method = 'GET', headers = {} } = {}) {
    return new Promise((resolve, reject) => {
      const signal = AbortSignal.timeout(answerLimit);
      request({ host: '127.0.0.1', port: server.address().port, path, method, headers, signal }, async response => {
        const body = Buffer.concat(await response.toArray()).toString();
        resolve({ status: response.statusCode, headers: response.headers, body });
      }).on('error', reject).end();
    });
  }

  for (const [path, type, body] of [
    ['/', 'text/html; charset=utf-8', '<p>The app'],
    ['/app.js', 'text/javascript; charset=utf-8', 'export {};'],
    ['/app.js?v=2', 'text/javascript; charset=utf-8', 'export {};'],
    ['/catalog.json', 'application/json', '{}'],
    ['/thumbs/578-c5ff25bd.jpg', 'image/jpeg', 'a poster'],
  ]) {
    test(`answer_For${path}_SendsItWithItsType`, async () => {
      const got = await ask(path);

      assert.deepEqual([got.status, got.headers['content-type'], got.body], [200, type, body]);
    });
  }

  // Caddy has no type for one of these, which is why the app's manifest is a .json.
  test('answer_ForAWebmanifest_SendsNoType', async () => {
    await writeFile(join(folder, 'phone', 'app.webmanifest'), '{}');

    const got = await ask('/app.webmanifest');

    assert.deepEqual([got.status, got.headers['content-type'], got.body], [200, undefined, '{}']);
  });

  test('answer_ForAFile_LeavesHowLongItStaysFreshToTheBrowser', async () => {
    const { headers } = await ask('/catalog.json');

    const { mtime } = await stat(join(catalog, 'catalog.json'));
    assert.equal(headers['last-modified'], mtime.toUTCString());
    assert.ok(headers.etag);
    assert.equal(headers.vary, 'Accept-Encoding');
    assert.equal(headers['cache-control'], undefined);
  });

  test('answer_WithTheFilesOwnEtag_Is304', async () => {
    const { headers } = await ask('/catalog.json');

    const got = await ask('/catalog.json', { headers: { 'If-None-Match': headers.etag } });

    assert.deepEqual([got.status, got.body], [304, '']);
  });

  for (const [change, content, day] of [
    ['OnlyItsTimeChanged', 'p { color: teal; }', '2026-12-31'],
    ['OnlyItsSizeChanged', 'p { color: maroon; }', '2026-12-30'],
  ]) {
    test(`answer_WithTheEtagFromBefore${change}_SendsTheFile`, async () => {
      const file = join(folder, 'phone', 'changing.css');
      await writeFile(file, 'p { color: navy; }');
      await utimes(file, new Date('2026-12-30'), new Date('2026-12-30'));
      const { headers } = await ask('/changing.css');
      await writeFile(file, content);
      await utimes(file, new Date(day), new Date(day));

      const got = await ask('/changing.css', { headers: { 'If-None-Match': headers.etag } });

      assert.deepEqual([got.status, got.body], [200, content]);
    });
  }

  for (const path of [
    '/nothing.html',
    '/../secret.txt',
    '/%2e%2e/secret.txt',
    '/..%5csecret.txt',
    '/thumbs/../../secret.txt',
    '/thumbs/..%2f..%2fsecret.txt',
    '/thumbs/',
    '/thumbs',
    '/last-nas-copy.txt',
    '/App.js',
    '/folder',
    '/%',
  ]) {
    test(`answer_For${path}_Is404`, async () => {
      const got = await ask(path);

      assert.deepEqual([got.status, got.body], [404, '']);
    });
  }

  // Then the app says there's no catalog, as it does before the first Close Out.
  test('answer_WithNoFolderThere_Is404', async t => {
    const there = catalog;
    t.after(() => { catalog = there; });
    catalog = join(folder, 'nowhere');

    assert.equal((await ask('/catalog.json')).status, 404);
  });

  test('answer_ForAFileItCantRead_Is500', async t => {
    t.mock.method(fs, 'readFile', () => Promise.reject(new Error('Another program has it open.')));
    syncBuiltinESMExports(); // gives the stand-in to serve-phone.js too
    t.after(() => {
      t.mock.restoreAll();
      syncBuiltinESMExports();
    });
    const log = t.mock.method(console, 'error', () => {});

    const got = await ask('/app.js');

    assert.deepEqual([got.status, got.body], [500, '']);
    assert.equal(log.mock.callCount(), 1);
  });

  test('answer_ToAPost_Is405', async () => {
    assert.equal((await ask('/catalog.json', { method: 'POST' })).status, 405);
  });
});
