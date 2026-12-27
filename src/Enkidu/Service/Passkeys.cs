using Enkidu.Core;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Enkidu.Service;

/// <summary>The one user of an install, whose devices each hold a passkey.</summary>
internal sealed class Owner
{
    public const string Id = "owner";

    public static readonly PasskeyUserEntity Entity = new() { Id = Id, Name = "Enkidu", DisplayName = "Enkidu" };
}

/// <summary>
/// Gives the framework's passkey handler what it asks for about the owner. The framework means it for a user database; here
/// there is one user, and the devices are added and changed through <see cref="WebStore"/>.
/// </summary>
internal sealed class PasskeyStore(WebStore store) : IUserPasskeyStore<Owner>
{
    private readonly Owner _owner = new();

    public static void AddTo(IServiceCollection services, WebParts web)
    {
        services.AddLogging();
        services.AddIdentityCore<Owner>();
        services.AddSingleton<IUserStore<Owner>>(new PasskeyStore(web.Store));
        services.AddScoped<IPasskeyHandler<Owner>, PasskeyHandler<Owner>>();
    }

    public Task<IList<UserPasskeyInfo>> GetPasskeysAsync(Owner user, CancellationToken cancellationToken) =>
        Task.FromResult<IList<UserPasskeyInfo>>([.. store.Passkeys().Select(Info)]);

    public Task<UserPasskeyInfo?> FindPasskeyAsync(Owner user, byte[] credentialId, CancellationToken cancellationToken) =>
        Task.FromResult(store.FindPasskey(credentialId) is { } passkey ? Info(passkey) : null);

    public Task<Owner?> FindByPasskeyIdAsync(byte[] credentialId, CancellationToken cancellationToken) =>
        Task.FromResult(store.FindPasskey(credentialId) is null ? null : _owner);

    public Task<Owner?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        Task.FromResult(userId == Owner.Id ? _owner : null);

    public Task<string> GetUserIdAsync(Owner user, CancellationToken cancellationToken) => Task.FromResult(Owner.Id);

    public Task<string?> GetUserNameAsync(Owner user, CancellationToken cancellationToken) => Task.FromResult<string?>(Owner.Entity.Name);

    public Task<string?> GetNormalizedUserNameAsync(Owner user, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(Owner.Entity.Name);

    public Task<Owner?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => Task.FromResult<Owner?>(_owner);

    public Task AddOrUpdatePasskeyAsync(Owner user, UserPasskeyInfo passkey, CancellationToken cancellationToken) => Unused();

    public Task RemovePasskeyAsync(Owner user, byte[] credentialId, CancellationToken cancellationToken) => Unused();

    public Task SetUserNameAsync(Owner user, string? userName, CancellationToken cancellationToken) => Unused();

    public Task SetNormalizedUserNameAsync(Owner user, string? normalizedName, CancellationToken cancellationToken) => Unused();

    public Task<IdentityResult> CreateAsync(Owner user, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IdentityResult> UpdateAsync(Owner user, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IdentityResult> DeleteAsync(Owner user, CancellationToken cancellationToken) => throw new NotSupportedException();

    public void Dispose()
    {
    }

    private static Task Unused() => throw new NotSupportedException();

    private static UserPasskeyInfo Info(WebPasskey passkey) => new(
        passkey.CredentialId,
        passkey.PublicKey,
        passkey.CreatedAt,
        passkey.SignCount,
        passkey.Transports,
        passkey.IsUserVerified,
        passkey.IsBackupEligible,
        passkey.IsBackedUp,
        passkey.AttestationObject,
        passkey.ClientDataJson);
}
