using Enkidu.Contracts;

namespace Enkidu.Cli;

public static class CliApp
{
    public static int Run(string[] args)
    {
        if (args is ["--version"])
        {
            Console.WriteLine($"enkidu {ProductVersion.Current}");
            return 0;
        }

        Console.Error.WriteLine("Usage: enkidu serve | enkidu --version");
        return 1;
    }
}
