using Enkidu.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace Enkidu.Service;

/// <summary>
/// An MCP server that lists the tools of a reply being made by the claude program and runs none of them: the program shows
/// the model the schemas, and Enkidu runs what the model calls, with its own approvals.
/// </summary>
internal static class ToolSchemaEndpoint
{
    private const string Scheme = "Bearer ";

    public static void AddToolSchemas(this IServiceCollection services, ToolSchemas schemas) =>
        services.AddMcpServer().WithHttpTransport(options =>
        {
            // Each request stands alone, as every reply starts a program of its own.
            options.Stateless = true;
            options.ConfigureSessionOptions = (context, server, _) =>
            {
                // The token was checked on the way in; a reply that ended since has no tools to list.
                var tools = schemas.Find(TokenOf(context.Request)!) ?? [];
                server.Handlers.ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult
                {
                    Tools = [.. tools.Select(tool => new Tool { Name = tool.Name, Description = tool.Description, InputSchema = tool.Parameters })],
                });
                server.Handlers.CallToolHandler = (_, _) => ValueTask.FromResult(new CallToolResult
                {
                    IsError = true,
                    Content = [new TextContentBlock { Text = "Enkidu runs this call itself, so it is not run here." }],
                });
                return Task.CompletedTask;
            };
        });

    public static void MapToolSchemas(this WebApplication app) => app.MapMcp(ToolSchemas.EndpointPath);

    /// <summary>The token a request carries, for the check of whether a reply holds it.</summary>
    public static string? TokenOf(HttpRequest request) =>
        request.Headers.Authorization is [{ } header] && header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
            ? header[Scheme.Length..]
            : null;
}
