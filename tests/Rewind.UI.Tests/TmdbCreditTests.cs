using System.Security.Cryptography;
using Bunit;

namespace Rewind.UI.Tests;

public sealed class TmdbCreditTests : BunitContext
{
    // TMDB doesn't allow a change of its logo's color or shape, so the file stays just as TMDB serves it, under a name
    // that ends in this same SHA-256. It's read from where the page asks for it, since bUnit draws the page just the
    // same with no file there.
    [Fact]
    public void Render_Logo_IsTmdbsOwnFileUnchanged()
    {
        var credit = Render<TmdbCredit>();

        var path = credit.Find("img").GetAttribute("src")?.Replace("_content/Rewind.UI", "src/Rewind.UI/wwwroot", StringComparison.Ordinal);
        var logo = File.ReadAllBytes(Path.Combine(RepoRoot(), path ?? ""));
        Assert.Equal("8e7b30f73a4020692ccca9c88bafe5dcb6f8a62a4c6bc55cd9ba82bb2cd95f6c", Convert.ToHexStringLower(SHA256.HashData(logo)));
    }

    // The folder the solution is in, up from the one the tests were built into.
    private static string RepoRoot()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "Rewind.slnx")))
        {
            folder = Path.GetDirectoryName(folder) ?? throw new DirectoryNotFoundException("The tests aren't inside the repo.");
        }

        return folder;
    }
}
