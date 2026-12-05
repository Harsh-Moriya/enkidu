using Enkidu.Contracts;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class ApiProblems
{
    /// <summary>Gives every problem details response a code, unless the endpoint set a more specific one.</summary>
    public static void AddCode(ProblemDetailsContext context) => context.ProblemDetails.Extensions.TryAdd(
        "code",
        context.ProblemDetails.Status switch
        {
            StatusCodes.Status401Unauthorized => ErrorCodes.Unauthorized,
            StatusCodes.Status404NotFound => ErrorCodes.NotFound,
            StatusCodes.Status405MethodNotAllowed => ErrorCodes.MethodNotAllowed,
            >= StatusCodes.Status500InternalServerError => ErrorCodes.InternalError,
            _ => ErrorCodes.InvalidRequest,
        });
}
