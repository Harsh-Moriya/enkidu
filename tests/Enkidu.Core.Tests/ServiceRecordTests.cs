namespace Enkidu.Core.Tests;

public sealed class ServiceRecordTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public ServiceRecordTests() => Directory.CreateDirectory(_home.Paths.StateDirectory);

    public void Dispose() => _home.Dispose();

    [Fact]
    public void Only_a_record_of_a_process_that_is_alive_names_a_running_service()
    {
        var address = new Uri("http://127.0.0.1:47318");
        Assert.Null(ServiceRecord.FindRunning(_home.Paths));

        new ServiceRecord(address, Environment.ProcessId).Save(_home.Paths);
        Assert.Equal(new ServiceRecord(address, Environment.ProcessId), ServiceRecord.FindRunning(_home.Paths));

        // Left behind by a service that died.
        new ServiceRecord(address, int.MaxValue).Save(_home.Paths);
        Assert.Null(ServiceRecord.FindRunning(_home.Paths));

        // Read while it is still being written.
        File.WriteAllText(_home.Paths.ServiceFile, """{"Address":"http://127.0.0""");
        Assert.Null(ServiceRecord.FindRunning(_home.Paths));
    }
}
