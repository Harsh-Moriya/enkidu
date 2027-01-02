using System.Text.Json;
using Enkidu.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Enkidu.Service;

/// <summary>
/// An MCP server that lists the tools of a reply being made by an extension's program and runs none of them: the program shows
/// the model the schemas, and Enkidu runs what the model calls, with its own approvals. The one exception is an offer that
/// comes with an answer, which is how a job's permission questions reach Enkidu.
/// </summary>
internal static class ToolSchemaEndpoint
{
    private const string Scheme = "Bearer ";

    /// <summary>
    /// How often a call being answered says so. The program gives a call up after five minutes of silence, however long it
    /// has been told to wait, and a question can wait for hours.
    /// </summary>
    private static readonly TimeSpan SignOfLife = TimeSpan.FromSeconds(60);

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
                var answer = schemas.FindAnswer(TokenOf(context.Request)!);
                server.Handlers.CallToolHandler = answer is null
                    ? (_, _) => ValueTask.FromResult(new CallToolResult
                    {
                        IsError = true,
                        Content = [new TextContentBlock { Text = "Enkidu runs this call itself, so it is not run here." }],
                    })
                    : async (request, cancellationToken) => new CallToolResult
                    {
                        Content = [new TextContentBlock { Text = await AnswerAsync(answer, request, cancellationToken) }],
                    };
                return Task.CompletedTask;
            };
        });

    private static async ValueTask<string> AnswerAsync(
        ToolCallAnswer answer, RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken)
    {
        var call = request.Params!;
        var answering = answer(call.Name, JsonSerializer.Serialize(call.Arguments ?? new Dictionary<string, JsonElement>()), cancellationToken);
        var beats = 0;
        while (await Task.WhenAny(answering, Task.Delay(SignOfLife, cancellationToken)) != answering)
        {
            if (call.ProgressToken is { } token)
            {
                await request.Server.NotifyProgressAsync(
                    token, new ProgressNotificationValue { Progress = ++beats, Message = "Waiting for an answer." }, cancellationToken: cancellationToken);
            }
        }

        return await answering;
    }

    public static void MapToolSchemas(this WebApplication app) => app.MapMcp(ToolSchemas.EndpointPath);

    /// <summary>The token a request carries, for the check of whether a reply holds it.</summary>
    public static string? TokenOf(HttpRequest request) =>
        request.Headers.Authorization is [{ } header] && header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
            ? header[Scheme.Length..]
            : null;
}
