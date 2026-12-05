using System.Net;
using System.Net.Sockets;
using System.Text;
using Enkidu.Cli;

namespace Enkidu.Api.Tests;

/// <summary>Answers one request the way a test says, then stops listening.</summary>
internal sealed class StubService
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    private StubService(string body, CancellationToken cancellationToken)
    {
        _listener.Start();
        Address = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
        Answered = AnswerAsync(body, cancellationToken);
    }

    public Uri Address { get; }

    public Task Answered { get; }

    public Installation Installation =>
        new(() => new ServiceEndpoint(Address, "any-token"), new Dictionary<string, string>(), "logs");

    public static StubService Answering(string body, CancellationToken cancellationToken) => new(body, cancellationToken);

    private async Task AnswerAsync(string body, CancellationToken cancellationToken)
    {
        using var listener = _listener;
        using var connection = await listener.AcceptTcpClientAsync(cancellationToken);
        var stream = connection.GetStream();
        // Read the request first: closing with it unread would reset the connection and lose the answer.
        _ = await stream.ReadAsync(new byte[4096], cancellationToken);
        var response = $"HTTP/1.1 200 OK\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
        await stream.WriteAsync(Encoding.UTF8.GetBytes(response), cancellationToken);
    }
}
