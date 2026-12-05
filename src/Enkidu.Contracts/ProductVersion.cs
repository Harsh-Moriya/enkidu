using System.Reflection;

namespace Enkidu.Contracts;

public static class ProductVersion
{
    /// <summary>The release number, followed by the commit it was built from when known.</summary>
    public static string Current { get; } = typeof(ProductVersion).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
        .InformationalVersion;
}
