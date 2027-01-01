# ADR-0022: The longer copy of a backup stays

- **Status:** Accepted
- **Date:** 2026-12-31
- **Author:** Ethan

## Context

Close Out copies the register's backups to the backup drive and to the NAS, so the family's data outlives the register. Each copy asks whether a backup is there already, and the two asked it differently. The NAS has one when its file is no shorter than the register's (ADR-0020). The drive had one when its file was exactly as long, and a file of any other length was replaced, so the register's was the one that counted (ADR-0013).

ADR-0020's reason holds for the drive too. Rewind never changes a backup once it's made, so when two lengths differ, the shorter file has lost something. When that's the register's, as on a failing disk, the copy may be the last good one. On the drive it was replaced: with an old backup emptied on the register, the next Close Out took the drive's copy from 700,000 bytes to none. The checklist said everything worked, and the log had no warning. The NAS kept its copy, but the log didn't say so there either, so nobody would have looked at the register's disk.

A test folder can do harm here as well. The drive's folder is named for the root folder, so a test in `D:\Rewind` would put its backups in `E:\Rewind\backups` with the store's, and one made in the same minute as a store backup has its name. ADR-0013 left that to a line in the README, since the store's next Close Out would put its own back. Once the longer file stays, it wouldn't.

#145 asks for both to be settled.

## Decision

The longer of two files stays, the log says when the register's is the shorter one, and no second folder named `Rewind` shares the store's.

1. **The drive has a backup when it has a file of that name that's no shorter than the register's,** as the NAS does. A shorter one is replaced. This takes the place of ADR-0013's "a file of that name and length", and the rest of ADR-0013 stands.
2. **When the register's is the shorter one, the log has a Warning** from the step that compared them, one for each file and each place. It gives the file's name, both lengths, and which drive or the NAS. It says that one of the two isn't as Rewind made it, that the longer one stays, and that the register's disk may be failing if nobody has opened either. It comes at every Close Out until someone puts it right, and the README says how. The NAS's thumbnails go through the same comparison, so they get it too.
3. **The step still worked,** since that place has as much of the backup as the register does, or more. So the checklist doesn't change.
4. **`Paths:Root` can't be named `Rewind`, in any capitals, unless it's `C:\Rewind`.** Otherwise Rewind doesn't start, and says what to use instead. The rule is in Core beside the one for a full path, so every build has it. It takes the name from the same place as the drive's folder does, once any `.` and `..` are worked out, so the two can't disagree.

## Alternatives

- **The register's always counts,** as it did for the drive. A wrong file on the drive would mend itself at the next Close Out. But the drive is there for the day the register's disk fails, and this copies the failure to it.
- **Never replacing a file that's there.** No good copy could be lost. But a copy made by hand that a full drive cut short, or the empty file that a power cut can leave on the NAS, would count as a backup for good.
- **Having SQLite check a backup before it replaces a copy.** It would go by what's in the file, and not by its length. But `PRAGMA integrity_check` answers `ok` for an emptied file, which to SQLite is a database with no tables, and it can't check a thumbnail.
- **Comparing the bytes, or saving a hash of each backup.** Comparing would notice damage that keeps the length. But it reads every copy back at every Close Out, which ADR-0013 turned down, and when two files differ it can't say which is right. A saved hash could, but it's a second fact to keep in step with the files, on the same disk as the one that's failing.
- **Keeping both,** the register's under another name. Nothing would be lost whichever was wrong. But the shorter one has lost something already, and there would be two files for one night, for someone to choose between at a restore.
- **A line on the checklist.** The clerk would see it the same night. But the clerk can't put it right, and the copies did work: the longer file is still where it was.
- **Naming the drive's folder for the whole path,** such as `D-Rewind`. No two folders could share one, and no name would be refused. But the store's own folder on the drive would get a new name too, so its backups would be in two places there.
- **Leaving test folders to the README,** or to a rule in Debug builds alone, as ADR-0008's is. But one missed line is enough, and a Release build can run on a test folder too (ADR-0020).

## Consequences

- **A wrong file that's longer stays until someone deletes it,** such as a copy on the drive that a program has written to. The next Close Out used to replace it. Now it warns, and once the file is deleted, the next one copies the register's there again.
- **A backup that has grown on the register replaces both copies,** such as one opened in a program that writes to it. On one register, that's the only way left for a good copy to be replaced, on the drive as on the NAS.
- **Nobody is told until they read the log.** Neither the checklist nor the status bar shows it, so a disk that's failing can go unnoticed until then.
- **Damage that keeps the length isn't noticed,** and neither is anything wrong with a copy that the register no longer has the backup for. A copy that stops partway doesn't get to the rest that night.
- **A drive or a NAS that doesn't have a damaged backup yet is given it,** with no Warning from there, since the two are the same length. With the whole one back on the register, the next Close Out replaces it.
- **The store's own folder can only ever be `C:\Rewind`.** Rewind doesn't start on `D:\Rewind`. With another name it would start, but with a new folder on the drive and no NAS (ADR-0020). Moving the store's folder means changing these rules first.
- **`C:\Rewind` has to be written plainly,** in any capitals and with either slash. `C:\RewindDev\..\Rewind` and `\\?\C:\Rewind` are the same folder, and every build refuses them. ADR-0008 lets a Debug build through to the store's data by those two, so that gap is closed. A link to `C:\Rewind` that has another name still isn't caught.
- **Two PCs that each have a `C:\Rewind` still share a folder on a drive that goes between them.** Each sees only its own.
- **Some of what the older ADRs say isn't true any more.** ADR-0020's decision stands, but its consequences say of a backup that has shrunk that "the log doesn't say so", and that on the drive it "still replaces the good copy". Now the log says so, and the drive keeps its copy. ADR-0013's say that a test folder named `Rewind` shares the store's folder, and that a changed backup replaces the drive's copy whenever its length has changed. Now no such folder starts, and the backup has to have grown.
- **The Overview, the Coding Standards and the Build Plan change when the three documents next catch up.**
