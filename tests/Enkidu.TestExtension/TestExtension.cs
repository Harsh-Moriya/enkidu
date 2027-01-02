using Enkidu.Core.Extensions;

namespace Enkidu.TestExtension;

/// <summary>An extension for the tests to load. It throws as it starts when its folder holds a file named <c>fail</c>.</summary>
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
    }

    private sealed class Settings
    {
        public string? Greeting { get; set; }
    }
}
