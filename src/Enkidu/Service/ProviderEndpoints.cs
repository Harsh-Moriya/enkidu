using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>
/// The keys of the providers. They go in and never come out: a response says whether a key is set and where, and nothing of it.
/// </summary>
internal static class ProviderEndpoints
{
    public static void MapProviders(this WebApplication app, Secrets secrets, Logger logger)
    {
        app.MapGet(ApiV1.Providers, () => TypedResults.Ok(new ProviderList([.. ProviderTable.All.Select(provider => Describe(provider, secrets))])));

        app.MapPut(ApiV1.ProviderKeyRoute, IResult (string name, SetKeyRequest request) =>
        {
            if (KeyedProvider(name, out var provider) is { } refused)
            {
                return refused;
            }

            if (secrets.IsFromEnvironment(provider.KeyName!))
            {
                return FromEnvironment(provider);
            }

            var key = request.Key?.Trim() ?? "";
            if (ProviderTable.KeyProblem(key) is { } problem)
            {
                return ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, problem);
            }

            secrets.Set(provider.KeyName!, key);
            logger.Information("The key of the provider {Provider} was set", provider.Name);
            return TypedResults.Ok(Describe(provider, secrets));
        });

        app.MapDelete(ApiV1.ProviderKeyRoute, IResult (string name) =>
        {
            if (KeyedProvider(name, out var provider) is { } refused)
            {
                return refused;
            }

            if (secrets.IsFromEnvironment(provider.KeyName!))
            {
                return FromEnvironment(provider);
            }

            if (!secrets.Remove(provider.KeyName!))
            {
                return ApiProblems.Result(
                    StatusCodes.Status404NotFound, ErrorCodes.NotFound, $"No key of {provider.Name} is stored in secrets.env.");
            }

            logger.Information("The key of the provider {Provider} was removed", provider.Name);
            return TypedResults.Ok(Describe(provider, secrets));
        });
    }

    private static ProviderInfo Describe(ProviderEntry provider, Secrets secrets) => new(
        provider.Name,
        provider.KeyName,
        provider.KeyName is not { } keyName
            ? null
            : secrets.IsFromEnvironment(keyName) ? KeySources.Environment : secrets.FromFile(keyName) is null ? null : KeySources.File,
        provider.Untried);

    // The provider the route names when it is used with a key, and otherwise the answer to give.
    private static IResult? KeyedProvider(string name, out ProviderEntry provider)
    {
        provider = ProviderTable.Find(name)!;
        if (provider is null)
        {
            return ApiProblems.Result(
                StatusCodes.Status404NotFound,
                ErrorCodes.NotFound,
                $"No provider named \"{name}\". These are: {string.Join(", ", ProviderTable.All.Select(listed => listed.Name))}.");
        }

        return provider.KeyName is null
            ? ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, $"{provider.Display} is used without a key.")
            : null;
    }

    private static IResult FromEnvironment(ProviderEntry provider) => ApiProblems.Result(
        StatusCodes.Status409Conflict,
        ErrorCodes.KeyFromEnvironment,
        $"The key of {provider.Name} comes from the environment variable {provider.KeyName!} of the service, which wins over secrets.env. "
        + "Change it where it is set, and restart the service.");
}
