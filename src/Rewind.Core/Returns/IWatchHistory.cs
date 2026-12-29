namespace Rewind.Core.Returns;

/// <summary>
/// Reads the watch log back, a movie's or a member's (Build Plan 4.4): every viewing, with no cap, each with its night
/// and the stars the member gave, if any. F2 Return saves the log, through <see cref="IReturnDesk"/>, and this only
/// reads it. It's the family's own history, so none of it goes in the phone catalog (SEC-2). <see cref="WatchHistory"/>
/// does it.
/// </summary>
/// <remarks>
/// A viewing belongs to its rental's night, even when the case came back past midnight or the log was filled in a week
/// later (ADR-0012), and a night is the day it opened, on the register's own clock (DATA-8). The newest night goes
/// first, by when it opened. Within a night the later rental goes first, and within a rental, the case scanned last. The
/// people who watched one rental item stay in the order they were saved, which is the order the Who watched? form had
/// them in.
/// </remarks>
public interface IWatchHistory
{
    /// <summary>
    /// A movie's watch log: every viewing of it, in whichever case it was rented, a retired one too. Only the rentals
    /// where it was the movie picked count, so Halloween II's viewings never show up as Halloween's. A deactivated
    /// member's viewings are there, and their stars count like anyone's. There are none for a movie nobody has watched,
    /// or for an Id no movie has.
    /// </summary>
    /// <param name="movieId">The movie's Id.</param>
    /// <param name="cancellationToken">
    /// Cancels the call, such as when the clerk leaves the screen before the answer is in, and the call then throws
    /// (NET-7).
    /// </param>
    Task<MovieHistory> OfMovieAsync(int movieId, CancellationToken cancellationToken);

    /// <summary>
    /// A member's watch log: every viewing of theirs, whether they're active or not, and nobody else's. A movie they
    /// watched twice is in it twice. There are none for a member who hasn't watched anything, or for an Id no member
    /// has.
    /// </summary>
    /// <param name="memberId">The member's Id.</param>
    /// <param name="cancellationToken">Cancels the call, as for <see cref="OfMovieAsync"/>.</param>
    Task<IReadOnlyList<MemberViewing>> OfMemberAsync(int memberId, CancellationToken cancellationToken);
}
