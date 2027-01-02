using Rewind.Core.CloseOut;

namespace Rewind.Core.Tests.CloseOut;

public sealed class PhoneAppTests
{
    // ADR-0023: a phone looks for a new version by sw.js alone, so that one comes after every file it names. By name it
    // would come before tmdb-logo.svg. The app has no folders of its own, so what's in one isn't the app's.
    [Fact]
    public async Task ListFiles_WholeApp_GivesEachFileInTheFolderWithSwJsLast()
    {
        await using var rewind = new TempRewind();
        var folder = MakeApp(rewind, "tmdb-logo.svg", "sw.js", "index.html", "98.css");
        Directory.CreateDirectory(Path.Combine(folder, "old"));
        await File.WriteAllTextAsync(Path.Combine(folder, "old", "app.js"), "", TestContext.Current.CancellationToken);
        string[] inOrder = ["98.css", "index.html", "tmdb-logo.svg", "sw.js"];

        var files = new PhoneApp(folder).ListFiles();

        Assert.Equal(inOrder.Select(file => Path.Combine(folder, file)), files);
    }

    // Without its sw.js it isn't a whole app, and the rest of it would only spoil the one on the NAS.
    [Fact]
    public async Task ListFiles_NoSwJs_GivesNone()
    {
        await using var rewind = new TempRewind();
        var folder = MakeApp(rewind, "index.html", "98.css");

        var files = new PhoneApp(folder).ListFiles();

        Assert.Empty(files);
    }

    // Such as beside the tests, whose own build has no phone app to put there.
    [Fact]
    public async Task ListFiles_NoSuchFolder_GivesNone()
    {
        await using var rewind = new TempRewind();

        var files = new PhoneApp(Path.Combine(rewind.Paths.Root, "phone")).ListFiles();

        Assert.Empty(files);
    }

    // A phone app with these files, all of them empty. Returns its folder.
    private static string MakeApp(TempRewind rewind, params string[] files)
    {
        var folder = Directory.CreateDirectory(Path.Combine(rewind.Paths.Root, "phone")).FullName;
        foreach (var file in files)
        {
            File.WriteAllText(Path.Combine(folder, file), "");
        }

        return folder;
    }
}
