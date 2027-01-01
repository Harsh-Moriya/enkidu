using System.Net.Sockets;
using Enkidu.Contracts;
using Enkidu.Core;

namespace Enkidu.Service;

/// <summary><c>enkidu serve</c>: runs the service in the foreground until it is told to stop.</summary>
internal static class ServeCommand
{
    public static async Task<int> RunAsync()
    {
        var paths = EnkiduPaths.Resolve(Environment.GetEnvironmentVariable);
        try
        {
            await using var service = await EnkiduService.StartAsync(paths, Environment.GetEnvironmentVariable);
            Console.WriteLine($"enkidu is listening on {service.Address} and logging to {paths.LogDirectory}");
            await service.WaitForShutdownAsync();
            return 0;
        }
        // Problems the user can fix get one line; anything else keeps its stack trace.
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or SocketException)
        {
            Console.Error.WriteLine($"enkidu could not run: {exception.Message}");
            return exception is HomeInUseException ? ServeExitCode.HomeInUse : 1;
        }
    }
}
