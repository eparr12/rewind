// Serves the phone app on this PC, with the catalog and the pictures from a folder you name, as the NAS's web server
// does. Only this PC can reach it, unless Tailscale passes it on (see the README's "The phone app"). Ctrl+C stops it.
//   node tools/serve-phone.js <folder with catalog.json and thumbs> [port]
import { readdir, readFile, stat } from 'node:fs/promises';
import { createServer } from 'node:http';
import { extname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const usage = 'usage: node tools/serve-phone.js <folder with catalog.json and thumbs> [port]';
const defaultPort = 8090;
const phoneFolder = fileURLToPath(new URL('../phone', import.meta.url));

const types = {
  '.css': 'text/css; charset=utf-8',
  '.html': 'text/html; charset=utf-8',
  '.jpg': 'image/jpeg',
  '.js': 'text/javascript; charset=utf-8',
  '.json': 'application/json',
  '.png': 'image/png',
  '.svg': 'image/svg+xml',
  '.woff2': 'font/woff2',
};

// Answers a request as Caddy does, which is the NAS's web server: with an ETag and a Last-Modified and never a
// Cache-Control, and with a 304 for a file the browser has already.
export async function answer(request, response, phone, catalog) {
  if (request.method !== 'GET') {
    response.writeHead(405, { Allow: 'GET' }).end();
    return;
  }

  try {
    const path = await find(request.url, phone, catalog);
    if (path === null) {
      response.writeHead(404).end();
    } else {
      await send(path, request, response);
    }
  } catch (error) {
    // One file it can't read, such as one another program has open, doesn't stop it from serving the others.
    console.error('Couldn\'t read %s.', request.url, error);
    response.writeHead(500).end();
  }
}

// Reads the whole file before it answers anything, or it would be too late for a 500.
async function send(path, request, response) {
  const { mtime, size } = await stat(path);
  const content = await readFile(path);
  const etag = `"${mtime.getTime().toString(36)}-${size.toString(36)}"`;
  response.setHeader('ETag', etag);
  response.setHeader('Vary', 'Accept-Encoding');
  if (request.headers['if-none-match'] === etag) {
    response.writeHead(304).end();
    return;
  }

  // Like Caddy, it leaves the type out for an ending it doesn't know, such as .webmanifest.
  const type = types[extname(path)];
  if (type !== undefined) {
    response.setHeader('Content-Type', type);
  }

  response.writeHead(200, { 'Content-Length': size, 'Last-Modified': mtime.toUTCString() }).end(content);
}

// The file an address means, or null. Its name has to be in its folder's own list, letter for letter, so nothing
// outside the folders is served, and a wrong capital fails here as it would on the NAS. The catalog's folder can hold
// other files, as the outbox does, and only catalog.json and the pictures are served from it.
async function find(url, phone, catalog) {
  const name = url.split('?')[0].slice(1) || 'index.html';
  const picture = /^thumbs\/(.+)$/.exec(name)?.[1];
  let folder = phone;
  if (picture !== undefined) {
    folder = join(catalog, 'thumbs');
  } else if (name === 'catalog.json') {
    folder = catalog;
  }

  const files = await readdir(folder, { withFileTypes: true }).catch(() => []); // no such folder
  const file = files.find(entry => entry.isFile() && entry.name === (picture ?? name));
  return file === undefined ? null : join(folder, file.name);
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const [folder, port = defaultPort] = process.argv.slice(2);
  if (folder === undefined) {
    console.error(usage);
    process.exit(1);
  }

  const catalog = resolve(folder);
  createServer((request, response) => answer(request, response, phoneFolder, catalog))
    .listen(Number(port), '127.0.0.1', () => {
      console.log(`The phone app is at http://127.0.0.1:${port}/, with the catalog from ${catalog}. Ctrl+C stops it.`);
    });
}
