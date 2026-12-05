namespace Enkidu.Core.Tests;

/// <summary>A home folder and config directory that exist only for one test.</summary>
internal sealed class TemporaryHome : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("enkidu-test-").FullName;

    public EnkiduPaths Paths => new(Path.Combine(_root, "home"), Path.Combine(_root, "config"));

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
