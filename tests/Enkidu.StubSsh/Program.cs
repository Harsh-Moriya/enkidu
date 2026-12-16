using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

// Stands in for ssh in tests. A command is run here as the other computer would run it: the program it names must be
// the one STUB_SSH_PROGRAM says is installed there (default enkidu), which is run from STUB_SSH_ENKIDU, with the home and
// config folders STUB_SSH_HOME and STUB_SSH_CONFIG. -L listens and forwards until it is killed. STUB_SSH_FAIL makes every
// call fail with that message, and STUB_SSH_LOG gets a line of arguments for every call.
if (Environment.GetEnvironmentVariable("STUB_SSH_LOG") is { Length: > 0 } log)
{
    File.AppendAllText(log, string.Join(' ', args) + "\n");
}

if (Environment.GetEnvironmentVariable("STUB_SSH_FAIL") is { Length: > 0 } failure)
{
    Console.Error.WriteLine(failure);
    return 255;
}

string? forward = null;
string? destination = null;
var command = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    if (destination is not null)
    {
        command.Add(args[i]);
        continue;
    }

    switch (args[i])
    {
        case "-N" or "-T":
            break;
        case "-o":
            i++;
            break;
        case "-L":
            forward = args[++i];
            break;
        case var option when option.StartsWith('-'):
            Console.Error.WriteLine($"ssh stand-in: unknown option {option}");
            return 255;
        default:
            destination = args[i];
            break;
    }
}

if (destination is null)
{
    Console.Error.WriteLine("ssh stand-in: no destination");
    return 255;
}

if (forward is not null)
{
    // bind:port:host:port
    var parts = forward.Split(':');
    var listener = new TcpListener(IPAddress.Parse(parts[0]), int.Parse(parts[1]));
    listener.Start();
    while (true)
    {
        var accepted = await listener.AcceptTcpClientAsync();
        _ = Task.Run(async () =>
        {
            using var near = accepted;
            using var far = new TcpClient();
            try
            {
                await far.ConnectAsync(parts[2], int.Parse(parts[3]));
            }
            catch (SocketException)
            {
                return;
            }

            var (nearStream, farStream) = (near.GetStream(), far.GetStream());
            await Task.WhenAny(nearStream.CopyToAsync(farStream), farStream.CopyToAsync(nearStream));
        });
    }
}

var installed = Environment.GetEnvironmentVariable("STUB_SSH_PROGRAM") ?? "enkidu";
if (command.Count == 0 || command[0] != installed)
{
    Console.Error.WriteLine($"bash: line 1: {command.FirstOrDefault()}: command not found");
    return 127;
}

var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("STUB_SSH_ENKIDU")!, command.Skip(1)) { UseShellExecute = false };
start.Environment["ENKIDU_HOME"] = Environment.GetEnvironmentVariable("STUB_SSH_HOME");
start.Environment["ENKIDU_CONFIG_DIR"] = Environment.GetEnvironmentVariable("STUB_SSH_CONFIG");
start.Environment.Remove("ENKIDU_REMOTE");
start.Environment.Remove("ENKIDU_REMOTE_PROGRAM");
using var remote = Process.Start(start)!;
await remote.WaitForExitAsync();
return remote.ExitCode;
