using Enkidu.Core.Extensions;

namespace Enkidu.TestExtension;

/// <summary>
/// An extension for the tests to load. What its folder holds makes it fail: <c>fail</c> as it starts, <c>badline</c> as a line
/// it added is read.
/// </summary>
public sealed class TestExtension : IEnkiduExtension
{
    public void Register(ExtensionHost host)
    {
        if (File.Exists(Path.Combine(host.Folder, "fail")))
        {
            throw new InvalidOperationException("It was told to fail.");
        }

        var settings = host.ReadSettings<Settings>();
        host.AddLine("Greeting", () => settings?.Greeting ?? "hello");
        if (File.Exists(Path.Combine(host.Folder, "badline")))
        {
            host.AddLine("Broken", () => throw new InvalidOperationException("No answer."));
        }
    }

    private sealed class Settings
    {
        public string? Greeting { get; set; }
    }
}
