# rewind

Windows 98–style register for our family’s home video store: .NET 10, Blazor in WinForms, SQLite, STM32 counter hardware.

## Run it

Rewind runs on Windows 10 or 11 with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and the WebView2 Runtime, which Windows 11 already has.

Its five sound files aren't in Git (GIT-6), so on a new PC, first copy them into `src/Rewind.Register/Sounds`; [its README](src/Rewind.Register/Sounds/README.md) lists them. Without them Rewind still runs, silently, and logs a warning for each missing sound.

In PowerShell, from the repo root:

```
$env:Paths__Root = 'C:\RewindDev'
dotnet run --project src/Rewind.Register
```

That's a Debug build, made for trying Rewind without the counter hardware: the scan simulator sits above the status bar (see [Barcode scanner](#barcode-scanner)), and the Store Manager screen (F5) has a Diagnostics panel for trying sounds, dialogs and crashes. Intake (F4) also needs TMDB's token; see [TMDB](#tmdb).

Rewind keeps its database, backups and logs under one folder: `C:\Rewind`, or the full path in the `Paths__Root` environment variable. `C:\Rewind` is the register's own folder, with the store's real data, so a Debug build refuses it: without `Paths__Root`, it says "Rewind can't start" and closes. No build starts on another folder named `Rewind`, in any capitals, such as `D:\Rewind`: its backups would go into the store's own folder on [the backup drive](#the-backup-drive) ([ADR-0022](docs/adr/0022-the-longer-copy-of-a-backup-stays.md)). Set `Paths__Root` in the same window as `dotnet run`. Visual Studio's Run button sees it only if Visual Studio was started from that window, such as with `devenv Rewind.slnx` in a Developer PowerShell.

While Rewind is open, the PC doesn't go to sleep by itself: Rewind keeps the speakers awake, so no sound comes late ([ADR-0017](docs/adr/0017-sounds-mix-into-one-open-output.md)).

Until the mini PC arrives, the store itself runs from `main` on the desktop PC, in a window where `Paths__Root` isn't set. Installing tagged releases, as [Release to the register](#release-to-the-register) describes, starts with the mini PC.

```
dotnet run -c Release --project src/Rewind.Register
```

`$env:Paths__Root` lasts as long as its PowerShell window. A Release build started from a window that set it would run movie night on the test folder, with nothing to stop it, so first run `Remove-Item Env:Paths__Root`, or use another window. The status bar shows any folder but `C:\Rewind`, such as `Data: C:\RewindDev`, so check it before you open the store.

## Barcode scanner

Rewind reads a USB barcode scanner in serial (COM) mode and finds it by its USB IDs, never by its COM number (HW-2). The IDs live in `src/Rewind.Register/appsettings.json`. For example, for the TEEMI TMSL-77:

```json
"Scanner": { "VendorId": "2DD6", "ProductId": "212A", "BaudRate": 115200 }
```

Device Manager shows them in the scanner's Properties, on the Details tab under Hardware Ids, as `USB\VID_2DD6&PID_212A`. A scanner with its own USB serial port ignores the baud rate; a USB-to-serial bridge passes it on.

The status bar shows the last scan, with the member's name when it's someone's member card, or the snack's name when it's a snack's code, whether the scanner is ready, missing or busy, the day of the last backup, such as **Last backup: Fri, Oct 23**, and, once [the NAS](#the-nas) is set up, the day of the last copy to it. Busy usually means another program, such as PuTTY, has the port open.

In Debug builds, the row above the status bar is the scan simulator (TEST-5): type what a barcode holds, such as `RV-00042`, and press Enter. It arrives just like a real scan.

### The TEEMI TMSL-77

The scanner keeps its own settings, so a new PC needs only the driver.

- **Driver:** TEEMI's Virtual COM driver, from [teemistore.com/download](https://www.teemistore.com/download/) under "Activate USB virtual COM Port Feature on 2D Wired Scanners". Keep a copy of the installer with the backups, in case the link disappears.
- **Settings,** for a new scanner or after a factory reset: scan that page's Virtual COM barcode, then these from the printed manual: **Add CR** (`090200.`), **Good Read Beeper OFF** (`0502100.`), so only Rewind beeps, and **Enable UPC-E0 Expand** (`0212031.`). Expansion is off from the factory, and without it a UPC-E, the 8-digit short form of a UPC-A, arrives as 8 digits, which Rewind treats as unknown.
- **Factory reset:** **Restore All Factory Defaults** (`0D0100.`) puts it back in keyboard mode with no suffix.
- **Never scan** "remove the initial zero" (`0211030.`): it shortens a UPC-A to 11 digits, which Rewind treats as unknown.

## Intake

Intake (F4) turns a DVD into a labeled case on the shelf: a scan of the DVD's factory barcode asks UPCitemdb what the product is called, that title is searched for on TMDB, where the clerk picks the movie, or each movie of a box set, and a scan of the next store label puts the case on the shelf. Nothing is saved until that label scan ([ADR-0005](docs/adr/0005-intake-saves-at-the-label-scan.md)).

### UPCitemdb

Rewind looks barcodes up on [UPCitemdb](https://www.upcitemdb.com/)'s free plan, which needs no signup and no key. It allows 100 lookups a day and 6 a minute, counted by internet address, so another computer on the store's Wi-Fi spends the same 100. Rewind saves every answer in the database's `UpcLookups` table, so a barcode it has looked up before costs no other lookup. "Not found" is saved only when UPCitemdb itself says so, and only for 30 days, since UPCitemdb keeps growing.

Lookups go one at a time, at most 6 in any minute: a quick run of scans goes straight through, and a seventh waits its turn while the screen says for how long. Esc stops a lookup, and the clerk types the title instead; with nothing to stop or close, Esc starts over, so a DVD scanned by mistake doesn't lend its barcode to the next title typed. When UPCitemdb says Rewind is asking too fast, Rewind asks nothing for a minute; when the day's lookups are used up, nothing until UPCitemdb's Retry-After says they're back, and Intake says when that is. When UPCitemdb is busy, offline or out of lookups, Intake asks the clerk to type the title. That answer isn't saved, so the next scan of the barcode asks again.

Before searching TMDB, Rewind drops words such as DVD, Widescreen and Special Edition from the product's title, and anything in brackets, so "Tommy Boy (DVD)" becomes "Tommy Boy", and it puts a product list's "Matrix, The" back as "The Matrix". It cleans each title as it reads it from `UpcLookups`, so a better word list in `ProductTitles` cleans the answers already saved too.

To try it in a Debug build, open Intake (F4), type a 12-digit UPC such as `032429258373` into the scan simulator and press Enter: the title box fills in with Tommy Boy, and the list opens. Press Enter on Tommy Boy, then type the store label `RV-00042` into the scan simulator and press Enter, and the case goes on the shelf. Each factory barcode Rewind hasn't seen before spends one of the day's 100 lookups.

With the log at Debug (see [Logs](#logs)), each lookup has a line with the barcode, what UPCitemdb answered and how many lookups it says are left. A barcode answered from `UpcLookups` gets a line saying so, a lookup that waits its turn says for how long, and after a refusal the log says until when Rewind asks nothing.

### TMDB

Intake finds each movie on [TMDB](https://www.themoviedb.org/), and the TMDB refresh fetches it again later. Both need TMDB's **API Read Access Token**: the long one on the API page of the TMDB account's settings, not the 32-character API Key. The token is a secret, so it never goes in Git or in `appsettings.json` (SEC-1). Rewind starts without it: Intake then says it can't reach TMDB, and the refresh waits until it's there.

- **On a development PC,** keep it in dotnet user-secrets, which Debug builds read:

  ```
  dotnet user-secrets set Tmdb:AccessToken <token> --project src/Rewind.Register
  ```

- **On the register,** keep it in `C:\Rewind\keys\secrets.json`. Only the Counter account should be able to open the `keys` folder, and that account comes with the mini PC. Until then the register runs under the desktop PC's everyday account, and only that account, SYSTEM and Administrators can open the folder.

  ```json
  { "Tmdb": { "AccessToken": "<token>" } }
  ```

Every build reads `keys\secrets.json` under its own root. So a Debug build on `C:\RewindDev` reads `C:\RewindDev\keys\secrets.json`, which is the easy way to give a test folder the token without user-secrets. When both have it, user-secrets win.

Rewind reads the token once, as it starts, so restart it after setting or changing the token. It won't start with a `secrets.json` that isn't valid JSON, or with a token that has a space in it, such as `Bearer` pasted in front: a message box says why. When TMDB refuses the token, Intake says the token isn't set up, and the log says TMDB refused it.

Rewind saves each movie's poster in `C:\Rewind\data`, named for the movie's TMDB ID: `posters\948.jpg` at 342 pixels wide for the register's screens, and `thumbs\948.jpg` at 154 for Ask the Clerk's list and for the phone catalog, whose format [catalog-json.md](src/Rewind.Core/CloseOut/catalog-json.md) sets out. Posters aren't in Git (GIT-6) or in the backups, which hold only the database.

The TMDB refresh keeps every movie's details and poster up to date, because TMDB's terms let Rewind keep nothing of theirs for more than six months ([ADR-0018](docs/adr/0018-a-refresh-fetches-all-of-a-movie-or-changes-none-of-it.md)). It runs by itself in the background, a minute after Rewind starts and once after each Close Out. Each run takes the movies whose details are more than five months old, and any with a poster file missing, and fetches everything TMDB has for them again, one movie at a time. It never touches a movie entered by hand, or anything the family entered, such as the watch log, the cases and the shelves. Where TMDB has nothing any more, the movie keeps what it has. With no internet or no token, the movies wait for the next run.

To try it in a Debug build, shut Rewind down and delete one movie's two poster files from the test folder, such as `C:\RewindDev\data\posters\948.jpg` and `C:\RewindDev\data\thumbs\948.jpg`. Start Rewind again, and a little over a minute later both files are back, and the log has a line for the run (see [Logs](#logs)).

## Checkout

Checkout (F1) takes a sale from the member's card to the change due. The open sale lives on the screen, and nothing of it is saved until the cash completes it, so Esc or leaving the screen loses only the open sale. The member's late-fee draw stands either way, and a fee is charged once per draw ([ADR-0010](docs/adr/0010-a-late-fee-is-charged-once-per-draw.md)).

To try it in a Debug build, first add a member and a snack in the Store Manager (F5), and shelve a case in Intake (F4). Then open Checkout (F1), type `MEM-001` into the scan simulator and press Enter, then `RV-00042`, then `CON-POPCORN`. Type `10` in the Cash tendered box and press Enter: the screen shows the change and how to count it back.

## Return

Return (F2) puts a returned case back on the shelf and asks who watched it. The scan checks the case in at once, so it's back whatever the clerk does next. Save then puts each person's stars in the watch log, which each rented movie gets once. Skip saves nothing, and neither does leaving the screen, so scanning the case again asks again, for as long as nobody has answered for its last rental ([ADR-0012](docs/adr/0012-a-return-is-saved-at-the-scan-and-its-watch-log-once.md)).

To try it in a Debug build, carry on from Checkout's: open Return (F2), type `RV-00042` into the scan simulator and press Enter. Rewind chimes, says the case is back on the shelf and asks who watched. Type `5` in the member's list and press Enter: the screen says the movie is in the watch log, with 5 stars. Scan `RV-00042` again, and Rewind says it's already on the shelf.

## Ask the Clerk

Ask the Clerk (F3) searches the catalog. The clerk types part of a title, part of an actor's or the director's name, or a year, or picks a genre, a rating or one of tonight's shelves, in any mix, and presses Enter. Each movie found shows its thumbnail, year and rating, and whether a case of it is **On the shelf** or **Checked out**. With nothing typed or picked, it lists the whole catalog. Esc on the list goes back to the Look for box, which keeps what was typed, so typing adds to it. Esc twice starts a new search. A search only reads: the one thing F3 saves is a movie's shelves, below.

It lists each movie that has a case that isn't retired, as the phone catalog does, once however many cases it's in, so a movie whose cases are all retired isn't there. A filter never matches what isn't known: a movie with no year isn't from 1978, and one with no rating isn't rated R. The list shows the first 50, A to Z by title, and when more match, the line above it says to type more.

Letter case doesn't matter from A to Z, but accents do: `amelie` doesn't find *Amélie*, and neither does `AMÉLIE` ([#100](https://github.com/eparr12/rewind/issues/100)). Type a part without the accent instead, such as `lie`.

The **Shelf** list holds tonight's shelves: each seasonal shelf that's in season tonight, by name, then each active member's Staff Picks, by the member's name. Tonight is the movie night's day, as on the Shelves tab (see [Shelves](#shelves)). The list is read as F3 opens, so a shelf that comes into season while F3 is open is there the next time it opens. Picking a shelf finds only the movies on it, and the other boxes narrow it as they do without one. When a shelf alone finds nothing, the line says nothing is on it yet, and how to put a movie there.

Enter or a double-click on a movie opens its shelves in the list's place, with its watch log beside them. The shelves have a checkbox for each active seasonal shelf, with its dates, then each active member's Staff Picks, with the ones the movie is on ticked. A seasonal shelf is there in season or not, so a movie can go on a shelf before its season comes round, such as the Christmas shelf in October. A deactivated shelf, or a deactivated member's Staff Picks, isn't there, and keeps its movies until it's reactivated. Space ticks and unticks, Enter saves, and Esc cancels. Anyone at the register can put a movie on any shelf ([ADR-0015](docs/adr/0015-staff-picks-and-seasonal-shelves-share-one-table.md)), and Rewind's log names each shelf a movie goes on or comes off.

After a save, the line names the shelves the movie is on now, and the cursor goes back to its row. The list isn't searched again, so it stays as the search left it, with the clerk's place in it, even when the movie has just come off the shelf that was searched. Press Enter in the search to see the shelf as it is now.

The **Watch log** box says who watched the movie: a row for each person each time they watched it, with the night, their name and their stars, the newest night first. A night is the day it opened, so a viewing stays on the night the movie was rented, even when the case came back past midnight or its watch log was filled in days later. The line at the top is the family's average, over the stars people gave. Someone who watched and gave none reads **Didn't say**, and doesn't count in it. The box is only for reading: Tab reaches its list after Cancel, and the arrow keys then scroll it. Esc there closes both boxes, with nothing saved. A movie whose cases are all retired isn't in the search, so its watch log can't be opened here.

The **Can't decide?** box picks a movie that's on the shelf now. It's under the line whenever neither a search's answer nor one person's watch log is showing: as F3 opens, once Esc clears a search or closes a log, and after a search that didn't run, such as one for a year that isn't one. A search that runs takes its place, whatever it finds. Click **Spin**, or press Enter in the box, and titles go by for about four seconds, each with a tick, slowing down until they land on tonight's movie. The line then says to press F1 to check it out, or Enter to spin again.

Four limits, alone or together, say what can win, and only movies that fit them go by:

- **Genre:** a movie of that genre.
- **Minutes, at most:** a movie that runs that long or less, from 1 to 600. 100 lets in a 100-minute movie.
- **Rating, at most:** a movie with that rating or a milder one. PG lets in G and PG.
- **Shelf:** a movie on that one of tonight's shelves, which are the ones in the search's list.

A movie whose runtime isn't known never wins while the minutes are set, and one whose rating isn't known never wins while the rating is. Every movie that fits has the same chance, even one in two cases, except that the same one never wins twice running while another fits. F3 remembers the last one only while it's open. When just one movie fits, the spin lands on it at once and the line says so, and when none does, the line says to change one of the four.

Esc stops a spin with nothing picked, and so does leaving F3. While it spins, a search, a scan, **Show** or another Enter does nothing. Once it has landed, Esc clears the box, and Esc in the search clears both. A spin saves nothing: the movie it lands on is checked out at F1, like any other.

Under the box, **Watch log for** shows what one person has watched. Its list has every member, by name, the deactivated ones too, since what they watched is still the family's history. Pick someone and press Enter, or click **Show**, and their watch log opens in the box's place: a row for each movie each time they watched it, with the night, the movie and their stars, the newest night first. A movie they watched twice is there twice, and one whose cases have all been retired since is still there. The nights and **Didn't say** mean what they do in a movie's watch log, and the line at the top says how many there are in all.

The cursor is in the log as it opens, so the arrow keys, Page Down and End scroll it at once, and the names stay above it, for the next person. Esc in the log or the names goes back: the box is as it was, with its four limits and the movie it landed on, and the cursor is in the names. A second Esc there goes to the Look for box. A search closes the log too. For someone nobody has logged yet, no log opens, and the line says so.

Ask the Clerk takes no scans, with a movie or a watch log open or not. A store label, a member card, a snack or a DVD's barcode brings a dialog that says to press F1 to check out, F2 to return a movie or F4 to add one, then scan again. An unknown barcode plays the error chord, as on every screen.

To try it in a Debug build, carry on from Return's: open Ask the Clerk (F3), type `farley` and press Enter. The list shows Tommy Boy, found by Chris Farley's name in its cast, On the shelf. Check it out again at F1, then search again at F3: it says Checked out. Type `78` in the Year box and press Enter, and the line says the year is four digits or blank.

Then put Tommy Boy on the member's Staff Picks: press Esc, type `farley` and press Enter, then press Enter on Tommy Boy. Its shelves open with nothing ticked: any seasonal shelves from the Shelves tab, then the member's Staff Picks, such as Dad's Staff Picks for a member named Dad. Press Tab to the Staff Picks if seasonal shelves come first, tick it with Space and press Enter. The line names the shelf, and the cursor is back on Tommy Boy. Press Esc twice, pick the Staff Picks in the Shelf list and press Enter: Tommy Boy is on it. Press Enter on it, press Tab to the Staff Picks as before, untick it with Space and press Enter: the line says its shelves are none, and Tommy Boy stays in the list until the next search.

Then let Rewind pick. That takes three movies on the shelf, one with its minutes unknown. Scan `RV-00042` at Return (F2), which puts Tommy Boy back. At Intake (F4), type `casper`, press Enter, press Enter on Casper (1995), and scan `RV-00043`. Then click **Can't find it? Enter by hand**, type `Camping Trip` as the title, leave the rest blank, press Enter, and scan `RV-00044`.

Open Ask the Clerk (F3) and click **Spin**: the titles tick by, slow down and land on one of the three. Press Enter a few more times, and it never lands on the same one twice running. Type `100` in the minutes box and press Enter a few times: Camping Trip never goes by, and Casper, which runs 100 minutes, still wins. Pick PG as the rating and press Enter: only Casper fits, since Tommy Boy is PG-13, so it lands at once. Type `10` as the minutes and press Enter: nothing on the shelf fits. Type `9O`, with a letter O, and press Enter: the line says what the minutes take. Press Esc to clear the box, then click **Spin** and press Esc in the middle: the ticks stop at once, and nothing is picked.

Last, look at the watch log. Press Esc, type `farley` and press Enter, then press Enter on Tommy Boy: beside its shelves, the watch log says the family gives it 5.0 stars, from 1 rating, and has a row for the 5 stars from Return's steps. Press Tab until the list has a dotted line around it, then Esc, and both boxes close. Press Esc twice, type `casper` and press Enter twice: nobody is in Casper's watch log yet.

Then rate Casper 5, 5 and skipped. That takes three members, so add two more on the Store Manager's **Members** tab (F5), with the cards `MEM-002` and `MEM-003`. At Checkout (F1), scan `MEM-001` and `RV-00043`, type `10` and press Enter. At Return (F2), scan `RV-00043`. The lists go by name: type `5` for the members with the cards `MEM-001` and `MEM-002` and `W` for the one with `MEM-003`, with Tab between them, and press Enter. Open Ask the Clerk (F3), type `casper` and press Enter twice: the family gives it 5.0 stars, from 2 ratings, and the list has a row for each of the three, with **Didn't say** for the one who gave no stars.

Then look at one person's watch log. Press Esc three times, and the **Can't decide?** box is back, with the names under it. Pick the member with the card `MEM-001` in **Watch log for** and press Enter: Casper and Tommy Boy are there, with 5 stars each, and the line says there are 2 in all. Pick the one who gave Casper no stars and press Enter: their log takes its place, with **Didn't say** for Casper. Press Esc, and the box is back, with the cursor in the names. Press Esc again, and it's in the Look for box.

Last, watch a movie twice. At Checkout (F1), scan `MEM-001` and `RV-00043`, type `10` and press Enter. At Return (F2), scan `RV-00043`, type `4` in that member's list and press Enter. On the **Members** tab (F5), add a member with the card `MEM-004`, and deactivate the one with `MEM-002`. Open Ask the Clerk (F3), pick the member with the card `MEM-001` in **Watch log for** and press Enter: Casper is there twice, with 4 stars and with 5. Pick the deactivated one and press Enter, and their log opens as before. Pick the new one and press Enter: the line says they have no movies in the watch log yet, and no log opens.

## Close Out

At closing, the clerk presses **Close Out Register** on the Store Manager screen (F5), then Enter for OK. Rewind closes the movie night, backs up the database, writes the phone catalog to the outbox and copies the backups to the backup drive. Once [the NAS](#the-nas) is set up, it copies the backups, [the phone app](#the-phone-app) and the catalog there too. Then it shows a checklist of what that came to ([ADR-0013](docs/adr/0013-close-out-needs-no-open-night-and-its-files-are-its-record.md)). It asks first, since a Close Out by mistake ends the night early, and the next member card opens another, where each member draws a late-fee card again. While it runs, the screen says **Closing out the register...** and its buttons are off, Shut Down included, so nobody shuts Rewind down before the backup is made. Close Out doesn't shut Rewind down: Shut Down is the next button. The [TMDB refresh](#tmdb) starts in the background once Close Out is done. It has no line on the checklist, and it's fine to press Shut Down while it runs: Rewind closes at once, and the next start does the rest.

The checklist has a line for each step, in order:

- **The night:** "The movie night is closed", or "No movie night was open". A night opens with the first member card scanned at Checkout, so a night of returns only, or a second Close Out the same night, has none to close. That's no problem: the line is ticked either way, and the rest still runs.
- **The backup,** by its file name, such as `rewind-2026-10-23-2215.db`.
- **The phone catalog,** with how many movies it lists.
- **The backup drive:**
  - "Copied 3 backups to the backup drive E:\", which now has every backup. Each Close Out makes its backup before the copy, so a second Close Out the same night copies its own: "Copied 1 backup". With two drives the number is the total, so one backup copied to both counts twice.
  - "The backup drive E:\ already had every backup": there was nothing new to copy, as when the night's backup wasn't saved.
  - "No backup drive is plugged in": plug it in and press Close Out Register again.
  - "Rewind couldn't copy to the backup drive E:\": the drive is full or read-only, or it was pulled out partway. See [The backup drive](#the-backup-drive).
  - "Copying to the backup drive stopped partway": something on the register stopped the copy, such as another program holding a backup open. The newest backup goes first, so tonight's may be on the drive already, and the next Close Out copies whatever the drive is missing.
- **The NAS,** once it's set up:
  - "Copied 1 backup and the phone catalog to the NAS."
  - "Copied the phone catalog to the NAS, which already had every backup": there was no new one to send, as when the night's backup wasn't saved.
  - "The NAS didn't answer", or "Copying to the NAS stopped partway": as a rule there's nothing to do, since the next Close Out catches up.
  - "Rewind couldn't be sure it was our NAS, so it copied nothing", or "The NAS didn't let Rewind in": tell the Store Manager, who finds what to do under [The NAS](#the-nas).

  Without a tick, the line also says when the last full copy was, such as "The last full copy was Fri, Dec 18." When that's more than 14 days ago, or there's been none yet, the line is dark red and always says to tell the Store Manager.

When everything worked, every line is ticked, and the checklist plays nothing. When something didn't, it's a warning, with the error chord, and each line without a tick says what to do: plug the drive in, tell the Store Manager, or nothing, when the next Close Out catches up by itself. The log then has a warning that says why (see [Logs](#logs)). Only closing the night can fail a Close Out. Nothing else has happened then, and the error dialog shows instead of the checklist.

### Backups and the outbox

Each Close Out makes a backup in `C:\Rewind\backups` (see [Restore a backup](#restore-a-backup)). The register keeps its newest 30, and each Close Out deletes the older ones after its copies to the drive and the NAS, so a backup on its way out reaches whichever of them is there. That's 30 backups, not 30 nights: a second Close Out the same night, or the backup Rewind makes before a migration, takes one of the 30 too. The drive and the NAS keep every backup they're given.

The status bar shows the day of the newest backup, such as **Last backup: Fri, Oct 23**, or **No backup yet**. That's the last movie night, or the day after when its Close Out ran past midnight. An older day means a Close Out was skipped, or its backup failed. The day of the last NAS copy is beside it, once [the NAS](#the-nas) is set up.

A night nobody closed out ends by itself at the first member card scanned at Checkout more than 16 hours after it opened, such as at the next movie night. That card opens a new night, where each member draws a late-fee card again, and a late fee left unpaid on the old night is never charged ([ADR-0014](docs/adr/0014-a-night-nobody-closed-ends-at-the-next-nights-first-card.md)). Nothing is backed up then: the new night's Close Out backs up both, and the log has a warning that names the night that ended by itself and when it opened (see [Logs](#logs)).

Close Out also writes the phone catalog to `C:\Rewind\outbox`: `catalog.json`, which lists every movie with a case that isn't retired, and a small poster for each in `outbox\thumbs`. It holds movies only, never anything about the family (SEC-2). From the outbox it goes to [the NAS](#the-nas), once that's set up, for [the phone app](#the-phone-app). [catalog-json.md](src/Rewind.Core/CloseOut/catalog-json.md) sets out its format.

Once the new `catalog.json` is in place, Close Out deletes every file in `outbox\thumbs` that the catalog doesn't name, such as a poster that a TMDB refresh has replaced ([ADR-0019](docs/adr/0019-a-thumbnails-name-changes-with-its-picture.md)). So don't keep anything of your own in that folder.

### The backup drive

The backup drive is any drive with an empty file named `REWIND-BACKUP.txt` in its top folder, such as `E:\REWIND-BACKUP.txt`, so Rewind never writes to a stray flash drive. A USB stick or a USB hard drive will do. The register's own disk never counts, file or not. To mark one, plug it in, then in PowerShell, with the drive's letter in place of `E:`:

```
New-Item E:\REWIND-BACKUP.txt
```

In File Explorer, turn on **File name extensions** under **View** first. Otherwise Windows hides the `.txt` a new text file already has, so typing `REWIND-BACKUP.txt` names it `REWIND-BACKUP.txt.txt`, and Rewind doesn't find it.

Close Out copies each backup the drive doesn't have yet into a folder named for the register's root folder: `E:\Rewind\backups` for `C:\Rewind`. So a night without the drive is made up the next time it's plugged in at Close Out, as long as the register still has those backups: a drive that's away for more than 30 misses the oldest. With two backup drives, each gets every backup.

The drive has a backup when it has a file of that name that's no shorter than the register's ([ADR-0022](docs/adr/0022-the-longer-copy-of-a-backup-stays.md)). So a copy that was cut short there is replaced, and one that a failing disk has cut short on the register never replaces the drive's good copy. The log then has a warning at each Close Out until someone puts it right: see [If a backup and its copy differ](#if-a-backup-and-its-copy-differ).

Rewind never deletes a backup from the drive, so one day it fills up. From then on, the checklist says Rewind couldn't copy to the backup drive. Move the oldest backups somewhere safe, or mark a new drive. On the drive, a file whose name ends in `.partial` is a copy cut short, such as by pulling the drive out. It isn't a whole backup, so never restore it: the next Close Out with the drive writes that backup again while the register still has it, and you can delete the `.partial`.

To try it in a Debug build on `C:\RewindDev`, press F5, then **Close Out Register** and Enter. With no backup drive, the checklist says to plug it in, and `C:\RewindDev\backups` and `C:\RewindDev\outbox` have the night's files. A marked drive gets them in `E:\RewindDev\backups`, named for the test folder, so a test's backups never sit among the store's.

### The NAS

Once our NAS is set up, each Close Out sends it whatever it's missing, over SFTP ([ADR-0020](docs/adr/0020-the-nas-gets-what-its-missing-and-the-catalog-last.md)). So a night with the NAS off is made up at the next Close Out, as long as the register still has those backups: a NAS that's away for more than 30 of them never gets the oldest. It sends, in this order:

1. Each backup the NAS doesn't have, newest first, into its `backups` folder.
2. Each thumbnail that `catalog.json` names and the NAS doesn't have, into `catalog/thumbs`.
3. [The phone app](#the-phone-app), all of it every time, into `catalog`, with `sw.js` last of its files ([ADR-0024](docs/adr/0024-close-out-puts-the-phone-app-on-the-nas.md)). A phone looks for a new version only by whether `sw.js` has changed, so by then the rest of it is there.
4. `catalog.json` itself, every time, into `catalog`. It goes last, so a phone never reads one that names a picture the NAS doesn't have, and one in a new format comes after the app that knows it.

Then it deletes every file in the NAS's `catalog/thumbs` that `catalog.json` doesn't name, so don't keep anything of your own in that folder. It deletes nothing else there, apart from the start of a file that the NAS refused partway: the NAS keeps every backup, and any file that has left the phone app.

To set it up, get the NAS ready first, as Build Plan 7.1 says. Then the register needs its private key for the NAS, with no passphrase, in `C:\Rewind\keys\nas`, and the NAS's settings in `C:\Rewind\keys\secrets.json`, beside [TMDB's token](#tmdb):

```json
{
  "Tmdb": { "AccessToken": "<token>" },
  "Nas": {
    "Host": "192.0.2.10",
    "HostKeySha256": "MadeUp+For/This+Readme/And+Not/Any+Real/NAS"
  }
}
```

- **`Host`** is the NAS's name or address. With none, there's no NAS: the checklist has no line for it, and the status bar no field.
- **`HostKeySha256`** is the fingerprint of the NAS's Ed25519 host key, which is how Rewind knows our NAS from any other machine (SEC-4). Read it on the NAS itself, and leave out the `SHA256:` in front of it:

  ```
  ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub
  ```

- **`Port`** and **`User`** go in only when they aren't 22 and `rewind-upload`.

Rewind reads the settings once, as it starts, so restart it after a change. It won't start with one it can't use, such as a fingerprint that still has its `SHA256:`: a message box says why.

When the checklist says to tell the Store Manager about the NAS, the log has a warning with the details (see [Logs](#logs)). What to do goes by how the line starts:

| The line starts | What to do |
| --- | --- |
| The NAS didn't answer. | Check that the NAS is on and plugged in, and that `Host` is still its address. |
| Copying to the NAS stopped partway. | The log says why: the NAS went away or is full, or one of the register's own files couldn't be read, such as a backup another program has open. Put that right, and the next Close Out sends the rest. |
| Rewind couldn't be sure it was our NAS, so it copied nothing. | Read the fingerprint on the NAS again. If it hasn't changed, another machine may have the NAS's address, so check `Host`. Change `HostKeySha256` only when the NAS has a new key for a reason you know of, such as a reinstall. |
| The NAS didn't let Rewind in. | Check that `keys\nas` is still there, and that its public half is still on the NAS, where Build Plan 7.1 put it. |

A NAS that's off holds the checklist up for 5 seconds, and one that goes silent partway for about 6, or 11 at worst.

The status bar shows the day of the last copy that put everything on the NAS, such as **Last NAS copy: Fri, Oct 23**. That's dark red once it's more than 14 days ago, and so is **No NAS copy yet** ([ADR-0021](docs/adr/0021-the-last-nas-copys-time-is-a-file-in-the-outbox.md)). The register keeps the time in `C:\Rewind\outbox\last-nas-copy.txt`, which never goes to the NAS.

Rewind reads no file back from the NAS. A backup or a thumbnail that has the right name and is no shorter than the register's counts as there. So to mend one with the wrong bytes, delete it on the NAS, and the next copy sends it again, as long as the register still has it. The phone app's files and `catalog.json` go every time, so the next copy mends those by itself. When the register's is the shorter one, the log has the same warning as for the backup drive, for a thumbnail too: see [If a backup and its copy differ](#if-a-backup-and-its-copy-differ).

Only `C:\Rewind` copies to the store's NAS. In any other folder, `Host` has to be this PC, as `127.0.0.1`, `::1` or `localhost`, or Rewind doesn't start. So a test never puts its catalog on the family's phones, even with a copy of the store's `secrets.json`.

To try a copy in a Debug build on `C:\RewindDev`, run a NAS to test against in WSL, which needs `openssh-server` for it:

1. In PowerShell, make the test folder a key of its own. Press Enter twice, for no passphrase:

   ```
   New-Item C:\RewindDev\keys -ItemType Directory -Force
   ssh-keygen -t ed25519 -f C:\RewindDev\keys\nas
   ```

2. In WSL, from the repo's folder, start the NAS. It prints the `Nas` section for `C:\RewindDev\keys\secrets.json`, which goes inside the file's outer braces, as above. It keeps what it's sent in `~/test-nas/files`:

   ```
   sh tools/test-nas.sh ~/test-nas 2222 /mnt/c/RewindDev/keys/nas.pub
   ```

3. Start Rewind, press F5, then **Close Out Register** and Enter. The first copy can take half a minute, which is WSL's network and not Rewind.
4. Ctrl+C in the NAS's window unplugs it, and the same command brings it back. Ctrl+Z freezes it, so Rewind waits the whole 5 seconds, until `fg` lets it go on.

## Store Manager

The Store Manager screen (F5) holds the grown-up jobs: printing store labels, member cards and the concession menu, keeping the family's members, setting the prices, keeping the concession bar's snacks, and keeping the seasonal shelves. The clerk handbook leaves them out, since it's written for the kids (DOC-6), who use F5 at closing to close out the register and shut Rewind down (see [Close Out](#close-out)).

### Printing

F5 opens on the **Printing** tab. Click **Print 30 labels**, for Avery 6460 sheets, or **Print 10 member cards**, for card stock. In the print window, print 1 copy at Scale 100, with headers and footers off and the margins as they are, never "fit to page". Press **Print**, then **Done** once the sheet is out.

If the sheet didn't print, or jammed, press **Print this sheet again**, which prints the same numbers. Use it only then. Reprinting a sheet that did print, or printing two copies, puts each number on two labels, and Intake refuses the second case a number goes on (ADR-0006). Stay on the screen until the sheet has printed: leaving drops the sheet, and its numbers are skipped.

The first time a printer prints labels, print a sheet on plain paper and hold it over a label sheet against a window, to check each barcode sits inside its label. Then print one real sheet and scan a label before printing more: the status bar should say **Store label**, and **Member card** for the first card printed.

Cut out the member cards, write each member's name on the line, and laminate them.

**Print the menu** prints the concession menu: the rental price and the late fee, then each snack on sale with its price and its barcode, and the day it was printed in the footer. Print it as the labels print, then press **Done**. It spends nothing, so if it didn't print, press **Print the menu** again, and print it again whenever a snack or a price changes. The footer's date is how to tell a stale menu from the one on the counter: a price changed after that day means the counter's is wrong. A long menu goes on to a second sheet, with the prices and the date on each. Laminate it, then scan a snack or two from it: the status bar should name each one.

### Members

On the **Members** tab, type the new member's name, then scan their card: Rewind chimes and adds them. **Rename** fixes a typo, since someone new is a new member, with a card of their own. **Deactivate** someone who stops renting, and **Reactivate** brings them back. Rewind never deletes a member (DATA-4), and a card stays with its member for good, active or not (DATA-11), so it can't go to anyone else.

Each member has a Staff Picks shelf, named for them, such as Dad's Staff Picks, which Ask the Clerk (F3) lists and puts movies on (see [Ask the Clerk](#ask-the-clerk)). A rename renames it. A deactivated member's shelf isn't shown on F3, and keeps its movies, so it's shown again with them once the member is reactivated.

### Prices

On the **Prices** tab, type the rental price for one movie and the late fee in dollars, such as 2.00, then press **Save** or Enter. A price runs from 0.00 to 99.99, so 200 typed for 2.00 is refused, and the line under **Save** says which price to fix. Each sale copies the price it charged (DATA-10), so a new price counts from the next sale on. Rewind's log names each price that changed, with its old and new amounts.

### Snacks

On the **Snacks** tab, type a new snack's name and its price in dollars, then press **Add** or Enter. As you type the name, Rewind makes the snack's code from it, such as CON-POPCORN for Popcorn. Check the code before adding: it can't change afterwards, since the concession menu prints it as the snack's barcode. Shorten a long one, such as CON-POP for Fountain pop or SodaStream. Empty the code box, and the code follows the name again as you type it. A code is CON- and 1 to 20 letters, and it stays with its snack for good, even once the snack is deactivated (DATA-11).

**Rename** fixes a typo, and **Change price** sets a new price, which counts from the next sale on (DATA-10). The laminated menu still shows the old price, so the line then says to print the menu again from the **Printing** tab. **Deactivate** a snack that's no longer sold, and **Reactivate** brings it back: Rewind never deletes one (DATA-4). A different snack is a new one, with a code of its own. Rewind's log names each snack added or changed, with its code.

Rewind starts with no snacks. Add the starting menu: Popcorn at 1.00, Fountain pop or SodaStream at 0.75, and Candy at 0.50.

### Shelves

On the **Shelves** tab, type a new seasonal shelf's name. Beside **From**, pick the month it starts in and type the day, and beside **To**, the month and day it ends. Then press **Add** or Enter. A shelf is in season from its first day to its last, both included, every year, so Halloween shows up every October without anyone touching it. A day is a number from 1 to its month's last, and February has 29, since a season has no year: in a year without February 29, a season that ends on it ends on February 28. The line under **Add** says which day to fix when one isn't a day of its month.

A season can run over New Year, such as December 26 to January 6: its last day just comes before its first in the year.

The list says whether each shelf is **In season** tonight. A movie night runs past midnight, so tonight is the day the movie night opened, at its first member card, and the Halloween shelf stays in season until Halloween night's Close Out, not just until midnight. Before the night's first member card, after its Close Out, and once a night nobody closed out is more than 16 hours old, tonight is the register's date ([ADR-0015](docs/adr/0015-staff-picks-and-seasonal-shelves-share-one-table.md)).

**Rename** fixes a typo: a shelf for another time of year is a new shelf, since a shelf keeps its movies. **Change dates** moves a shelf's season. **Deactivate** a shelf that isn't wanted, and **Reactivate** brings it back. A deactivated shelf keeps its movies and its name, and Rewind never deletes a shelf (DATA-4). No two shelves share a name, whatever its letter case from A to Z, so a deactivated shelf is reactivated rather than added again. Rewind's log names each shelf added or changed, with the dates of a new shelf and of each change of dates.

Rewind starts with no seasonal shelves. Start with Halloween, from October 1 to October 31, and Christmas, from December 1 to December 25.

Each member's Staff Picks shelf comes with the member, from the moment they're added on the **Members** tab, and goes by their name, so it isn't listed here.

## Help > About

**Help**, at the right end of the F-keys' row, opens the **About Rewind Video** box over any screen. OK, Enter, Esc and the X all close it, and the screen is just as it was, with any sale still on it.

- **Version 0.4.0, build 3d1b985:** the version is `<Version>` in `Directory.Build.props`, which is the tag this build is for (see [Release to the register](#release-to-the-register)). The build is the first seven characters of the commit Rewind was built from, which the .NET SDK adds by itself: `git show 3d1b985` shows that commit, but nothing says so when files had changed since. The version stays the same from one release to the next, so between releases only the build tells two builds apart. A build made outside Git, such as from a zip of the repo, shows the version alone.
- **Counter firmware: no board connected:** the counter board comes with Phase 5, and its firmware's version goes here then (HW-10).
- **Stuck? The clerk handbook has the steps.** That's `docs/handbook/handbook.html`, printed on one sheet.
- **TMDB's logo and notice:** TMDB asks every app that uses its API to show both. The logo is TMDB's own file, unchanged, since TMDB doesn't allow a change of its color or shape (see [Third-party notices](THIRD-PARTY-NOTICES.md)).

## The phone app

The phone app answers "Do we own it?" in a thrift store with no signal. It's a web page in [phone](phone) that a phone saves the first time it opens it, along with the phone catalog: every movie we own, with its picture, and a search box over the list. It's read-only, and it knows nothing but the movies (SEC-2).

- **The search** finds a title by any part of its words, in any order, whatever the capitals, accents and punctuation. Words can be run together, all of them or some: `starwars hope` finds Star Wars: A New Hope. It reads & as "and". II to X are numbers too, and so are "one" to "thirteen": `rocky 2` finds Rocky II, and `oceans 11` finds Ocean's Eleven.
- **It opens on what the phone has saved,** so it needs no signal. Then it asks the NAS for a newer catalog, and saves that with its pictures. It asks again whenever it comes back into view or the phone comes back online. That takes Tailscale on the phone, at home too. With no answer within 15 seconds, the phone keeps what it has. [ADR-0023](docs/adr/0023-the-phone-app-opens-on-what-it-has-saved.md) has the reasons.
- **The date at the bottom is the day of the Close Out that wrote the catalog,** not the day the phone last asked for it. A movie shelved after that isn't in it.
- **Close Out puts the app on the NAS.** Every build of Rewind has it in a `phone` folder beside `Rewind.Register.exe`, and each Close Out sends all of it to [the NAS](#the-nas), with the catalog. With no app in that folder, the rest goes all the same, and the log has a warning. [ADR-0024](docs/adr/0024-close-out-puts-the-phone-app-on-the-nas.md) has the reasons.
- **A change to the app reaches a phone once the register has it and has closed out,** at the second opening after that. At the first, the phone runs the version it has and saves the new one. It saves only a whole one, and otherwise tries again at the next opening. The version is in the box that the ? opens, so two phones can be compared.

It needs iOS 16 or later, or Chrome 108 or later on Android. On an iPhone, it has to be on the Home Screen: after seven days of use without a visit, Safari deletes what a web page has saved, but never what an app on the Home Screen has ([WebKit's policy](https://webkit.org/tracking-prevention/)).

### Put it on a phone

The NAS has the app once it's set up and the register has closed out. On the phone, with Tailscale on:

1. Open the catalog's address in Chrome, or in Safari on an iPhone. `tailscale serve status` on the NAS shows it.
2. Add the page to the Home Screen: **Share**, then **Add to Home Screen** in Safari, or **Add to Home screen** in Chrome's menu.
3. Open it once from its icon while the phone is still connected. On an iPhone, an app on the Home Screen doesn't share Safari's storage, so the visit in Safari doesn't count. Once the box that the ? opens shows a version, the app is on the phone.

### Try it

It takes Node 22.7 or later (`winget install OpenJS.NodeJS.LTS`) and a folder with a `catalog.json` and its `thumbs`, such as the outbox of a scratch `Paths__Root` after a Close Out.

On this PC:

1. Serve the app with that folder's catalog. Only this PC can reach it, on port 8090 unless another number follows the folder:

   ```
   node tools/serve-phone.js C:\RewindDev\outbox
   ```

2. Open `http://127.0.0.1:8090` in Chrome or Edge. Press F12, then Ctrl+Shift+M for the device toolbar, and pick a phone.
3. Press Ctrl+C in the terminal, then reload the page. It still opens and searches.

On a phone, with Tailscale on both:

1. Start the server as above. Then, in an administrator's terminal, let Tailscale pass it on. A phone saves an app only from an https address, and that's what this makes. Only our own Tailscale network can open it:

   ```
   tailscale serve --bg --https=8444 http://127.0.0.1:8090
   ```

2. [Put the app on the phone](#put-it-on-a-phone), from the address that command prints.
3. Turn on airplane mode, swipe the app away, and open it from its icon again. It opens and searches.
4. Afterwards, delete the app from the phone and stop passing it on: `tailscale serve --https=8444 off`.

### Change it

The files in `phone` are what the phone gets: a build of Rewind only copies them. After changing any of them, run [the phone app's tests](#test). One fails, and says which stamp to put in `phone/sw.js`. A phone looks for a new version only by whether `sw.js` has changed, and saves one only when its files make the stamp. So without the new stamp, a phone that has the app would never get the change, and a new one couldn't save the app at all. A new file goes in `phone` itself, not in a folder, and into the list in `sw.js`.

The change goes out with the register's next build or release, at its first Close Out.

## Screen size

Rewind is laid out for 1024 × 768 (UI-8). On a bigger monitor, set the zoom in `src/Rewind.Register/appsettings.json` to a whole number, such as 2 to draw everything twice as large. Whole numbers keep the pixel fonts sharp.

```json
"Display": { "Zoom": 2 }
```

## Logs

Rewind writes one log file a day to `C:\Rewind\logs`, such as `rewind-20261023.log`, and deletes each one 30 days later (OBS-2). It logs at Information: starts, Shut Downs, each screen the clerk opens, devices coming and going, each Close Out with what each step came to, and every error with its details. A Close Out step that didn't work has a warning that says why. Each TMDB refresh that finds movies due leaves a line, such as "The TMDB refresh ended: movies due 4, refreshed 3", and when it refreshed fewer than were due, a warning or an error above that line says why.

To troubleshoot, set the level to Debug in `appsettings.json`, which on the register sits next to `Rewind.Register.exe`. Debug adds detail such as every scan, how long each sound took to start, and every time the output to the speakers fails. Set it back to Information afterwards: the next release's `appsettings.json` replaces the register's anyway.

```json
"Log": { "MinimumLevel": "Debug" }
```

The other levels are Information, Warning and Error. Rewind won't start with one it doesn't know: a message box says why, then Rewind closes. That reason never reaches the log, because the log needs the setting to start.

## Test

```
dotnet test
dotnet format --verify-no-changes
```

`dotnet test` runs the Core tests (xUnit, over real SQLite files in a temporary folder) and the screen tests (bUnit). CI runs both commands on every push, with the tests on Release. It also builds Debug, whose `#if DEBUG` code nothing else compiles there, builds and runs the firmware parser's C tests with gcc, checks the JavaScript files with Node, checks that the phone app in the build is the one in the repo, runs its tests, and checks that `tools/docx-text.sh` reads the Word files in `docs/` and fails on a file that isn't one. When a tag is pushed, it first checks that the tag matches Rewind's version. [ci.yml](.github/workflows/ci.yml) has those commands.

[The phone app](#the-phone-app) has tests of its own, on Node's test runner:

```
node --test "tests/phone/*.test.js"
```

They need Node 22.7 or later (`winget install OpenJS.NodeJS.LTS`), Chrome or Edge, and nothing from npm. They open the app in a browser that shows no window, with a profile of its own, and serve it a made-up catalog from this PC. They never go near the NAS. With no browser, the ones that need it skip, but on CI that's a failure.

The tests that copy to a real SFTP server start OpenSSH's own, with `tools/test-nas.sh`. That takes Linux, so they skip on Windows, and run on CI and in WSL. To run them on this PC:

1. In WSL, install `openssh-server` and `dotnet-sdk-10.0`. Then turn off the server that Ubuntu starts by itself, since the tests start their own:

   ```
   sudo systemctl disable --now ssh.socket ssh.service
   ```

2. Clone the repo onto Linux's own disk, such as into `~/rewind`, so its builds don't mix with Windows' in `bin` and `obj`.
3. Run `dotnet test` there.

To check the label and card sheets without a printer:

1. Run Rewind with a scratch `Paths__Root`, press F5 and click **Print 30 labels**. In the print window, pick **Save as PDF**, with Scale 100, headers and footers off and the margins as they are, and save the PDF outside the repo. Microsoft Print to PDF doesn't work from Rewind's print window: it says "Print failed", or prints nothing.
2. Open it at 100%: it's one Letter page, with three columns of ten barcodes, centered 1.5, 4.25 and 7 in from the left edge, in rows 1 in apart, the first about 1 in from the top.
3. Scan a barcode off the screen, zoomed in if it won't read: the status bar says `RV-00001 · Store label`. **Print 10 member cards** should give `MEM-001 · Member card`, with cut lines 0.75 in from the left and right edges and 0.5 in from the top and bottom, and a Name line above each barcode. A card someone already has shows their name instead.
4. Do it again with `$env:Display__Zoom = '2'` set first: the PDF should come out the same size, since printing ignores the screen's zoom.

A real printer's first sheet needs a check of its own; see [Printing](#printing).

## Change the database

The schema changes only through EF Core migrations (DATA-5). The tools install once per PC with `dotnet tool install --global dotnet-ef`. After changing an entity or its configuration, add a migration from the repo root, then print the SQL it will run:

```
dotnet ef migrations add AddCases -p src/Rewind.Core -s src/Rewind.Register
dotnet ef migrations script Initial AddCases -p src/Rewind.Core -s src/Rewind.Register
```

The script covers the migrations after the first name, up to the second, so use the migration before yours in place of `Initial`. Read the script before you commit. SQLite can't change most columns, or any CHECK, in place, so EF Core rebuilds the table: it copies every row into an `ef_temp_` table, drops the old one and renames the copy. Check that the copy carries every column across: EF Core can read a renamed property as one column dropped and another added, which empties it.

EF Core builds the new table from the migration's `.Designer.cs` file, the model as it was when the migration was added, and not from `Up()`. So when the script shows a wrong rule, fix the model, then remove the migration and add it again; never edit `Up()` for a rule. A rebuild also runs as at least three transactions, because SQLite can't turn foreign keys off inside one, so the start that applies a migration with more than one operation logs a warning from EF Core, that an operation "cannot be executed in a transaction". That's expected: for HoldRatingToUsRatings it was one line, about its `PRAGMA foreign_keys = 0`. A rebuild for a single CHECK, such as HoldBagToItsCards, logs none, though it can stop partway just the same. A migration that rebuilds a table does nothing else, because an interrupted start then lands in step 5 of [If a migration was interrupted](#if-a-migration-was-interrupted) instead of a restore, so add a new column or table in a migration of its own first.

The tools work on a scratch `design.db` and never touch `C:\Rewind`. Rewind applies new migrations itself when it starts, after a backup. Until a migration has run on the register, `dotnet ef migrations remove -p src/Rewind.Core -s src/Rewind.Register` takes it back out. Once it has run there, never edit it; add another migration instead.

A migration can also move data the new tables need, as AddShelves gives each member already in the database their Staff Picks shelf. That's the one thing `Up()` gets by hand: a `migrationBuilder.Sql` statement after the operations EF Core wrote, with a comment saying it moves data and holds no rule, since raw SQL in a migration never holds one (ADR-0009). It runs in the migration's transaction, so if it fails, the whole migration rolls back and Rewind won't start. The tests can't see the register's rows, so before it ships, try it on a copy of the register's database, taken with Rewind shut down (DATA-14), with `rewind.db-wal` and `rewind.db-shm` copied beside it if they're there, since the three go together, as [Restore a backup](#restore-a-backup) says: `dotnet ef database update --connection "Data Source=<the copy>;Foreign Keys=True" -p src/Rewind.Core -s src/Rewind.Register`. Never give `--connection` the register's own file: the tool migrates with no backup first, since the backup before a migration is Rewind's own, made as it starts (DATA-5). Removing the migration and adding it again drops the statement, so add it back.

### If a migration was interrupted

EF Core holds a lock while it migrates: a row in the `__EFMigrationsLock` table. If Rewind closes in the middle of a migration, after a crash or a power cut, SQLite rolls back the transaction it was in. For most migrations that's the whole migration, but a table rebuild runs as at least three, so it can stop partway (step 5). Either way the row stays. The next start then waits a minute and fails: a message box says the migration lock was still held, and so does the log in `C:\Rewind\logs`. Each start after that makes another backup and fails the same way, until the lock is cleared:

1. Make sure no copy of Rewind is running: Task Manager lists none named `Rewind.Register.exe`. A copy that's still migrating holds the lock for real, and clearing it would let two copies migrate at once.
2. Open the database in the SQLite shell: `sqlite3.exe`, from the sqlite-tools zip for Windows on [sqlite.org/download.html](https://sqlite.org/download.html), with no installer needed.

   ```
   sqlite3 C:\Rewind\data\rewind.db
   ```

3. Clear the lock, then leave the shell:

   ```
   DELETE FROM "__EFMigrationsLock";
   .quit
   ```

4. Start Rewind. It backs up the database again and migrates it.
5. If a start fails with `table "ef_temp_Movies" already exists`, or names another `ef_temp_` table, a rebuild stopped between its first and second transactions. That can be the first failure you see, with no lock to clear: when the second transaction fails without a crash, such as on a full disk, SQLite rolls it back and EF Core releases the lock, but the first transaction's `ef_temp_` table stays. The original table is untouched, because the step that replaces it is the one that didn't run. In the SQLite shell, as in step 2, drop the leftover table, with the name from the message:

   ```
   DROP TABLE "ef_temp_Movies";
   .quit
   ```

   Then start Rewind again.

## Change the docs

The Coding Standards, the Build Plan and the Project Overview live in `docs/` as Word files, and change through a PR like the code. Move the date under a document's title to the day you change it: that date is how the review project's copies are told apart.

Git shows a Word file only as "Binary files differ". To see the text that changed instead, run this once in each clone, in Git Bash:

```
git config diff.docx.textconv "sh \"$(git rev-parse --show-toplevel)/tools/docx-text.sh\""
```

The clerk handbook, `docs/handbook/handbook.html`, is a web page whose own print styles set how big it prints (DOC-6): both sides of one sheet, with movie night on the front. It's written for the kids, so the Store Manager's jobs are in [Store Manager](#store-manager) instead. Open it in Edge or Chrome to see each side as a sheet of paper. Text that runs past a sheet's bottom edge won't fit when it's printed. The page says how to print it.

## Release to the register

The register only ever runs a tagged build (GIT-7).

1. In a pull request, set `<Version>` in `Directory.Build.props` to the release's version, for example `0.1.0`. Help > About shows it (see [Help > About](#help--about)).
2. Run the movie-night checklist on the real counter (TEST-9).
3. On an up-to-date `main` that CI has passed, tag the release and push the tag, for example `git tag v0.1.0` and `git push origin v0.1.0`. The tag is a v and the version, and CI fails one that doesn't match. Delete that tag with `git push --delete origin v0.1.0` and `git tag -d v0.1.0`, then put it or the version right.
4. Copy the five sound files into `src/Rewind.Register/Sounds`. They aren't in Git; see [its README](src/Rewind.Register/Sounds/README.md).
5. Build Rewind and its .NET runtime into one folder:

   ```
   dotnet publish src/Rewind.Register -c Release -r win-x64 --self-contained
   ```

6. Zip that folder and attach the zip to the tag's GitHub release. In PowerShell:

   ```
   Compress-Archive src\Rewind.Register\bin\Release\net10.0-windows\win-x64\publish\* rewind-v0.1.0.zip
   gh release create v0.1.0 rewind-v0.1.0.zip
   ```

7. On the register, shut Rewind down (F5, then Shut Down, then OK). Rename its program folder, the one Task Scheduler starts `Rewind.Register.exe` from, to keep the old version, unzip the release into a new folder with the original name, and start Rewind. If the release adds a migration, Rewind backs up the database before applying it.

The zip includes `appsettings.json`, so a setting changed by hand on the register is lost unless the repo has it too.

It includes [the phone app](#the-phone-app) too, and the first Close Out after the release puts that on the NAS. So when the register goes back to its old version, its next Close Out puts the older app back.

## Restore a backup

Rewind backs up the database at every Close Out, and before it applies a migration, to `C:\Rewind\backups`, in a file named for the local time, such as `rewind-2026-10-23-2215.db`, or `rewind-2026-10-23-2215-2.db` for a second backup in the same minute. The backup drive has a copy of each in its `Rewind\backups` folder, the ones older than the register's newest 30 included (see [Close Out](#close-out)). Once [the NAS](#the-nas) is set up, it keeps a copy of each too, in `/srv/rewind/backups`, for when the PC and the drive are both gone. In `C:\Rewind\backups`, a file whose name ends in `.partial`, such as `rewind-2026-10-23-2215.db.partial`, is what's left of a backup that a crash or a power cut stopped partway, and SQLite's `rewind-2026-10-23-2215.db.partial-journal` can sit beside it. Neither is a whole copy, so never restore one. Rewind leaves them alone, and you can delete them.

Never open or change a backup where it sits, on the register, the drive or the NAS: copy it somewhere else first, and open the copy. A program that opens a database can write to it, and a backup that has grown on the register replaces the copies on the drive and the NAS at the next Close Out. One that has been cut short replaces neither ([ADR-0022](docs/adr/0022-the-longer-copy-of-a-backup-stays.md)).

To go back to a backup:

1. Shut Rewind down (F5, then Shut Down, then OK). Never copy the database while Rewind runs (DATA-14).
2. In `C:\Rewind\data`, move `rewind.db` into a new folder, such as `C:\Rewind\data\before-restore`, along with `rewind.db-wal` and `rewind.db-shm` if they're there. Keep the three together: the `-wal` file can hold changes that aren't in `rewind.db` yet, and SQLite would apply a `-wal` left behind to the restored database and corrupt it.
3. Copy the backup to `C:\Rewind\data\rewind.db`, from `C:\Rewind\backups`, or from the backup drive's `Rewind\backups` folder for a backup the register no longer has, or on a new register. With no drive either, take it from the NAS's `/srv/rewind/backups`. Only an administrator of the NAS can open that folder, so copy the file out with `sudo`.
4. Start Rewind. If the backup is from an older release, Rewind backs it up again and migrates it.

Anything entered after the backup was made isn't in it, but the moved files still have it. An older release may not work with a database that a newer one has migrated, so going back a release also means restoring the backup made just before that migration.

Backups don't hold the movies' posters. On a new PC they download again by themselves, from a minute after Rewind starts, once it has TMDB's token and the internet (see [TMDB](#tmdb)).

### If a backup and its copy differ

When a backup is shorter on the register than on the drive or the NAS, the log has a warning, such as "rewind-2026-10-16-2215.db is 0 bytes on the register and 720896 on the NAS, so one of the two isn't as Rewind made it". The longer one stays. The checklist doesn't show it, since the copying itself worked, and the warning comes back at each Close Out until you put it right:

1. Copy both files somewhere else, into two folders, since they have the same name. On the NAS that takes `sudo`.
2. Open each copy in the SQLite shell, which step 2 of [If a migration was interrupted](#if-a-migration-was-interrupted) says where to get, and ask it both of these:

   ```
   PRAGMA integrity_check;
   SELECT COUNT(*) FROM Movies;
   ```

   A good one answers `ok`, and then how many movies it has. A bad one has another answer to at least one of them: an emptied file still says `ok` to the first.
3. Delete the bad one where it sits, or the register's when both are good. When it's the drive's or the NAS's, the next Close Out copies the register's there again. When it's the register's, put the good one in its place: a drive or a NAS that was given the bad one gets the good one at the next Close Out.
4. When the register's was the bad one and nobody has opened it, its disk may be failing. Check the disk's health, such as with `Get-PhysicalDisk` in PowerShell, which should say `Healthy`. A failing disk can still say that, so replace it if this happens again.

A thumbnail on the NAS, such as `948-2368c0e9.jpg`, can have the warning too. The register's is in `C:\Rewind\outbox\thumbs`. Open copies of both as pictures, and delete the bad one: the next Close Out puts a good one there.
