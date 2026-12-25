using Enkidu.Contracts;
using Enkidu.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>The sign-ins of the vault. Passwords go in and never come out.</summary>
internal static class VaultEndpoints
{
    public static void MapVault(this WebApplication app, Vault vault, Logger logger)
    {
        app.MapGet(ApiV1.Vault, () => TypedResults.Ok(new VaultList([.. vault.Entries().Select(Describe)])));

        app.MapPut(ApiV1.VaultEntryRoute, IResult (string name, SetVaultEntryRequest request) =>
        {
            try
            {
                var entry = vault.Set(name, request.Site ?? "", request.Username ?? "", request.Password ?? "");
                logger.Information("The vault entry {Entry} was stored", entry.Name);
                return TypedResults.Ok(Describe(entry));
            }
            catch (ArgumentException exception)
            {
                return ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, exception.Message);
            }
        });

        app.MapDelete(ApiV1.VaultEntryRoute, IResult (string name) =>
        {
            if (!vault.Remove(name))
            {
                return ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, $"There is no vault entry named \"{name}\".");
            }

            logger.Information("The vault entry {Entry} was removed", name);
            return TypedResults.NoContent();
        });
    }

    private static VaultEntryInfo Describe(VaultEntry entry) => new(entry.Name, entry.Site, entry.Username);
}
