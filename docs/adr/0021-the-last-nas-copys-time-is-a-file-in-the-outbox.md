# ADR-0021: The last NAS copy's time is a file in the outbox

- **Status:** Accepted
- **Date:** 2026-12-30
- **Author:** Ethan

## Context

Build Plan 7.2 has Close Out copy the backup and the phone catalog to the NAS, record the time of each copy that works, and show the last one in red after 14 days. The status bar shows it (OBS-6), and Close Out's checklist will too (the Overview's "Close Out and backups"). So something has to remember when that was.

For the backups, the files are the record, and the database holds no times (ADR-0013): the name of the newest file in the backups folder says when the last backup was. ADR-0013 left the NAS's to 7.2, because the same doesn't work there. Its files are on another machine, and Rewind waits up to 5 seconds for one that's off (#143). That's also when the date matters most.

#88 asks 7.2 to settle where it's kept.

## Decision

The register keeps the time itself, in a small file beside the phone catalog: `outbox\last-nas-copy.txt`.

1. **It holds one time and nothing else:** when the last copy that put everything on the NAS was done, in UTC to the second, as `catalog.json`'s `generatedAt` is written, such as `2026-10-24T02:15:00Z`. The time is kept nowhere else. A new one replaces the old one whole or not at all, as every file in the outbox is written (ADR-0013).
2. **Only a copy that put everything there counts.** One that stops partway, or never reaches the NAS, leaves the time of the one before.
3. **The file never leaves the register.** Of the outbox, only `catalog.json` and the thumbnails it names go to the NAS, and Close Out tidies only `outbox\thumbs` (ADR-0019).
4. **Core says when it's late,** so the status bar and the checklist can't disagree. It's late when there's no copy yet, or when the last was more than 14 days ago by the register's clock (NET-8). At exactly 14 days it isn't.
5. **A file that can't be read, or that holds no time, counts as no copy yet,** with a Warning in the log (GEN-7). That's late, so it shows in red, and someone looks.
6. **With no NAS in the settings, there's nothing to say.** The file isn't read, and the status bar has no field for it.

## Alternatives

- **A column or a table in the database.** ADR-0013 turned down a column on BusinessDays, since a Close Out with no night open has no row to put it on. A column on StoreSettings, or a table of its own, would have a place for it on any night. But that takes a migration, to hold one time. And tonight's backup is made before tonight's copy, so every backup has the time of an earlier one. After a restore, the bar would give a day that's too old, in red if that one is late, though the NAS has everything.
- **Asking the NAS as Rewind starts.** Its files would be the record, as ADR-0013 has it for the backups, and nothing could be out of step with them. But the bar would wait up to 5 seconds for a NAS that's off, or open without the field and fill it in later. And with the NAS off, there would be no day to show, or to turn red.
- **A file's own last-write time,** such as an empty file's that each copy touches. There would be nothing to parse, and nothing in it that could be wrong. But an editor, a sync or a restore can change a file's time without anyone meaning to, and nobody would see that it had. A time written in the file changes only when someone changes it, and Notepad is enough to read it or put it right.

## Consequences

- **The time is a second fact, and it can be wrong when someone changes the NAS by hand.** After a NAS is wiped, or swapped for a new one, the bar still gives the day of the last copy to the old one. The next Close Out that copies puts it right. Until then, deleting the file has the bar say there's no NAS copy yet, from the next start on.
- **Losing the file costs a warning that isn't needed, never a missed one.** On a new PC, or after someone deletes the file, the bar says "No NAS copy yet" in red until the next Close Out copies. Restoring a backup doesn't touch the file.
- **The bar turns red at the next Close Out or the next start, not at the second the 14 days are up.** It reads the file as it opens, and again on news of a backup or of a copy. A Close Out that can't reach the NAS makes its backup all the same, so an old copy turns red that night.
- **The rule trusts the register's clock, as ADR-0014's does.** Set back since the last copy, the clock makes that copy look newer than it is, so it turns late later than it should. Set ahead, it turns late too soon. The next copy is recorded at the clock's time either way.
- **A crash can leave a `last-nas-copy.txt.partial` in the outbox,** which is never read, and the next copy's time replaces it (ADR-0013).
- **Nothing writes the file yet.** The pull request that has Close Out run the copy does. Until the settings name a NAS, the status bar shows no field for it.
- **ADR-0013's second consequence is settled,** and so is what #88 asks about the last copy's time.
- **The Overview, the Coding Standards and the Build Plan change when the three documents next catch up.**
