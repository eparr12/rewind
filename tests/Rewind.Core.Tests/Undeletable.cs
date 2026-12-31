using System.Runtime.Versioning;

namespace Rewind.Core.Tests;

/// <summary>
/// A file that can't be deleted until this lets go of it, which it does when it's disposed. On Windows the file is
/// open, as in another program. Linux deletes a file that's open, so there its folder can't be written to, which keeps
/// every other file in it too: a test that lets go at the first delete that fails is left with one file, whichever was
/// tried first. Root deletes it anyway, so a test that uses it there skips as root.
/// </summary>
internal sealed class Undeletable(Action letGo) : IDisposable
{
    public static Undeletable Make(string folder, string fileName) =>
        OperatingSystem.IsWindows() ? HoldOpen(Path.Combine(folder, fileName)) : TakeAwayWrite(folder);

    public void Dispose() => letGo();

    private static Undeletable HoldOpen(string file)
    {
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        return new(held.Dispose);
    }

    [UnsupportedOSPlatform("windows")]
    private static Undeletable TakeAwayWrite(string folder)
    {
        var mode = File.GetUnixFileMode(folder);
        File.SetUnixFileMode(folder, mode & ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
        return new(() => File.SetUnixFileMode(folder, mode));
    }
}
