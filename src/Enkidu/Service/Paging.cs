using Enkidu.Contracts;
using Enkidu.Core.Storage;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

/// <summary>What a list that is read in pages is asked with: the most to answer with, and where to read on from.</summary>
internal static class Paging
{
    private const int LargestLimit = 200;

    /// <summary>Why the page cannot be given; null when it can.</summary>
    /// <param name="limit">The most to answer with; null when it was not said.</param>
    /// <param name="before">The <c>next</c> of an earlier answer; null for the first page.</param>
    /// <param name="place">What <paramref name="before"/> stands for.</param>
    public static IResult? Refuse(int? limit, string? before, out ListPlace? place)
    {
        place = before is null ? null : ListPlace.Parse(before);
        return limit is < 1 or > LargestLimit ? Invalid($"limit must be from 1 to {LargestLimit}.")
            : before is not null && place is null ? Invalid("before must be the next of an earlier answer.")
            : null;
    }

    private static IResult Invalid(string reason) => ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, reason);
}
