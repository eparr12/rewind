namespace Rewind.Core.Catalog;

/// <summary>
/// The Can't Decide spinner's chance (Build Plan 4.3): which movie a spin lands on, and which go by before it lands.
/// Every movie that fits has the same chance, except that a spin never lands on the movie the last one landed on while
/// another fits, so spinning again always turns up something else. This is the rule alone, with no database and no
/// clock.
/// </summary>
public static class Spinner
{
    /// <summary>How many titles a spin shows, the pick's among them: 22, the number the screen's clock is made for.</summary>
    public const int ReelLength = 22;

    /// <summary>Spins once. One shuffle decides both the movie it lands on and the ones that go by.</summary>
    /// <param name="movieIds">
    /// The movies that fit, by Id: at least one, each once, and in order, so a seeded Random always spins the same way
    /// (TEST-4).
    /// </param>
    /// <param name="lastPickId">
    /// The movie the last spin landed on, or null when there's no last spin. One that isn't among
    /// <paramref name="movieIds"/>, since it no longer fits, changes nothing.
    /// </param>
    /// <param name="random">Where chance comes from (NET-8).</param>
    /// <returns>
    /// The movie it lands on, and the movies to show, in order, ending with that one: <see cref="ReelLength"/> of them,
    /// or that one alone when it's the only one that fits. No movie follows itself.
    /// </returns>
    /// <exception cref="ArgumentNullException">The Ids or the random is null.</exception>
    /// <exception cref="ArgumentException">There are no Ids.</exception>
    public static (int PickId, IReadOnlyList<int> ReelIds) Spin(IReadOnlyList<int> movieIds, int? lastPickId, Random random)
    {
        ArgumentNullException.ThrowIfNull(movieIds);
        ArgumentNullException.ThrowIfNull(random);

        if (movieIds.Count == 0)
        {
            // NET-12: when nothing fits, the spin says so before it gets here, so only a bug can, and it should be loud.
            throw new ArgumentException("A spin needs a movie to land on.", nameof(movieIds));
        }

        int[] shuffled = [.. movieIds];
        random.Shuffle(shuffled);

        // The first in the shuffle that isn't the last pick, so the first or the second. Stepping on to the next one
        // keeps the others' chances even, since each is as likely as any other to be there. The only movie that fits
        // has no next one, so it wins again.
        var landsAt = shuffled.Length > 1 && shuffled[0] == lastPickId ? 1 : 0;

        // Round the shuffle from the pick, then turned back to front, so the reel ends on the pick. Two neighbors in
        // the shuffle are always two movies, and so are its last and its first, so no movie follows itself.
        var length = shuffled.Length == 1 ? 1 : ReelLength;
        var reel = Enumerable.Range(0, length).Select(step => shuffled[(landsAt + step) % shuffled.Length]).Reverse();
        return (shuffled[landsAt], [.. reel]);
    }
}
