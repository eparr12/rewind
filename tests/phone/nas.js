// A NAS of the tests' own: a copy of the app, and a made-up catalog with its pictures, in a temporary folder. It serves
// them with tools/serve-phone.js, as the real one does, until a test unplugs it.
import { createHash } from 'node:crypto';
import { cp, mkdir, mkdtemp, readdir, readFile, rm, utimes, writeFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { answer } from '../../tools/serve-phone.js';
import { readWorker, stampFor } from './worker.js';

export const phoneFolder = fileURLToPath(new URL('../../phone', import.meta.url));

// Every file is this old until a test changes one. The older a file, the longer a browser goes on using its own copy
// without asking, and on files written a moment ago that never shows.
const daysOld = 40;

export const neverAnswer = () => {};

export class Nas {
  asked = []; // each path a phone has asked for
  instead = new Map(); // what to do with a path, or with '*' for every path, instead of answering it
  catalog = null; // the last one Close Out put here

  #folder;
  #phone;
  #outbox;
  #server = createServer((request, response) => this.#take(request, response));
  #nights = 0;

  // Without movies, it's a NAS that no Close Out has copied to yet.
  static async start(movies) {
    const nas = new Nas();
    nas.#folder = await mkdtemp(join(tmpdir(), 'rewind-phone-nas-'));
    nas.#phone = join(nas.#folder, 'phone');
    nas.#outbox = join(nas.#folder, 'outbox');
    await cp(phoneFolder, nas.#phone, { recursive: true });
    await mkdir(join(nas.#outbox, 'thumbs'), { recursive: true });
    if (movies !== undefined) {
      await nas.closeOut(movies);
    }
    await nas.age();
    await new Promise(listening => { nas.#server.listen(0, '127.0.0.1', listening); });
    return nas;
  }

  get address() {
    return `http://127.0.0.1:${this.#server.address().port}/`;
  }

  // Puts a new catalog and its pictures here, as each night's Close Out does. Each picture is drawn from a text: the
  // movie's title, unless it has another, or null for none. The first night is Dec 31 in New York, the phones' zone.
  async closeOut(movies, version = 1) {
    const named = [];
    for (const { title, picture = title, ...known } of movies) {
      const thumb = picture === null ? null : `thumbs/1-${hashOf(draw(picture)).slice(0, 8)}.jpg`;
      if (thumb !== null) {
        await this.write(thumb, draw(picture));
      }
      named.push({ title, year: 1999, rating: 'PG', minutes: 97, genres: [], thumb, upcs: [], ...known });
    }

    this.#nights++;
    this.catalog = { version, generatedAt: `2027-01-0${this.#nights}T03:15:00Z`, movies: named };
    await this.write('catalog.json', JSON.stringify(this.catalog));
  }

  // Puts a file in the folder with the catalog.
  write(file, content) {
    return writeFile(join(this.#outbox, file), content);
  }

  // Makes every file look as if nothing had changed here for weeks.
  async age() {
    const then = new Date(Date.now() - daysOld * 24 * 60 * 60 * 1000);
    for (const entry of await readdir(this.#folder, { recursive: true, withFileTypes: true })) {
      if (entry.isFile()) {
        await utimes(join(entry.parentPath, entry.name), then, then);
      }
    }
  }

  remove(file) {
    return rm(join(this.#outbox, file));
  }

  // Changes one of the app's files and nothing else, so sw.js no longer goes with it. Gives back what the file said.
  async changeApp(file, change) {
    const changed = join(this.#phone, file);
    const before = await readFile(changed, 'utf8');
    await writeFile(changed, change(before));
    return before;
  }

  // Puts a new version of the app here: one file with a change, then sw.js with the stamp that goes with it.
  async updateApp(file, change) {
    await this.changeApp(file, change);
    const { files, stamp } = await readWorker(this.#phone);
    const worker = join(this.#phone, 'sw.js');
    await writeFile(worker, (await readFile(worker, 'utf8')).replace(stamp, await stampFor(this.#phone, files)));
  }

  async stamp() {
    return (await readWorker(this.#phone)).stamp;
  }

  timesAskedFor(path) {
    return this.asked.filter(asked => asked === path).length;
  }

  // Cuts off every phone from here on. The port stays ours, or another test's NAS could be given it, and answer.
  unplug() {
    this.#server.on('connection', socket => socket.destroy());
    this.#server.closeAllConnections();
  }

  async stop() {
    this.#server.close();
    this.#server.closeAllConnections();
    await rm(this.#folder, { recursive: true, maxRetries: 20, retryDelay: 100 });
  }

  #take(request, response) {
    this.asked.push(request.url);
    const act = this.instead.get(request.url) ?? this.instead.get('*');
    return typeof act === 'function' ? act(request, response) : answer(request, response, this.#phone, this.#outbox);
  }
}

// A GIF of one pixel, in a color made from a text. A browser goes by the bytes, so the .jpg in its name doesn't matter.
function draw(text) {
  const color = hashOf(text).slice(0, 6);
  return Buffer.from(`47494638396101000100800000${color}0000002c00000000010001000002024401003b`, 'hex');
}

function hashOf(content) {
  return createHash('sha256').update(content).digest('hex');
}
