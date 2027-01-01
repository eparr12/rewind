// What sw.js has to keep in step with the app's other files.
import assert from 'node:assert/strict';
import { readdir } from 'node:fs/promises';
import { test } from 'node:test';
import { phoneFolder } from './nas.js';
import { readWorker, stampFor } from './worker.js';

test('Files_InSwJs_AreAllOfTheAppsOwn', async () => {
  const { files } = await readWorker(phoneFolder);

  const own = (await readdir(phoneFolder)).filter(file => file !== 'sw.js' && file !== 'package.json');
  assert.deepEqual(files.sort(), own.sort());
});

test('Stamp_InSwJs_IsTheOneItsFilesCallFor', async () => {
  const { files, stamp } = await readWorker(phoneFolder);

  const right = await stampFor(phoneFolder, files);
  assert.equal(stamp, right, `
    The app has changed since sw.js was stamped, and no phone would notice. In phone/sw.js, set:

    const stamp = '${right}';
`);
});
