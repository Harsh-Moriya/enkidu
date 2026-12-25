namespace Enkidu.Core.Mcp;

/// <summary>The tool <c>sign_in</c>.</summary>
public static class SignInTool
{
    /// <summary>The code the browser server is asked to run, which looks, types and empties in one call.</summary>
    internal static readonly string Script = Read();

    private static string Read()
    {
        using var stream = typeof(SignInTool).Assembly.GetManifestResourceStream("Mcp/SignIn.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
