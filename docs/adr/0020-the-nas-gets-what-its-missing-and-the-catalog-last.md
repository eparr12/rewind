# ADR-0020: The NAS gets what it's missing, and the catalog last

- **Status:** Accepted, and ADR-0024 adds the phone app to what's sent
- **Date:** 2026-12-30
- **Author:** Ethan

## Context

Build Plan 7.2 has Close Out send the backups and the phone catalog to our NAS. The register makes the files already: its newest 30 backups (ADR-0013), and an outbox that holds `catalog.json` and the thumbnails it names (ADR-0019). #143 built the connection, which lists a folder on the NAS and puts a file there whole or not at all. That leaves which files go, in what order, and what happens when the NAS is unplugged, goes away partway or refuses one.

Four things shape the answer:

- **A phone can read the NAS at any moment,** while a copy runs or after one that was cut short. If `catalog.json` names a picture that isn't there yet, the phone shows a gap.
- **The NAS is optional** (GEN-7). It can be unplugged for weeks, and someone is waiting for Close Out's checklist.
- **Old pictures have to go.** TMDB lets nothing of theirs be kept longer than six months (ADR-0018), and ADR-0019 left the NAS's share of that to this step. Build Plan 7.1 also put plain pictures there by hand, such as `948.jpg`, which no catalog will name again.
- **A test folder can hold the store's NAS settings.** Its keys folder is its own, but a copy of the store's brings the NAS along, private key and all. One Close Out there would put the test's catalog on the family's phones, and its backups among the real ones.

## Decision

Each copy works out what the NAS is missing, sends that with `catalog.json` last, and then deletes the thumbnails that `catalog.json` doesn't name.

1. **What's missing is the queue,** as it is for the backup drive (ADR-0013). Each copy lists the NAS's folder and sends what isn't there, so a night the NAS was unplugged catches up by itself. The NAS has a file when it has one of that name that's no shorter than ours. Rewind never changes a backup once it's made, and a thumbnail's name changes with its picture (ADR-0019), so when two lengths differ, the shorter file has lost something. If that's the NAS's, ours replaces it: SSH.NET can't ask the NAS to write through to its disk, so a power cut there soon after a put could leave an empty file under the right name. If it's ours, as on a failing disk, the NAS's stays, since that's the one to turn to when the register's and the drive's are gone.
2. **The order:**
   1. Each of the register's backups that the NAS lacks, newest first, so a NAS that fills up or goes away partway has tonight's.
   2. Each thumbnail that the outbox's `catalog.json` names and the NAS lacks.
   3. `catalog.json`, every time. Now the copy is done, and nothing hears a cancel any more (NET-7).
   4. A second listing of the thumbnails, and a delete for each file there that `catalog.json` doesn't name: a replaced picture, a retired movie's, a plain one from 7.1, and the `.partial` of a put that was cut short. The first listing won't do, because the puts have changed the folder: a `.partial` that was on it can be a finished picture by now.
3. **Only what `catalog.json` names is sent from the outbox,** never whatever is in the folder. So a stray file or a `.partial` never reaches the phones (SEC-2), and the last copy's time stays on the register (ADR-0021).
4. **Nothing else on the NAS is ever deleted,** apart from the `.partial` of a put it refuses partway (#143). It keeps every backup, and 7.3's phone app will sit beside `catalog.json`.
5. **The first failure ends the copy,** with one Warning that says how much went. After one, every later call could wait just as long for the same failure.
6. **A delete that fails doesn't undo the copy.** It gets a Warning, and the rest wait for the next copy.
7. **The answer is a status and two counts** (NET-12): copied, not set up, no answer, not our NAS, not let in, or stopped partway, and how many backups and thumbnails were sent. The connection logs why it couldn't connect, so the copy doesn't log it again (OBS-4).
8. **A file of ours that can't be read is thrown, not answered,** so the NAS is never blamed for it. An outbox with no `catalog.json` counts as one. The backups are sent before that comes up.
9. **Only the store's own folder copies to the store's NAS.** With `Paths:Root` anywhere but `C:\Rewind`, `Nas:Host` has to be this PC: `127.0.0.1`, `::1` or `localhost`. Otherwise Rewind doesn't start, and says why. A Debug build never runs on `C:\Rewind` (ADR-0008), so no Debug build can copy to the store's NAS.

## Alternatives

- **Copying only tonight's backup,** as the R6 sheet's sketch does. It's one file a night, with nothing to list. But a night the NAS was unplugged would leave a gap that only a copy by hand could fill. Listing the folder takes milliseconds, even with twenty years of weekly backups in it.
- **A saved list of retries.** Rewind would remember what to try again. But that's a second fact to keep in step with the NAS. A file deleted there by hand, or a NAS swapped for a new one, would leave the list wrong. The folder itself can't be.
- **Sending the whole outbox.** There would be no `catalog.json` to read first. But the outbox can hold a `.partial`, or an old picture that Close Out couldn't delete, and everything in the NAS's catalog folder is served to the phones.
- **Going on after a failure.** One refused file wouldn't hold up the others. But most failures are a NAS that has gone, and then each file can wait its own five seconds: a first night's 80 files could hold up the checklist for almost seven minutes. And going on past a picture that failed would put up a `catalog.json` that names it.
- **The NAS fetching from the register.** The register would need no key to the NAS. But it would need a server of its own, an account for the NAS and a port open to the network, and Rewind needs none of those today. The NAS would also have to know when Close Out is done.
- **Leaving test folders to ADR-0008.** A Debug build already refuses `C:\Rewind`. But that keeps a test away from the store's files, not from its NAS, and a Release build can run on a test folder too.

## Consequences

- **A copy is quick.** Against OpenSSH's server on the same PC, a first night with 30 backups and 50 thumbnails took 0.6 to 0.8 seconds, and a usual one 0.05 to 0.13. Over the network it takes longer.
- **A NAS that goes silent partway holds Close Out up once,** for about 6 seconds: a wait of five, and a second to hang up. It's 11 when it goes silent during a listing, since SSH.NET waits again to close the folder.
- **The name is no longer the only question.** ADR-0019 said that "is it there?" would be all the upload has to ask of a thumbnail. Now it's "is it there, and no shorter than ours?"
- **A file of the right name and the wrong bytes counts as there,** as long as it's no shorter than ours. Nothing on the NAS is read back. Delete the file there, and the next copy sends it again.
- **A backup that has grown on the register since it was copied,** such as one opened in a program that writes to it, replaces the NAS's copy. That's the only way a copy can lose a backup that was there. One that has shrunk isn't sent, and the log doesn't say so. On the backup drive, that one still replaces the good copy (ADR-0013), which #145 is there to change.
- **A NAS that's full gets no new catalog either,** since the backups go first. The phones keep the last one until someone makes room, and each night's log says so.
- **A NAS that's away for more than 30 backups misses the oldest,** as the backup drive does (ADR-0013). For the same reason, Close Out has to copy to the NAS before it deletes its oldest backups.
- **An unfinished backup stays on the NAS when the register no longer has that backup.** Only the thumbnails are tidied.
- **A phone that's refreshing at that moment can miss a replaced picture.** It has read the old `catalog.json`, and the picture that one names has just been deleted. Its next refresh reads the new one.
- **`catalog/thumbs` on the NAS is no place to keep anything else.** The next copy deletes any file put there by hand. A folder stays, and so does a link.
- **A store whose root folder isn't `C:\Rewind` can't use a NAS,** apart from the PC it runs on. Moving the store's folder would mean changing this rule first.
- **A Debug build whose settings name the store's NAS no longer starts,** wherever those settings come from, `dotnet user-secrets` included. The message says what to change.
