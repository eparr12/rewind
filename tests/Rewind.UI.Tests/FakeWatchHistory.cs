using Rewind.Core.Returns;

namespace Rewind.UI.Tests;

/// <summary>
/// The watch log's Core service as Ask the Clerk's tests set it up (ADR-0003): a member's log is what the test gives it,
/// in that order, and each read gets a list of its own, as from Core. It records whose log it's asked for. It throws for
/// a movie's log, which no screen asks this service for.
/// </summary>
internal sealed class FakeWatchHistory : IWatchHistory
{
    private readonly List<int> _membersRead = [];

    /// <summary>Each member's watch log, by the member's Id. A member with none here hasn't watched anything.</summary>
    public Dictionary<int, IReadOnlyList<MemberViewing>> Members { get; } = [];

    /// <summary>
    /// What a read of a member's log answers instead of <see cref="Members"/>, such as a read that hasn't finished.
    /// </summary>
    public Task<IReadOnlyList<MemberViewing>>? Reading { get; set; }

    /// <summary>The Id of each member whose log the screen asked for, oldest first.</summary>
    public IReadOnlyList<int> MembersRead => _membersRead;

    /// <summary>The token the last call was given.</summary>
    public CancellationToken LastToken { get; private set; }

    public Task<IReadOnlyList<MemberViewing>> OfMemberAsync(int memberId, CancellationToken cancellationToken)
    {
        LastToken = cancellationToken;
        _membersRead.Add(memberId);
        return Reading ?? Task.FromResult<IReadOnlyList<MemberViewing>>([.. Members.GetValueOrDefault(memberId, [])]);
    }

    // ARCH-5: Ask the Clerk has a movie's watch log from the catalog search, in the one call that opens the movie, so a
    // screen that asked for it here would be making a second.
    public Task<MovieHistory> OfMovieAsync(int movieId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("A screen asked the watch log's service for a movie's.");
}
