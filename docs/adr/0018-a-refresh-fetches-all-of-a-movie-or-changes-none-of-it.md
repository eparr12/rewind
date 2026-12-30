# ADR-0018: A refresh fetches all of a movie, or changes none of it

- **Status:** Accepted
- **Date:** 2026-12-29
- **Author:** Ethan

## Context

TMDB's terms let nothing of theirs be kept longer than six months, so the Overview has Rewind fetch a movie again once its details are five months old. Intake has saved when TMDB answered for each movie since Build Plan 2.3, and nothing has used it yet. Backups hold only the database, so nothing brings the posters back after a restore on a new PC, either.

Build Plan 4.5 adds the refresh. It asks for a few stale movies at a time, and for any poster that's missing. Two things about the collection don't fit that:

- **The movies come due together.** Our DVDs, about 50, were entered within weeks of each other. A few on each movie night could miss the six months for the last of them.
- **A poster ages as the details do.** TMDB's limit covers its images too, and downloading only the missing ones would keep the rest for good.

TMDB is also a wiki. Its answer can be worse than what we have, for a day or for good, and the DVD is on our shelf either way.

## Decision

A refresh, `TmdbRefresh` in Rewind.Core, finds every movie that's due and fetches it again. It runs in the background a minute after Rewind starts and again after each Close Out. Nothing runs it yet: the pull request that adds its background service does.

1. **A movie is due** when its details were fetched more than five months ago, or when it has a poster and either of the poster's two files is missing. So is one with no fetch time, which nothing writes today. Its cases don't matter, retired or not, because TMDB's limit is on what we keep. A movie entered by hand has no TMDB ID and is never touched.
2. **Everything on a due movie is fetched again:** its details, then its poster at both sizes.
3. **It's refreshed whole or not at all.** Both sizes are downloaded before either is saved, the files are saved next, and the database comes last, in one transaction that also moves the fetch time. That's the other way round from intake (ADR-0005), because here the movie is already there: whatever fails on the way leaves it due, and the next run does it again.
4. **It never swaps something for nothing.** Where TMDB's answer has no year, runtime, rating, director, overview, cast, genres or poster, the movie keeps the ones it has. If TMDB has no poster for it any more and one of our two files is missing, PosterFile becomes NULL, or the movie would be due for good. When TMDB doesn't have the movie at all any more, the movie stays just as it is, and the next run asks again.
5. **A run goes through every movie that's due,** one at a time, with a second between two.
6. **It goes in a random order.** When TMDB doesn't answer for a movie, the run goes on to the next, and it stops after two in a row. A poster that won't download doesn't count, since TMDB itself answered.
7. **With no token, or one that TMDB refuses, the run stops at once.**
8. **It writes only Movies, MovieCast, Genres and MovieGenres** (DATA-9), and the poster files. A genre TMDB has renamed takes its new name, for every movie in it.

Intake and the refresh put TMDB's details on a movie with the same code, `MovieFromTmdb`, so a movie comes out the same from either.

## Alternatives

- **A few movies a run,** as the Build Plan says. Each run would be short. But at a few a night, the last of 50 could go past six months, and a run through all of them only waits in the background.
- **Only the posters that are missing.** It's far fewer downloads. But every other poster would stay past the six months.
- **Each poster's own age,** from its file's date or from a column. Then a poster could be fetched without its details. But the two always come from TMDB together, so one fetch time serves for both. A file's date isn't when TMDB sent it, either, once the file has been copied to another PC, and a column would be one more fact to keep in step with the files.
- **Oldest first.** It looks like the fair order. But the movies TMDB never answers for would then stay at the front for good, and two of them would stop every run before it reached any other.
- **Copying TMDB exactly, blanks included.** Nothing of TMDB's would be kept past its time. But five months is a long time to keep one of its bad days. A rating somebody blanked by mistake would leave the movie out of every school night's spin until the next refresh.
- **Turning a movie TMDB dropped into one entered by hand.** No run would ask for it again. But its poster is found by its TMDB ID, so it would lose that. And if the movie came back to TMDB, intake wouldn't know it as the one we have, and would add it a second time.
- **Making the refresh a step of Close Out.** It would have a line on the checklist. But the clerk waits for the checklist, and 50 movies take most of a minute in pauses alone. With no internet it would also be a step that failed, on a night when nothing is wrong.

## Consequences

- **A thumbnail can now change under its name.** `thumbs\948.jpg` keeps that name whatever TMDB's poster becomes. Close Out copies a changed one to the outbox already. #88 has Phase 7 settle how it gets from there to the NAS and the phones.
- **A movie TMDB no longer has keeps details older than six months.** So does a movie whose answer lacks something, for what it lacks. That's the price of never swapping something for nothing. The log has a warning, with the title, each time a run finds a movie gone.
- **After a restore on a new PC, the first run downloads every poster.** None of the files is there, so every movie with a poster is due.
- **The phone catalog gets what changed at the next Close Out,** because the run comes after the catalog is written.
- **A movie that was due only for a missing file stops being due once both files are saved,** even when the database's save then fails. By then it lacks nothing, and its details are less than five months old, so it waits for those.
- **Intake still links a genre by the name we have for it.** It holds TMDB's answer from the pick to the label scan, and a refresh in between may have had a newer one. If TMDB has renamed the genre, the next refresh of any movie in it brings the new name.
