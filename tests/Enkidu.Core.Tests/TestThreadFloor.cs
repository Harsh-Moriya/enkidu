using System.Runtime.CompilerServices;

namespace Enkidu.Core.Tests;

/// <summary>Tests start many programs at once, so they need the room that the service gives itself.</summary>
internal static class TestThreadFloor
{
    [ModuleInitializer]
    internal static void Raise() => ThreadFloor.Raise();
}
