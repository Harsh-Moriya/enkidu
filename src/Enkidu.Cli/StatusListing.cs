using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>What <c>enkidu status</c> prints about the running service.</summary>
internal static class StatusListing
{
    public static IEnumerable<string> Lines(ServiceStatus status)
    {
        yield return $"enkidu {status.Version}, service process {status.ProcessId}, API version {status.ApiVersion}";
        if (status.Home is { } home)
        {
            yield return $"Home folder: {home}";
        }

        if (status.Sandbox is not { } sandbox)
        {
            yield break;
        }

        var network = sandbox.Network ? "with network" : "without network";
        if (sandbox.Mode == "off")
        {
            yield return "Sandbox: off. Commands, custom tools and MCP servers run with your own rights.";
        }
        else if (!sandbox.Available)
        {
            yield return sandbox.Mode == "required"
                ? $"Sandbox: required and not available, so commands are refused. {sandbox.Reason}"
                : $"Sandbox: not available, so commands run with your own rights. {sandbox.Reason}";
        }
        else
        {
            var limits = sandbox.Limits
                ? $"at most {sandbox.MemoryMb} MB and {sandbox.Processes} processes a run"
                : "no memory or process limits (no user systemd manager)";
            yield return $"Sandbox: {sandbox.Mode}, on, {network} unless a space says otherwise, {limits}.";
        }
    }
}
