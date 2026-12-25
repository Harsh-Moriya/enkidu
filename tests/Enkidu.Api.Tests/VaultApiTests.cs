using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class VaultApiTests : IAsyncLifetime
{
    private const string Password = "correct-horse-battery";

    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    private string VaultText => File.Exists(_host.Paths.VaultFile) ? File.ReadAllText(_host.Paths.VaultFile) : "";

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task An_entry_is_stored_and_the_answer_and_the_list_never_say_its_password()
    {
        using var put = await PutAsync("github", new SetVaultEntryRequest("https://github.com/login", " alice ", Password));
        var body = await put.Content.ReadAsStringAsync(Cancellation);
        var listed = await _host.Client.GetStringAsync(ApiV1.Vault, Cancellation);

        var expected = new VaultEntryInfo("github", "https://github.com", "alice");
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(expected, JsonSerializer.Deserialize<VaultEntryInfo>(body, JsonSerializerOptions.Web));
        Assert.Equal([expected], JsonSerializer.Deserialize<VaultList>(listed, JsonSerializerOptions.Web)!.Items);
        Assert.Contains(Password, VaultText);
        Assert.DoesNotContain(Password, body);
        Assert.DoesNotContain(Password, listed);
    }

    [Theory]
    [InlineData("""{"site":"http://github.com","username":"alice","password":"correct-horse-battery"}""")]
    [InlineData("""{"site":"https://github.com","username":"alice","password":"short"}""")]
    [InlineData("""{"site":"https://github.com","username":"alice"}""")]
    [InlineData("""{"site":null,"username":null,"password":null}""")]
    [InlineData("""{"site":"https://github.com","username":"alice","password":"correct-horse-battery""")]
    public async Task An_entry_that_will_not_do_is_refused_and_nothing_is_stored(string json)
    {
        using var response = await _host.Client.PutAsync(
            ApiV1.VaultEntry("github"), new StringContent(json, Encoding.UTF8, "application/json"), Cancellation);
        var body = await response.Content.ReadAsStringAsync(Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ErrorCodes.InvalidRequest, JsonElement.Parse(body).GetProperty("code").GetString());
        Assert.DoesNotContain(Password, body);
        Assert.False(File.Exists(_host.Paths.VaultFile));
    }

    [Fact]
    public async Task An_entry_is_removed_and_removing_it_again_says_there_is_none()
    {
        using var put = await PutAsync("github", new SetVaultEntryRequest("https://github.com", "alice", Password));

        using var first = await _host.Client.DeleteAsync(ApiV1.VaultEntry("github"), Cancellation);
        using var second = await _host.Client.DeleteAsync(ApiV1.VaultEntry("github"), Cancellation);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
        Assert.DoesNotContain(Password, VaultText);
    }

    [Fact]
    public async Task Every_request_needs_the_token()
    {
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };

        using var list = await anonymous.GetAsync(ApiV1.Vault, Cancellation);
        using var put = await anonymous.PutAsJsonAsync(
            ApiV1.VaultEntry("github"), new SetVaultEntryRequest("https://github.com", "alice", Password), Cancellation);
        using var delete = await anonymous.DeleteAsync(ApiV1.VaultEntry("github"), Cancellation);

        Assert.All([list, put, delete], response => Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode));
        Assert.False(File.Exists(_host.Paths.VaultFile));
    }

    [Fact]
    public async Task The_log_names_the_entry_and_never_its_password_or_username()
    {
        using var put = await PutAsync("github", new SetVaultEntryRequest("https://github.com", "alice-of-the-logs", Password));
        using var delete = await _host.Client.DeleteAsync(ApiV1.VaultEntry("github"), Cancellation);
        await _host.StopAsync();

        var log = string.Concat(Directory.GetFiles(_host.Paths.LogDirectory).Select(File.ReadAllText));

        Assert.Contains("The vault entry {Entry} was stored", log);
        Assert.Contains("The vault entry {Entry} was removed", log);
        Assert.DoesNotContain(Password, log);
        Assert.DoesNotContain("alice-of-the-logs", log);
    }

    private Task<HttpResponseMessage> PutAsync(string name, SetVaultEntryRequest request) =>
        _host.Client.PutAsJsonAsync(ApiV1.VaultEntry(name), request, Cancellation);
}
