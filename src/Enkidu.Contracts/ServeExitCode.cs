namespace Enkidu.Contracts;

/// <summary>What <c>enkidu serve</c> exits with, where the command that started it has to tell the reasons apart.</summary>
public static class ServeExitCode
{
    /// <summary>Another service holds the home folder, so this one gave up to it.</summary>
    public const int HomeInUse = 3;
}
