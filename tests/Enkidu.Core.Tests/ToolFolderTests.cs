using Enkidu.Core.CustomTools;

namespace Enkidu.Core.Tests;

public sealed class ToolFolderTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    private string Folder => Path.Combine(_home.Paths.Home, "tool");

    private void Put(string path, string content)
    {
        var file = Path.Combine(Folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    private ToolFolder Read()
    {
        var (folder, problem) = ToolFolder.Read(Folder);
        Assert.Null(problem);
        return folder!;
    }

    [Fact]
    public void The_same_files_give_the_same_fingerprint_and_list_their_paths_in_order()
    {
        Put("TOOL.md", "tool");
        Put("lib/helper.py", "helper");
        var first = Read();

        Assert.Equal(first.Hash, Read().Hash);
        Assert.Equal(64, first.Hash.Length);
        Assert.Equal(["TOOL.md", "lib/helper.py"], first.Files);
        Assert.Equal(10, first.Bytes);
    }

    [Theory]
    [InlineData("changed content")]
    [InlineData("added file")]
    [InlineData("renamed file")]
    [InlineData("moved bytes between files")]
    public void Anything_that_changes_in_the_folder_changes_the_fingerprint(string change)
    {
        Put("a.txt", "ab");
        Put("b.txt", "c");
        var before = Read().Hash;

        switch (change)
        {
            case "changed content":
                Put("a.txt", "ax");
                break;
            case "added file":
                Put("c.txt", "");
                break;
            case "renamed file":
                File.Move(Path.Combine(Folder, "b.txt"), Path.Combine(Folder, "d.txt"));
                break;
            default:
                Put("a.txt", "a");
                Put("b.txt", "bc");
                break;
        }

        Assert.NotEqual(before, Read().Hash);
    }

    [Fact]
    public void Compiled_files_python_writes_when_it_runs_do_not_count()
    {
        Put("tool.py", "print()");
        var before = Read().Hash;

        Put("__pycache__/tool.cpython-313.pyc", "compiled");

        Assert.Equal(before, Read().Hash);
    }

    [Fact]
    public void A_folder_exactly_at_the_limits_is_read()
    {
        for (var i = 0; i < ToolFolder.MostFiles - 1; i++)
        {
            Put($"f{i}.txt", "");
        }

        File.WriteAllBytes(Path.Combine(Folder, "big.bin"), new byte[ToolFolder.MostBytes]);

        var folder = Read();

        Assert.Equal((ToolFolder.MostFiles, ToolFolder.MostBytes), (folder.Files.Count, folder.Bytes));
    }

    [Fact]
    public void A_folder_with_too_many_files_or_too_many_bytes_is_not_read()
    {
        for (var i = 0; i <= ToolFolder.MostFiles; i++)
        {
            Put($"f{i}.txt", "");
        }

        Assert.Contains("more than 500 files or 10 MB, too much", ToolFolder.Read(Folder).Problem);

        Directory.Delete(Folder, recursive: true);
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Path.Combine(Folder, "big.bin"), new byte[ToolFolder.MostBytes + 1]);

        Assert.Contains("too much", ToolFolder.Read(Folder).Problem);
    }

    [Fact]
    public void A_link_in_the_folder_is_refused_since_what_it_leads_to_could_change_unseen()
    {
        Put("real.txt", "x");
        try
        {
            File.CreateSymbolicLink(Path.Combine(Folder, "link.txt"), Path.Combine(Folder, "real.txt"));
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            // Windows lets only some users make links.
            return;
        }

        var (folder, problem) = ToolFolder.Read(Folder);

        Assert.Null(folder);
        Assert.Contains("link.txt is a link", problem);
    }
}
