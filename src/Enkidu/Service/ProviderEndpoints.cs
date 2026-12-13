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
            if (ProviderTable.Find(name) is not { } provider)
            {
                return Unknown(name);
            }

            if (secrets.IsFromEnvironment(provider.KeyName))
            {
                return FromEnvironment(provider);
            }

            var key = request.Key.Trim();
            if (ProviderTable.KeyProblem(key) is { } problem)
            {
                return ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, problem);
            }

            secrets.Set(provider.KeyName, key);
            logger.Information("The key of the provider {Provider} was set", provider.Name);
            return TypedResults.Ok(Describe(provider, secrets));
        });

        app.MapDelete(ApiV1.ProviderKeyRoute, IResult (string name) =>
        {
            if (ProviderTable.Find(name) is not { } provider)
            {
                return Unknown(name);
            }

            if (secrets.IsFromEnvironment(provider.KeyName))
            {
                return FromEnvironment(provider);
            }

            if (!secrets.Remove(provider.KeyName))
            {
                return ApiProblems.Result(
                    StatusCodes.Status404NotFound, ErrorCodes.NotFound, $"No key of {provider.Name} is stored in secrets.env.");
            }

            logger.Information("The key of the provider {Provider} was removed", provider.Name);
            return TypedResults.Ok(Describe(provider, secrets));
        });
    }

    private static ProviderInfo Describe(KeyedProvider provider, Secrets secrets) => new(
        provider.Name,
        provider.KeyName,
        secrets.IsFromEnvironment(provider.KeyName)
            ? KeySources.Environment
            : secrets.FromFile(provider.KeyName) is null ? null : KeySources.File);

    private static IResult Unknown(string name) => ApiProblems.Result(
        StatusCodes.Status404NotFound,
        ErrorCodes.NotFound,
        $"No provider named \"{name}\" is used with a key. These are: {string.Join(", ", ProviderTable.All.Select(provider => provider.Name))}.");

    private static IResult FromEnvironment(KeyedProvider provider) => ApiProblems.Result(
        StatusCodes.Status409Conflict,
        ErrorCodes.KeyFromEnvironment,
        $"The key of {provider.Name} comes from the environment variable {provider.KeyName} of the service, which wins over secrets.env. "
        + "Change it where it is set, and restart the service.");
}
