using System.Text;
using Enkidu.Core.Telegram;

namespace Enkidu.Core.Tests;

public sealed class ReceivedFilesTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    [Theory]
    [InlineData("..\\..\\x.pdf", "x.pdf")]
    [InlineData("a/b.txt", "b.txt")]
    [InlineData("a:b?.pdf", "a_b_.pdf")]
    [InlineData("line\nbreak.txt", "line_break.txt")]
    [InlineData("CON", "_CON")]
    [InlineData("nul.txt", "_nul.txt")]
    [InlineData("...", "file")]
    [InlineData("a/", "file")]
    [InlineData(null, "file")]
    public void A_name_from_outside_is_reduced_to_a_safe_one(string? given, string safe) =>
        Assert.Equal(safe, ReceivedFiles.SafeName(given));

    [Fact]
    public void A_long_name_is_cut_and_keeps_its_extension()
    {
        var safe = ReceivedFiles.SafeName(new string('a', 300) + ".pdf");

        Assert.Equal(100, safe.Length);
        Assert.EndsWith(".pdf", safe);
    }

    [Fact]
    public async Task A_long_name_in_another_script_is_short_enough_to_be_saved()
    {
        // Linux counts a name in bytes, at most 255, and this letter is three of them.
        var safe = ReceivedFiles.SafeName(new string('\u0915', 150) + ".pdf");

        Assert.True(Encoding.UTF8.GetByteCount(safe) <= 200, $"{Encoding.UTF8.GetByteCount(safe)} bytes");
        Assert.EndsWith(".pdf", safe);
        var folder = Folder("work");
        await ReceivedFiles.SaveAsync(folder, safe, [1], TestContext.Current.CancellationToken);
        await ReceivedFiles.SaveAsync(folder, safe, [2], TestContext.Current.CancellationToken);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(folder, "received")).Length);
    }

    [Fact]
    public async Task A_second_file_of_the_same_name_is_kept_beside_the_first()
    {
        var folder = Folder("work");

        var first = await ReceivedFiles.SaveAsync(folder, "cv.pdf", [1], TestContext.Current.CancellationToken);
        var second = await ReceivedFiles.SaveAsync(folder, "cv.pdf", [2], TestContext.Current.CancellationToken);

        Assert.Equal(("received/cv.pdf", "received/cv-2.pdf"), (first, second));
        Assert.Equal([1], File.ReadAllBytes(Path.Combine(folder, "received", "cv.pdf")));
        Assert.Equal([2], File.ReadAllBytes(Path.Combine(folder, "received", "cv-2.pdf")));
    }

    [Fact]
    public async Task A_received_folder_that_leads_elsewhere_is_refused()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs more rights on Windows.");
        var folder = Folder("work");
        var elsewhere = Folder("elsewhere");
        Directory.CreateSymbolicLink(Path.Combine(folder, "received"), elsewhere);

        await Assert.ThrowsAsync<IOException>(
            () => ReceivedFiles.SaveAsync(folder, "cv.pdf", [1], TestContext.Current.CancellationToken));

        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_home.Paths.Home, name)).FullName;
}
