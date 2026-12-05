using System.Diagnostics;
using System.Text.Json;

namespace Enkidu.Core;

/// <summary>What a running service notes in the state folder, so it can be found even after its settings change.</summary>
public sealed record ServiceRecord(Uri Address, int ProcessId)
{
    /// <summary>The record of the service that is running now, or null when none is.</summary>
    public static ServiceRecord? FindRunning(EnkiduPaths paths)
    {
        try
        {
            // Shared for writing and deletion, so that reading never gets in a starting or stopping service's way.
            using var file = new FileStream(
                paths.ServiceFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var record = JsonSerializer.Deserialize<ServiceRecord>(file)!;
            // Throws for a record left behind by a service that died.
            using var process = Process.GetProcessById(record.ProcessId);
            return record;
        }
        // No record, one still being written, or a dead process: none of them names a running service.
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException
            or JsonException or ArgumentException)
        {
            return null;
        }
    }

    public void Save(EnkiduPaths paths) => File.WriteAllText(paths.ServiceFile, JsonSerializer.Serialize(this));

    public static void Delete(EnkiduPaths paths) => File.Delete(paths.ServiceFile);
}
