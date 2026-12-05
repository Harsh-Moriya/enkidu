using System.Reflection;

namespace Enkidu.Cli;

public static class CliApp
{
    public static int Run(string[] args)
    {
        if (args is ["--version"])
        {
            var version = typeof(CliApp).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
                .InformationalVersion;
            Console.WriteLine($"enkidu {version}");
            return 0;
        }

        Console.Error.WriteLine("Usage: enkidu --version");
        return 1;
    }
}
