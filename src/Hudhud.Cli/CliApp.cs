using System.Reflection;

namespace Hudhud.Cli;

public static class CliApp
{
    public static int Run(string[] args)
    {
        if (args is ["--version"])
        {
            var version = typeof(CliApp).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
                .InformationalVersion;
            Console.WriteLine($"hudhud {version}");
            return 0;
        }

        Console.Error.WriteLine("Usage: hudhud --version");
        return 1;
    }
}
