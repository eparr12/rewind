# ADR-0019: A thumbnail's name changes with its picture

- **Status:** Accepted
- **Date:** 2026-12-30
- **Author:** Ethan

## Context

At Close Out, Rewind writes the phone catalog to the outbox: a small poster for each movie, then `catalog.json`, which names them (#89). Build Plan 7.2 sends both to the NAS, and 7.3's phone app keeps them on the phone, so it works in a store with no signal.

Each thumbnail was named for its movie's TMDB ID alone, such as `thumbs/948.jpg`, whatever its picture was. That was enough while nothing replaced a saved poster. Since #138, Rewind fetches a movie again by itself once its details are five months old, and its poster with them, because TMDB's terms let nothing of theirs be kept longer than six months (ADR-0018). So a picture can change under its name. The first DVDs come due around late March 2027. From then on, the name wouldn't say enough:

- **The NAS.** To find the few that changed, every Close Out would have to compare every thumbnail with the NAS's copy.
- **The phones.** The app is to take thumbnails from its own cache first (Build Plan 7.3). A phone that has kept the old picture would never ask for that name again, so it would show the old one for good.

#88 asks for this to be settled before anything uploads.

## Decision

In the outbox, a thumbnail's name says which picture it is, and only the ones `catalog.json` names are kept.

1. **The name is the movie's TMDB ID, a hyphen, and the first eight hex digits of the SHA-256 of the file's bytes,** in lower case, such as `thumbs/948-9f86d081.jpg`. The ID keeps two movies with the same picture apart, and the title is never in it (SEC-5). The register's own files keep their names: `948.jpg`, in `data\thumbs` and in `data\posters`.
2. **A thumbnail never changes under its name.** Close Out copies one only when the outbox has no file of that name. `catalog.json` names the one that matches the picture in `data\thumbs` now.
3. **`outbox\thumbs` keeps only what `catalog.json` names,** so a picture that a refresh replaced doesn't outlast TMDB's six months there. Once the new `catalog.json` is in place, Close Out deletes every other file in that folder: a movie's earlier picture, a retired movie's, a plain `948.jpg` from before this, and a `.partial` that a crash left (ADR-0013). Folders stay, and so does anything outside `thumbs`.
   - **Nothing is deleted before then.** A write that fails or is cancelled leaves the last good `catalog.json` as it was, with every thumbnail it names. Once the new one is in place, a cancel is no longer heard (NET-7).
   - **A file that can't be deleted,** such as one another program has open, is handled as an old backup is: it gets a Warning in the log, the rest still go, and the next Close Out tries again. If the folder itself can't be listed, that's a Warning too. The catalog counts as written all the same.
   - **Names compare without regard to case,** as Windows compares them. A file renamed to `948-9F86D081.jpg` counts as there, so nothing copies it again. It has to count as named too, or it would be deleted while `catalog.json` names it.
4. **A movie whose thumbnail is missing from `data\thumbs` keeps the one the outbox has,** such as after a restore, because `catalog.json` names it. There's more than one only when a Close Out stopped partway or couldn't delete the older one, and then it's the newest by the file's write time. A plain `948.jpg` is never one, and neither is a file whose name ends in `.partial`.
5. **`version` stays 1.** `thumb` is still a path from `catalog.json`, and no app reads the file yet.

## Alternatives

- **One name per movie, and comparing.** Each movie would have one file, with no old one to delete. But the upload would have to compare every thumbnail at every Close Out: comparing lengths misses a new picture of the same length, and comparing bytes reads all of them back from the NAS. And the phone would have to ask about each one, each time, to learn that almost none had changed.
- **A version after a question mark in `catalog.json`'s path,** such as `thumbs/948.jpg?v=9f86d081`. The phone would see a new address and ask for it, and there would still be one file per movie. But that settles only the phone. The file on the NAS would still change under its name, so the upload would have to compare them all the same.
- **A hash field of its own in `catalog.json`.** The path would stay short, and an app could tell a new picture by its hash. But that settles only the phone too, and only for an app that keeps track of which hash it has. The hash would also be a second fact about the file, to keep in step with it. A name is always in step.
- **The whole hash in the name.** No two pictures would ever share a name. But the TMDB ID already keeps the movies apart, so the hash only has to tell one movie's pictures apart, which are a few in its life. The odds that two of those start with the same eight digits are about one in four billion. All 64 would make every path, and every line of a folder listing, hard to read.
- **Keeping the old ones for good.** There would be nothing to delete. Even if every one of our DVDs, about 50, got a new picture at every refresh, that's under 2 MB a year, at about 15 KB each. But a replaced picture would outlast TMDB's six months (ADR-0018), in the outbox, on the NAS and on every phone.

## Consequences

- **"Is it there?" is the only question the upload has to ask.** When the NAS has a file of that name, it has that picture, as long as the upload puts each one there whole.
- **7.3's phone app can take each thumbnail from its cache first,** and never ask whether it changed. A new picture comes with a new name in `catalog.json`.
- **A replaced picture leaves the outbox at the next Close Out.** The pull request that uploads does the same on the NAS, once the new `catalog.json` is there, and 7.3's app drops a thumbnail from its cache once `catalog.json` no longer names it.
- **A picture that TMDB only re-encodes gets a new name too,** because the name goes by the bytes, not by what they show. Each phone downloads it once more.
- **The first Close Out after this writes every thumbnail again,** in place of the plain one, not beside it. Nothing has been uploaded yet, so that's all it costs.
- **`outbox\thumbs` is no place to keep anything else.** A file put there by hand goes at the next Close Out.
- **Close Out no longer mends a thumbnail in the outbox.** It used to compare the bytes and replace one that differed, such as one edited by hand. Now it goes by the name alone. Delete the file, and the next Close Out copies it again.
- **ADR-0018's first consequence changes.** A thumbnail still changes under its name in `data\thumbs`, but no longer in the outbox, which settles the first half of #88.
- **ADR-0013's rule for unfinished files changes in `outbox\thumbs`.** It left a crash's `.partial` for the next write of the same file to replace. With the picture in the name, that write may never come, so Close Out deletes it. That settles the other half of #88 for the outbox.
- **The Build Plan changes when the three documents next catch up.** Its step 3.5 takes the format from the R6 sheet, which names a thumbnail for its TMDB ID alone.
