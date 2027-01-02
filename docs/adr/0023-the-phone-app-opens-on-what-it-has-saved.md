# ADR-0023: The phone app opens on what it has saved

- **Status:** Accepted, but ADR-0024 decides when a phone saves a new version
- **Date:** 2026-12-31
- **Author:** Ethan

## Context

The phone app answers "Do we own it?" in a thrift store (Build Plan 7.3). It's a static web page that will sit on our NAS beside `catalog.json` and the thumbnails, and a phone reaches it over HTTPS on our Tailscale network. It has to open with no signal, months after its last visit home, and show a newer catalog once there is one.

The Build Plan has a service worker do that: it saves the app's files, asks the NAS for `catalog.json` first, and falls back to the saved one. A rough version was tried in Chrome 159 and in Safari's engine (WebKit 2.52, on Linux), behind Caddy, the web server the NAS runs. Three things came of it:

- **Asking the NAS first can leave the window empty.** With a NAS that took the request and never answered, as on a weak signal, Chrome still had nothing on the screen after 45 seconds. With no signal at all, a request fails at once, so a try in airplane mode wouldn't have shown it.
- **Caddy never says how long a file stays good.** It sends an ETag and a Last-Modified with every file, and never a Cache-Control, so the browser decides, and the older a file is, the longer it decides on. With a catalog that hadn't changed for 40 days, Chrome didn't ask the NAS at all after the next Close Out, and kept the old one. And a new version of the app saved the old `app.js` with its files, in both engines, and kept it for good.
- **A phone looks for a new version of the app only by whether `sw.js` has changed.** When `app.js` alone had, the phone still ran the old one five openings later.

## Decision

The app shows what the phone has saved at once, then asks the NAS for a newer catalog. `app.js` looks after the catalog and the pictures, and the service worker after the app's own files.

1. **The saved catalog is on the screen before anything asks for a newer one.** The app asks as it opens, when it comes back into view and when the phone comes back online. There's one request at a time, each file gets 15 seconds, and a failure changes nothing. The date at the bottom is always that of the catalog on the screen.
2. **A new catalog replaces the saved one only when it's good:** it came with a 200, it parses, the app knows its version, and its `generatedAt` is a different one. With a version the app doesn't know, the saved one stays, a line says that the app needs updating, and the app looks for a new version of itself right then. The browser does that only as the app opens, and the app can have been open for days.
3. **Every picture the catalog names is saved,** not only those that were on the screen, and one it no longer names is dropped (ADR-0019). The catalog goes first, so the titles never wait for the pictures. A picture the NAS doesn't have is skipped. So is one whose bytes don't match the hash in its name, such as the empty file that a power cut can leave there (ADR-0020), because a saved picture is never asked for again. When the NAS stops answering, the rest wait for the next refresh.
4. **The service worker answers for the app's own files and for the pictures** from what's saved, then from the NAS, and leaves `catalog.json` alone. A new version takes over as soon as its files are saved, and deletes the old one's. The app also asks the browser to keep its storage, since a phone can go months between thrift stores.
5. **Nothing is left for the browser to decide.** The catalog and the pictures are asked for with `no-cache`, so every request reaches the NAS, and an unchanged catalog costs one 304. The app's own files are saved with `reload`, which goes past the browser's own copies.
6. **`sw.js` holds a stamp:** the first eight hex digits of a SHA-256 over the files it saves. The stamp is in the name of their cache, and the app's About box shows it, so two phones can be compared. A test works it out, and fails with the right one when `sw.js` has another.

## Alternatives

- **The NAS first,** as the Build Plan has it. At home, tonight's catalog would be the first thing on the screen. But on a weak signal the window stays empty for as long as the request does, and the weak signal is what the app is for. A time limit would shorten that, but every opening in such a store would wait it out, only to show what was saved all along.
- **A service worker that keeps everything,** the catalog and the pictures too. Everything saved would be looked after in one place. But the worker would have to tell the page about a newer catalog, and to know which one is on the screen before it dropped a picture. The page knows both already.
- **A version number in `sw.js`, changed by hand.** `7` is easier to compare than `54d74457`. But the day someone forgets it, every phone keeps the old app, and nothing says so. A test can't tell that a number should have changed. It can work out a hash.
- **A Cache-Control from the NAS.** Caddy can send one, and then the browser would have nothing to decide. But the NAS is set up by hand (Build Plan 7.1). An app that relied on it would go wrong without a word on the next NAS that was set up without it.

## Consequences

- **At home, a phone shows the old catalog for a moment** before the new one takes its place.
- **A new version takes two openings.** The first runs the old one and has the new one about 3 seconds later. The second runs it.
- **Any change to the app needs a new stamp,** and the tests give it. Without one, no phone would get the change.
- **A change to `sw.js` alone reaches the phones and leaves the stamp as it was,** since `sw.js` can't hold a hash of itself. About then shows one version for two.
- **`sw.js` has to go to the NAS last.** A phone that found the new one before the files it names would save old files under the new stamp, and keep them. The pull request that has Close Out send the app has to see to that.
- **The app's tests need a browser.** They skip on a PC with neither Chrome nor Edge, and fail on CI without one. None of them runs Safari, so a change to how the app saves things needs a try on an iPhone.
- **An iPhone needs the app on its Home Screen.** After seven days of use without a visit, Safari deletes what a web page has saved, its service worker included, but never what an app on the Home Screen has ([WebKit's policy](https://webkit.org/tracking-prevention/)).
- **Deleting the app, or clearing the browser's data, deletes what's saved.** The next visit to the NAS brings it all back.
- **The Build Plan, the Overview and the Coding Standards change when the three documents next catch up.**
