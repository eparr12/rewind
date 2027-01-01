// What sw.js says about itself: the files it saves, and its stamp.
import { createHash } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { createContext, runInContext } from 'node:vm';

export async function readWorker(phone) {
  const context = createContext({ self: { addEventListener: () => {} } });
  runInContext(await readFile(join(phone, 'sw.js'), 'utf8'), context);
  const { files, stamp } = runInContext('({ files, stamp })', context);
  return { files: [...files], stamp };
}

// The stamp sw.js should have: the first eight hex digits of a SHA-256 over the files it saves, one after another.
export async function stampFor(phone, files) {
  const hash = createHash('sha256');
  for (const file of files) {
    hash.update(await readFile(join(phone, file)));
  }
  return hash.digest('hex').slice(0, 8);
}
