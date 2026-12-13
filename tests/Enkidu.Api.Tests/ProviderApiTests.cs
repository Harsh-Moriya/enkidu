using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class ProviderApiTests : IAsyncLifetime
{
    private const string Key = "sk-or-v1-0123456789abcdef";

    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    private string SecretsText => File.Exists(_host.Paths.SecretsFile) ? File.ReadAllText(_host.Paths.SecretsFile) : "";

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Without_a_key_each_provider_is_listed_with_the_name_its_key_goes_by_and_whether_it_has_been_tried()
    {
        var list = await ListAsync();

        Assert.Equal(
            [
                new ProviderInfo("openrouter", "OPENROUTER_API_KEY", null),
                new ProviderInfo("openai", "OPENAI_API_KEY", null, Untried: true),
                new ProviderInfo("gemini", "GEMINI_API_KEY", null, Untried: true),
                new ProviderInfo("mistral", "MISTRAL_API_KEY", null, Untried: true),
                new ProviderInfo("groq", "GROQ_API_KEY", null, Untried: true),
                new ProviderInfo("xai", "XAI_API_KEY", null, Untried: true),
                new ProviderInfo("deepseek", "DEEPSEEK_API_KEY", null, Untried: true),
                new ProviderInfo("anthropic", "ANTHROPIC_API_KEY", null, Untried: true),
                new ProviderInfo("ollama", null, null, Untried: true),
            ],
            list.Items);
    }

    [Fact]
    public async Task The_key_of_another_provider_is_stored_under_its_own_name_and_one_that_needs_none_takes_no_key()
    {
        using var put = await PutAsync("gemini", "AIza-0123456789abcdef");
        using var keyless = await PutAsync("ollama", Key);
        using var removeKeyless = await _host.Client.DeleteAsync(ApiV1.ProviderKey("ollama"), Cancellation);
        var list = await ListAsync();

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Contains("GEMINI_API_KEY=AIza-0123456789abcdef", SecretsText);
        await AssertProblemAsync(keyless, HttpStatusCode.BadRequest, ErrorCodes.InvalidRequest);
        await AssertProblemAsync(removeKeyless, HttpStatusCode.BadRequest, ErrorCodes.InvalidRequest);
        Assert.Equal(
            [("openrouter", null), ("gemini", KeySources.File)],
            list.Items.Where(item => item.Name is "openrouter" or "gemini").Select(item => (item.Name, item.KeySource)));
        Assert.DoesNotContain("sk-or-v1", SecretsText);
    }

    [Fact]
    public async Task A_key_is_stored_in_the_file_and_the_answer_and_the_list_say_only_that_it_is_set()
    {
        using var put = await PutAsync("openrouter", $"  {Key}\n");
        var body = await put.Content.ReadAsStringAsync(Cancellation);
        var listed = await _host.Client.GetStringAsync(ApiV1.Providers, Cancellation);

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(new ProviderInfo("openrouter", "OPENROUTER_API_KEY", KeySources.File), JsonSerializer.Deserialize<ProviderInfo>(body, JsonSerializerOptions.Web));
        Assert.Contains($"OPENROUTER_API_KEY={Key}\n", SecretsText);
        Assert.DoesNotContain(Key, body);
        Assert.DoesNotContain(Key, listed);
        Assert.Contains("\"keySource\":\"file\"", listed);
    }

    [Fact]
    public async Task A_second_key_replaces_the_first_and_what_else_the_file_holds_stays()
    {
        File.AppendAllText(_host.Paths.SecretsFile, "GITHUB_TOKEN=keep-this-one\n");
        using var first = await PutAsync("openrouter", "sk-or-v1-the-first-key");
        using var second = await PutAsync("openrouter", Key);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.DoesNotContain("the-first-key", SecretsText);
        Assert.Contains($"OPENROUTER_API_KEY={Key}\n", SecretsText);
        Assert.Contains("GITHUB_TOKEN=keep-this-one\n", SecretsText);
        Assert.Contains("ENKIDU_API_TOKEN=", SecretsText);
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("\"sk-or-v1-0123456789abcdef\"")]
    [InlineData("sk-or-v1-0123 456789abcdef")]
    [InlineData("sk-or-v1-0123\n456789abcdef")]
    public async Task A_value_that_is_no_key_is_refused_and_the_file_is_left_as_it_was(string key)
    {
        using var first = await PutAsync("openrouter", Key);
        var before = SecretsText;

        using var response = await PutAsync("openrouter", key);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.InvalidRequest);
        Assert.Equal(before, SecretsText);
    }

    [Fact]
    public async Task A_request_with_no_key_in_it_is_refused()
    {
        using var response = await _host.Client.PutAsync(ApiV1.ProviderKey("openrouter"), content: null, Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("OPENROUTER_API_KEY", SecretsText);
    }

    [Theory]
    [InlineData("""{"key":null}""")]
    [InlineData("{}")]
    public async Task A_request_whose_key_is_null_or_missing_is_refused_and_not_an_error_of_the_service(string json)
    {
        using var response = await _host.Client.PutAsync(
            ApiV1.ProviderKey("openrouter"), new StringContent(json, System.Text.Encoding.UTF8, "application/json"), Cancellation);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.InvalidRequest);
        Assert.DoesNotContain("OPENROUTER_API_KEY", SecretsText);
    }

    [Fact]
    public async Task A_provider_that_is_not_used_with_a_key_is_refused_and_the_answer_names_those_that_are()
    {
        using var put = await PutAsync("nothing", Key);
        using var delete = await _host.Client.DeleteAsync(ApiV1.ProviderKey("nothing"), Cancellation);

        var problem = await AssertProblemAsync(put, HttpStatusCode.NotFound, ErrorCodes.NotFound);
        Assert.Contains("openrouter", problem.GetProperty("detail").GetString());
        await AssertProblemAsync(delete, HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task A_key_is_removed_and_removing_it_again_says_there_is_none()
    {
        using var put = await PutAsync("openrouter", Key);

        using var first = await _host.Client.DeleteAsync(ApiV1.ProviderKey("openrouter"), Cancellation);
        using var second = await _host.Client.DeleteAsync(ApiV1.ProviderKey("openrouter"), Cancellation);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Null((await first.Content.ReadFromJsonAsync<ProviderInfo>(Cancellation))!.KeySource);
        Assert.DoesNotContain("OPENROUTER_API_KEY", SecretsText);
        await AssertProblemAsync(second, HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task A_key_from_the_environment_wins_and_the_app_neither_replaces_nor_removes_it()
    {
        await _host.StartAsync(environment: name => name == "OPENROUTER_API_KEY" ? "sk-or-v1-from-environment" : null);
        var before = SecretsText;

        using var put = await PutAsync("openrouter", Key);
        using var delete = await _host.Client.DeleteAsync(ApiV1.ProviderKey("openrouter"), Cancellation);
        var list = await ListAsync();

        await AssertProblemAsync(put, HttpStatusCode.Conflict, ErrorCodes.KeyFromEnvironment);
        await AssertProblemAsync(delete, HttpStatusCode.Conflict, ErrorCodes.KeyFromEnvironment);
        Assert.Equal(KeySources.Environment, list.Items.Single(item => item.Name == "openrouter").KeySource);
        Assert.Equal(before, SecretsText);
    }

    [Fact]
    public async Task Every_request_needs_the_token()
    {
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };

        using var list = await anonymous.GetAsync(ApiV1.Providers, Cancellation);
        using var put = await anonymous.PutAsJsonAsync(ApiV1.ProviderKey("openrouter"), new SetKeyRequest(Key), Cancellation);
        using var delete = await anonymous.DeleteAsync(ApiV1.ProviderKey("openrouter"), Cancellation);

        Assert.All([list, put, delete], response => Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode));
        Assert.DoesNotContain("OPENROUTER_API_KEY", SecretsText);
    }

    [Fact]
    public async Task The_log_says_that_a_key_was_set_and_never_what_it_was()
    {
        using var put = await PutAsync("openrouter", Key);
        using var delete = await _host.Client.DeleteAsync(ApiV1.ProviderKey("openrouter"), Cancellation);
        await _host.StopAsync();

        var log = string.Concat(Directory.GetFiles(_host.Paths.LogDirectory).Select(File.ReadAllText));

        Assert.Contains("The key of the provider {Provider} was set", log);
        Assert.Contains("The key of the provider {Provider} was removed", log);
        Assert.DoesNotContain(Key, log);
    }

    private Task<HttpResponseMessage> PutAsync(string provider, string key) =>
        _host.Client.PutAsJsonAsync(ApiV1.ProviderKey(provider), new SetKeyRequest(key), Cancellation);

    private async Task<ProviderList> ListAsync() =>
        (await _host.Client.GetFromJsonAsync<ProviderList>(ApiV1.Providers, Cancellation))!;

    private static async Task<JsonElement> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        Assert.Equal(code, problem.GetProperty("code").GetString());
        return problem;
    }
}
