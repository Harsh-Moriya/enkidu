namespace Enkidu.Core.Tests;

public sealed class ServiceLockTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public void The_lock_is_exclusive_until_it_is_released()
    {
        using (var first = ServiceLock.TryAcquire(_home.Paths))
        {
            Assert.NotNull(first);
            Assert.Null(ServiceLock.TryAcquire(_home.Paths));
        }

        using var next = ServiceLock.TryAcquire(_home.Paths);
        Assert.NotNull(next);
    }
}
