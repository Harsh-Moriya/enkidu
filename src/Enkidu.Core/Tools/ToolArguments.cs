using System.Text.Json;

namespace Enkidu.Core.Tools;

/// <summary>Reads what a model sent for a call, and explains in terms it can act on what is wrong with it.</summary>
internal static class ToolArguments
{
    /// <summary>The full path asked for in <c>path</c>, worked out from the text alone.</summary>
    /// <param name="purpose">What the path is for, as it is put to the model when it is missing.</param>
    public static string FilePath(JsonElement arguments, ToolContext context, string purpose)
    {
        if (!arguments.TryGetProperty("path", out var value) || value.ValueKind != JsonValueKind.String
            || value.GetString() is not { } path || string.IsNullOrWhiteSpace(path) || path.Contains('\0'))
        {
            throw new ToolException($"path is required: {purpose}.");
        }

        if (!Path.IsPathFullyQualified(path) && context.WorkingDirectory is null)
        {
            throw new ToolException("This conversation has no working folder, so path must be a full path.");
        }

        return context.WorkingDirectory is { } folder ? Path.GetFullPath(path, folder) : Path.GetFullPath(path);
    }

    /// <summary>A text that must be there, though it can be empty.</summary>
    public static string Text(JsonElement arguments, string name, string purpose) =>
        arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new ToolException($"{name} is required: {purpose}.");

    /// <summary>A whole number between the limits; null when it is not given.</summary>
    public static int? Count(JsonElement arguments, string name, int least, int most = int.MaxValue)
    {
        if (!arguments.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count >= least && count <= most
            ? count
            : throw new ToolException(most == int.MaxValue
                ? $"{name} must be a whole number, {least} or more."
                : $"{name} must be a whole number from {least} to {most}.");
    }
}
