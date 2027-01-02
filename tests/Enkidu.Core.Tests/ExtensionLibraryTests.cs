using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Extensions;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class ExtensionLibraryTests : IDisposable
{
    private static readonly string Version = typeof(EnkiduPaths).Assembly.GetName().Version!.ToString(3);

    private readonly TemporaryStore _store = new();

    public void Dispose() => _store.Dispose();

    [Fact]
    public void An_extension_in_its_folder_is_found_and_registers_with_its_settings()
    {
        InstalledExtension.Put(_store.Paths, "greeter");
        var polite = InstalledExtension.Put(_store.Paths, "polite");
        File.WriteAllText(Path.Combine(polite, "settings.yaml"), "greeting: good day\n");

        var listed = Load();

        Assert.Equal(["greeter", "polite"], listed.Select(extension => extension.Name));
        Assert.All(listed, extension => Assert.Null(extension.Problem));
        Assert.All(listed, extension => Assert.Equal(Version, extension.Version));
        Assert.Equal(new ExtensionLine("Greeting", "hello"), Assert.Single(listed[0].Lines));
        Assert.Equal(new ExtensionLine("Greeting", "good day"), Assert.Single(listed[1].Lines));
    }

    [Fact]
    public void A_missing_library_a_bad_name_and_a_file_that_is_not_one_are_each_reported()
    {
        Directory.CreateDirectory(Path.Combine(_store.Paths.ExtensionsDirectory, "empty"));
        Directory.CreateDirectory(Path.Combine(_store.Paths.ExtensionsDirectory, "Bad Name"));
        var text = Path.Combine(_store.Paths.ExtensionsDirectory, "text");
        Directory.CreateDirectory(text);
        File.WriteAllText(Path.Combine(text, "text.dll"), "not a library");

        var listed = Load().ToDictionary(extension => extension.Name, extension => extension.Problem);

        Assert.Equal("There is no empty.dll in the folder.", listed["empty"]);
        Assert.Equal("The folder's name must be lowercase letters, digits and hyphens.", listed["Bad Name"]);
        Assert.StartsWith("It could not be loaded: ", listed["text"]);
    }

    [Fact]
    public void One_built_for_another_version_is_not_loaded()
    {
        InstalledExtension.Put(_store.Paths, "greeter");

        var found = Assert.Single(ExtensionLibrary.Find(_store.Paths, new Version(99, 0, 0, 0)));

        Assert.Equal(
            $"It was built for Enkidu {Version}, and this is 99.0.0. Build it again for this version.", found.Problem);
        Assert.Null(found.Create);
    }

    [Fact]
    public void One_that_throws_as_it_starts_is_reported_and_the_rest_load()
    {
        File.WriteAllText(Path.Combine(InstalledExtension.Put(_store.Paths, "failing"), "fail"), "");
        InstalledExtension.Put(_store.Paths, "greeter");

        var listed = Load();

        Assert.Equal("It could not start: It was told to fail.", listed[0].Problem);
        Assert.Empty(listed[0].Lines);
        Assert.Null(listed[1].Problem);
        Assert.Single(listed[1].Lines);
    }

    [Fact]
    public void A_line_that_cannot_be_read_says_so_and_the_rest_are_listed()
    {
        File.WriteAllText(Path.Combine(InstalledExtension.Put(_store.Paths, "greeter"), "badline"), "");

        var listed = Assert.Single(Load());

        Assert.Null(listed.Problem);
        Assert.Equal([new ExtensionLine("Greeting", "hello"), new ExtensionLine("Broken", "Could not be read: No answer.")], listed.Lines);
    }

    [Fact]
    public void The_folder_can_be_deleted_once_loaded()
    {
        var folder = InstalledExtension.Put(_store.Paths, "greeter");
        var listed = Load();

        Directory.Delete(folder, recursive: true);

        Assert.Null(Assert.Single(listed).Problem);
    }

    [Fact]
    public void With_no_extensions_folder_there_are_none() => Assert.Empty(Load());

    private IReadOnlyList<ExtensionInfo> Load() => ExtensionSet.Load(
        ExtensionLibrary.Find(_store.Paths),
        found => new ExtensionHost
        {
            Paths = _store.Paths,
            Folder = found.Folder,
            StateFolder = _store.Paths.ExtensionStateDirectory(found.Name),
            Environment = _ => null,
            Secrets = new Secrets(_store.Paths, _ => null),
            Conversations = _store.Conversations,
            Approvals = _store.Approvals,
            Usage = new UsageLog(_store.Database, TimeProvider.System),
            Tools = new ToolSchemas(),
            Address = () => new Uri("http://127.0.0.1:1/"),
        }).Describe();
}
