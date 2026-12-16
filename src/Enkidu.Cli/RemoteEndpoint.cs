using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Enkidu.Cli;

/// <summary>Where a service listens and what opens it: the one line <c>enkidu remote-endpoint</c> prints for a program on the other end of ssh.</summary>
internal sealed record RemoteEndpoint(int Port, string Token);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RemoteEndpoint))]
internal sealed partial class RemoteJsonContext : JsonSerializerContext;

/// <summary>The hidden command that a remote client runs over ssh.</summary>
internal static class RemoteCommand
{
    public const string Name = "remote-endpoint";

    public const string NoStart = "--no-start";

    public static Command Create(Installation installation)
    {
        var noStart = new Option<bool>(NoStart) { Description = "Say nothing when no service is running, rather than starting one." };
        var command = new Command(Name, "Prints where the service listens, for a program on another computer that reached this one over ssh.")
        {
            Hidden = true,
        };
        command.Options.Add(noStart);
        command.SetAction(async (result, _) =>
        {
            if (installation.Remote is not null)
            {
                throw new ServiceException($"{Name} is run on the computer that has the service, not through --remote.");
            }

            if (result.GetValue(noStart) && installation.ReadEndpoint().ProcessId is null)
            {
                return 0;
            }

            using (await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None))
            {
            }

            var endpoint = installation.ReadEndpoint();
            await Console.Out.WriteLineAsync(JsonSerializer.Serialize(
                new RemoteEndpoint(endpoint.Address.Port, endpoint.Token ?? throw new ServiceException("The service has no token.")),
                RemoteJsonContext.Default.RemoteEndpoint));
            return 0;
        });
        return command;
    }
}
