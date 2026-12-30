# ADR-0019: A thumbnail's name changes with its picture

- **Status:** Accepted
- **Date:** 2026-12-30
- **Author:** Ethan

## Context

At Close Out, Rewind writes the phone catalog to the outbox: a small poster for each movie, then `catalog.json`, which names them (#89). Build Plan 7.2 sends both to the NAS, and 7.3's phone app keeps them on the phone, so it works in a store with no signal.

Each thumbnail was named for its movie's TMDB ID alone, such as `thumbs/948.jpg`, whatever its picture was. That was enough while nothing replaced a saved poster. Since #138, Rewind fetches a movie again by itself once its details are five months old, and its poster with them (ADR-0018), so a picture can change under its name. The first DVDs come due around late March 2027. From then on, the name wouldn't say enough:

- **The NAS.** To find the few that changed, every Close Out would have to compare every thumbnail with the NAS's copy.
- **The phones.** The app is to take thumbnails from its own cache first (Build Plan 7.3). A phone that has kept the old picture would never ask for that name again, so it would show the old one for good.

#88 asks for this to be settled before anything uploads.

## Decision

In the outbox, a thumbnail's name says which picture it is.

1. **The name is the movie's TMDB ID, a hyphen, and the first eight hex digits of the SHA-256 of the file's bytes,** in lower case, such as `thumbs/948-9f86d081.jpg`. The ID keeps two movies with the same picture apart, and the title is never in it (SEC-5). The register's own files keep their names: `948.jpg`, in `data\thumbs` and in `data\posters`.
2. **A thumbnail never changes under its name.** Close Out copies one only when the outbox has no file of that name. `catalog.json` names the one that matches the picture in `data\thumbs` now.
3. **Nothing is deleted from the outbox,** as before. An old picture stays under its old name. So do the plain `948.jpg` files from before this, which no catalog names again.
4. **A movie whose thumbnail is missing from `data\thumbs` still gets the one the outbox has,** such as after a restore. When there are several, it's the newest by the file's write time. A file whose name ends in `.partial`, which a crash can leave (ADR-0013), is never one.
5. **`version` stays 1.** `thumb` is still a path from `catalog.json`, and no app reads the file yet.

## Alternatives

- **One name per movie, and comparing.** Each movie would have one file, and nothing would add up. But the upload would have to compare every thumbnail at every Close Out: comparing lengths misses a new picture of the same length, and comparing bytes reads all of them back from the NAS. And the phone would have to ask about each one, each time, to learn that almost none had changed.
- **A version after a question mark in `catalog.json`'s path,** such as `thumbs/948.jpg?v=9f86d081`. The phone would see a new address and ask for it, and there would still be one file per movie. But that settles only the phone. The file on the NAS would still change under its name, so the upload would have to compare them all the same.
- **A hash field of its own in `catalog.json`.** The path would stay short, and an app could tell a new picture by its hash. But that settles only the phone too, and only for an app that keeps track of which hash it has. The hash would also be a second fact about the file, to keep in step with it. A name is always in step.
- **The whole hash in the name.** No two pictures would ever share a name. But the TMDB ID already keeps the movies apart, so the hash only has to tell one movie's pictures apart, which are a few in its life. The odds that two of those start with the same eight digits are about one in four billion. All 64 would make every path, and every line of a folder listing, hard to read.
- **Deleting the old ones.** The outbox would hold only what the catalog names, and none of TMDB's pictures would outlast the six months of ADR-0018. But the last `catalog.json` names an old picture until the new one has taken its place, in the outbox and then on the NAS. So deleting would be one more step after each of those, and one more that can fail, to save under 2 MB a year at the very most.

## Consequences

- **"Is it there?" is the only question the upload has to ask.** When the NAS has a file of that name, it has that picture, as long as the upload puts each one there whole.
- **7.3's phone app can take each thumbnail from its cache first,** and never ask whether it changed. A new picture comes with a new name in `catalog.json`.
- **Old pictures add up,** at about 15 KB each. Even if every one of our DVDs, about 50, got a new picture at every refresh, that's under 2 MB a year.
- **An old picture is kept past TMDB's six months** (ADR-0018), in the outbox and wherever it's copied to. No new catalog names it, but nothing deletes it either.
- **A picture that TMDB only re-encodes gets a new name too,** because the name goes by the bytes, not by what they show. Each phone downloads it once more, and the old one stays.
- **The first Close Out after this writes every thumbnail again,** beside the plain one. Nothing has been uploaded yet, so that's all it costs.
- **Close Out no longer mends a thumbnail in the outbox.** It used to compare the bytes and replace one that differed, such as one edited by hand. Now it goes by the name alone. Delete the file, and the next Close Out copies it again.
- **ADR-0018's first consequence changes.** A thumbnail still changes under its name in `data\thumbs`, but no longer in the outbox, which settles that half of #88. The other half, the unfinished files a crash can leave in the outbox, is for the pull request that uploads.
- **The Build Plan changes when the three documents next catch up.** Its step 3.5 takes the format from the R6 sheet, which names a thumbnail for its TMDB ID alone.
