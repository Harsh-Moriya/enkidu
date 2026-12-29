using Enkidu.Contracts;
using Enkidu.Core.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

internal static class MemoryEndpoints
{
    public static void MapMemory(this WebApplication app, MemoryFiles memory, Logger logger)
    {
        app.MapGet(ApiV1.Memory, () => new MemoryList(
            [.. memory.All().Select(file => new MemoryFileInfo(file.Target, file.Space, file.Agent, MemoryFiles.Read(file).Length))]));

        app.MapGet(ApiV1.MemoryFile, IResult (string? target, string? space, string? agent) =>
            memory.Find(target, space, agent) is { } file ? TypedResults.Ok(Of(file)) : NoSuchFile());

        app.MapPut(ApiV1.MemoryFile, IResult (string? target, string? space, string? agent, SetMemoryRequest request) =>
        {
            if (memory.Find(target, space, agent) is not { } file)
            {
                return NoSuchFile();
            }

            if (request.Text is null || request.Was is null)
            {
                return ApiProblems.Result(
                    StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, "Give the text to save, and in was the text it was made from.");
            }

            switch (memory.Write(file, request.Text, request.Was))
            {
                case MemoryWrite.Changed:
                    return ApiProblems.Result(
                        StatusCodes.Status409Conflict, ErrorCodes.MemoryChanged, "It was changed meanwhile, so nothing was saved. Open it again.");
                case MemoryWrite.TooLong:
                    return ApiProblems.Result(
                        StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, $"It may hold {file.Limit} characters. Make it shorter.");
                default:
                    // The kind and owner of the file, never what is in it.
                    logger.Information("The user saved the {Target} memory {Space} {Agent}", file.Target, file.Space, file.Agent);
                    return TypedResults.Ok(Of(file));
            }
        });
    }

    private static MemoryText Of(MemoryFile file) => new(MemoryFiles.Read(file), file.Limit);

    private static IResult NoSuchFile() =>
        ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, "There is no such memory file.");
}
