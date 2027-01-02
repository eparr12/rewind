# ADR-0024: Close Out puts the phone app on the NAS

- **Status:** Accepted
- **Date:** 2027-01-02
- **Author:** Ethan

## Context

Build Plan 7.3's phone app is thirteen small files in the repo's `phone` folder (#148). Phones get it from the NAS, out of the `catalog` folder where Close Out already puts `catalog.json` and the thumbnails (ADR-0020). Something has to put the app's own files there too, now and after every change to them.

Three things shape the answer:

- **The register has no repo.** It runs a release that was unzipped into a folder, so whatever Close Out sends has to be in there.
- **A phone looks for a new version of the app only by whether `sw.js` has changed** (ADR-0023). One that found the new `sw.js` before the files it names would save old files as the new version.
- **A file on the NAS can be empty under its right name.** SSH.NET can't ask the NAS to write through to its disk, so a power cut there soon after a put can leave one (ADR-0020). This was tried with a new version of the app and an empty `app.js`. The phone saved it and showed an empty window from then on, even once a Close Out had put the file right. `sw.js` was still the same, so the phone had nothing new to fetch.

## Decision

The app ships with Rewind, every Close Out sends all of it, and a phone keeps a version only when its files are the ones it was made from.

1. **Every build and publish copies `phone` to a folder beside `Rewind.Register.exe`,** as it does the sounds. `package.json` stays behind, since only Node needs it. CI checks that what ships is what's in the repo.
2. **Every Close Out sends every file of it** into the NAS's `catalog` folder, after the thumbnails and before `catalog.json`. That's one more step in ADR-0020's order. `sw.js` goes last of the app's files, so a phone never finds a new version before the rest of it is there. `catalog.json` still goes last of all, so one in a new format comes after the app that knows it.
3. **Nothing is compared first.** A file's length says nothing here: an edit can leave it as it was, and a new stamp in `sw.js` always does. Sending them all also fills a new NAS by itself, and mends a file that a power cut or a person has spoiled there.
4. **It's part of the copy to the NAS, not a step of its own.** A NAS that goes away at one of the app's files has stopped partway, as at a thumbnail. An app file that's here but can't be read throws, as any other file of ours does. The checklist's line and the two counts stay as they are, and the log's line for a finished copy counts the app's files too.
5. **A missing app never holds up the rest** (GEN-7). With no `phone` folder beside the exe, or no `sw.js` in it, none of the app is sent, the log has one Warning, and everything else goes.
6. **Nothing more is deleted.** A file that has left the app stays on the NAS, where no phone asks for it.
7. **A phone saves a version only when its files make the stamp that `sw.js` holds.** As a new `sw.js` installs, it fetches each file past the browser's own copies, and works out the stamp from what came. When that's another one, the install fails, the phone goes on with the version it has, and the browser tries again at the next opening. In ADR-0023, a new version took over as soon as its files were saved, whatever they were.

## Alternatives

- **Copying the files by hand, or with a script.** Close Out wouldn't need to know about the app. But someone would have to remember it after every change, and nothing would say when they hadn't. A file that a power cut had emptied would stay empty until somebody noticed.
- **The NAS fetching them from GitHub.** The repo is public (ADR-0016), so it would need no key. But that's a job to set up and look after on the NAS, and it takes the internet. The NAS would also have whatever is on `main`, and not the app that goes with the register's release.
- **Reading `sw.js` back to see whether anything has changed.** A usual night would send none of the app. But `sw.js` can't say whether the files beside it are still right, so a spoiled one would stay. Rewind reads nothing back from the NAS today, and this would save well under a second.
- **Sending only the files of another length,** as for the backups and the thumbnails. The rule is there already. But a new stamp leaves `sw.js` as long as it was, so no phone would ever find the new version.

## Consequences

- **A change to the app reaches the phones by itself,** once the register runs a build that has it and has closed out. Each phone runs it at the second opening after that.
- **Close Out takes up to about half a second longer.** Measured with a rough version, the app's thirteen files added 9 ms with the NAS on the same machine, 0.2 seconds when each answer took 2 ms to come back, and 0.6 when it took 6.
- **The NAS has the app of whichever build closed out last.** So an older build puts the older app back, and the phones take that as they would any new version.
- **A file that has left the app stays on the NAS** until someone deletes it.
- **After a Close Out that stopped partway through a new version, no phone can save the app until the next one finishes.** Some of its files are on the NAS and its `sw.js` isn't. A phone that has the app already isn't affected: the `sw.js` there is the one it knows, so it fetches nothing.
- **A wrong stamp in `sw.js` would keep the app off every new phone.** It used to keep only a change from the phones that had it. The test that works out the right one runs on every push (ADR-0023).
- **The Build Plan, the Overview and the Coding Standards change when the three documents next catch up.**
