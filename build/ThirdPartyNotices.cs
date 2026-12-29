// Writes the licences of everything inside a published enkidu: its NuGet packages, the .NET runtime, the npm packages of
// the web app and the font that the sign comes from.
// Run it after the web app is built and `dotnet publish src/Enkidu -r <platform>`, which record what went in:
//   dotnet run build/ThirdPartyNotices.cs THIRD-PARTY-NOTICES.txt

#:property PublishAot=false

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

if (args is not [var output])
{
    Console.Error.WriteLine("Give the file to write.");
    return 1;
}

var here = Path.GetDirectoryName(SourceFile())!;
using var assets = JsonDocument.Parse(File.ReadAllText(Path.Combine(here, "../src/Enkidu/obj/project.assets.json")));
var folders = assets.RootElement.GetProperty("packageFolders").EnumerateObject().Select(folder => folder.Name).ToList();

var packages = assets.RootElement.GetProperty("libraries").EnumerateObject()
    .Where(library => library.Value.GetProperty("type").GetString() == "package")
    .Select(library => Read(FolderOf(library.Value.GetProperty("path").GetString()!)))
    .OrderBy(package => package.Name, StringComparer.OrdinalIgnoreCase)
    .ToList();

var runtimes = assets.RootElement.GetProperty("project").GetProperty("frameworks").EnumerateObject()
    .SelectMany(framework => framework.Value.TryGetProperty("downloadDependencies", out var packs) ? packs.EnumerateArray().ToArray() : [])
    .Select(pack => (Name: pack.GetProperty("name").GetString()!, Version: pack.GetProperty("version").GetString()!.Trim('[', ']').Split(',')[0]))
    .Where(pack => pack.Name.Contains(".App.Runtime.", StringComparison.Ordinal))
    .ToList();
if (runtimes.Count == 0)
{
    Console.Error.WriteLine("The last restore was not for a platform, so no .NET runtime is recorded. Publish with -r first.");
    return 1;
}

var text = new StringBuilder();
text.Append("enkidu contains the following software, each under its own licence.\n");
foreach (var licence in packages.GroupBy(package => package.Licence).OrderBy(group => group.Key, StringComparer.Ordinal))
{
    text.Append($"\n##### {licence.Key} #####\n\n");
    foreach (var package in licence)
    {
        text.Append($"{package.Name} {package.Version}\n  {package.Copyright}\n  {package.Address}\n");
    }

    // A licence with no text here stops the release, so that a new package cannot slip in without one.
    text.Append('\n').Append(Clean(File.ReadAllText(Path.Combine(here, "licenses", licence.Key + ".txt"))));
}

foreach (var (name, version) in runtimes)
{
    var folder = FolderOf(Path.Combine(name.ToLowerInvariant(), version));
    text.Append($"\n##### {name} {version} #####\n\n");
    foreach (var file in new[] { "license.txt", "third-party-notices.txt" })
    {
        var path = Directory.EnumerateFiles(folder).Single(path => Path.GetFileName(path).Equals(file, StringComparison.OrdinalIgnoreCase));
        text.Append(Clean(File.ReadAllText(path))).Append('\n');
    }
}

// What the built web app is made of: the packages its lock file marks neither as needed only to build it nor as optional,
// which are for running outside a browser.
var web = Path.Combine(here, "../src/Enkidu.Web");
using var locked = JsonDocument.Parse(File.ReadAllText(Path.Combine(web, "package-lock.json")));
var shipped = locked.RootElement.GetProperty("packages").EnumerateObject()
    .Where(entry => entry.Name.Length > 0 && !Marked(entry.Value, "dev") && !Marked(entry.Value, "optional"))
    .OrderBy(entry => entry.Name, StringComparer.Ordinal)
    .ToList();
foreach (var entry in shipped)
{
    var folder = Path.Combine(web, entry.Name);
    var licence = Directory.EnumerateFiles(folder).SingleOrDefault(
        path => Path.GetFileName(path).StartsWith("license", StringComparison.OrdinalIgnoreCase));
    if (licence is null)
    {
        Console.Error.WriteLine($"{entry.Name} has no licence file. Run npm ci in src/Enkidu.Web first.");
        return 1;
    }

    text.Append($"\n##### {entry.Name.Split("node_modules/")[^1]} {entry.Value.GetProperty("version").GetString()} #####\n\n");
    text.Append(Clean(File.ReadAllText(licence)));
}

// Parts made by others inside a package, which the web build copies with their licences beside them.
foreach (var part in Directory.EnumerateFiles(Path.Combine(web, "dist"), "LICENSE_*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
{
    text.Append($"\n##### {Path.GetFileName(part)["LICENSE_".Length..]} #####\n\n").Append(Clean(File.ReadAllText(part)));
}

// Not a package: the banner shows the shape of one character of this font, made from its outline.
text.Append("\n##### Noto Sans Cuneiform #####\n\nThe sign in the banner and in the web app is the character U+1202D as this font draws it.\n\n");
text.Append(Clean(File.ReadAllText(Path.Combine(here, "licenses", "OFL-1.1-NotoSansCuneiform.txt"))));

File.WriteAllText(output, text.ToString());
Console.WriteLine($"Wrote {output}: {packages.Count} NuGet and {shipped.Count} npm packages, and {runtimes.Count} runtimes.");
return 0;

static bool Marked(JsonElement entry, string mark) => entry.TryGetProperty(mark, out var value) && value.GetBoolean();

string FolderOf(string path) => folders.Select(folder => Path.Combine(folder, path)).First(Directory.Exists);

static Package Read(string folder)
{
    var metadata = XDocument.Load(Directory.EnumerateFiles(folder, "*.nuspec").Single()).Root!
        .Elements().Single(element => element.Name.LocalName == "metadata");
    string? Value(string name) => metadata.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value.Trim();
    var id = Value("id")!;
    return new(
        id,
        Value("version")!,
        Value("license") ?? throw new InvalidOperationException($"{id} names no licence."),
        Value("copyright") is { Length: > 0 } copyright ? copyright : $"Copyright (c) {Value("authors")}",
        Value("projectUrl") ?? $"https://www.nuget.org/packages/{id}");
}

static string Clean(string text) => text.ReplaceLineEndings("\n").Trim('\n') + "\n";

static string SourceFile([CallerFilePath] string path = "") => path;

internal sealed record Package(string Name, string Version, string Licence, string Copyright, string Address);
