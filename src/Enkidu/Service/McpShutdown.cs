using Enkidu.Core.Mcp;
using Microsoft.Extensions.Hosting;

namespace Enkidu.Service;

/// <summary>Ends the MCP servers Enkidu started, once the turns that used them are over.</summary>
internal sealed class McpShutdown(McpServers servers) : IHostedLifecycleService
{
    public async Task StoppedAsync(CancellationToken cancellationToken) => await servers.DisposeAsync();

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
