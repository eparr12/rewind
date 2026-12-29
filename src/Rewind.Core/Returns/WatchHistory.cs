using Microsoft.EntityFrameworkCore;
using Rewind.Core.Data;

namespace Rewind.Core.Returns;

/// <summary>
/// Reads the watch log back for F3 Ask the Clerk (Build Plan 4.4). Each log is one statement, so it comes from one
/// moment, and each read has a context of its own (DATA-6). It only reads, so it logs nothing of its own (OBS-3).
/// </summary>
public sealed class WatchHistory(IDbContextFactory<RewindDb> dbFactory, TimeProvider time) : IWatchHistory
{
    /// <inheritdoc />
    public async Task<MovieHistory> OfMovieAsync(int movieId, CancellationToken cancellationToken)
    {
        // DATA-12: untracked, and only what the log shows. A rental item holds the movie picked from its case, so a box
        // set's other movies aren't on this log. A rental saves its items with it, so their Ids run in the order the
        // rentals happened, as ReturnDesk reads a case's last one, and the viewings' in the order the people were saved.
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var viewings = await (
            from viewing in db.WatchLog.AsNoTracking()
            join item in db.RentalItems on viewing.RentalItemId equals item.Id
            join rental in db.Rentals on item.RentalId equals rental.Id
            join night in db.BusinessDays on rental.BusinessDayId equals night.Id
            join member in db.Members on viewing.MemberId equals member.Id
            where item.MovieId == movieId
            orderby night.OpenedAt descending, item.Id descending, viewing.Id
            select new { night.OpenedAt, member.Name, viewing.Stars })
            .ToListAsync(cancellationToken);
        return new MovieHistory([.. viewings.Select(v => new MovieViewing(DayOf(v.OpenedAt), v.Name, v.Stars))]);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MemberViewing>> OfMemberAsync(int memberId, CancellationToken cancellationToken)
    {
        // DATA-12, as for a movie. A member is on a rental item's log once (DATA-11), so the item's Id ends the order.
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var viewings = await (
            from viewing in db.WatchLog.AsNoTracking()
            join item in db.RentalItems on viewing.RentalItemId equals item.Id
            join rental in db.Rentals on item.RentalId equals rental.Id
            join night in db.BusinessDays on rental.BusinessDayId equals night.Id
            join movie in db.Movies on item.MovieId equals movie.Id
            where viewing.MemberId == memberId
            orderby night.OpenedAt descending, item.Id descending
            select new { night.OpenedAt, movie.Title, movie.Year, viewing.Stars })
            .ToListAsync(cancellationToken);
        return [.. viewings.Select(v => new MemberViewing(DayOf(v.OpenedAt), v.Title, v.Year, v.Stars))];
    }

    // DATA-8: the day the night opened, on the register's own clock (NET-8), as DisplayShelves works out tonight's. By
    // movie time, it's often the next day in UTC already.
    private DateOnly DayOf(DateTime openedAt) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(openedAt, time.LocalTimeZone));
}
