namespace Salon.Services.Activation;

public sealed class SingleInstanceGuard : IDisposable
{
    private readonly Mutex _mutex;
    public string Name { get; }
    private SingleInstanceGuard(string name, Mutex mutex) { Name = name; _mutex = mutex; }

    public static SingleInstanceGuard Acquire(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var mutex = new Mutex(initiallyOwned: true, @"Local\" + name, out var createdNew);
        if (createdNew) return new SingleInstanceGuard(name, mutex);
        mutex.Dispose();
        throw new InvalidOperationException("Salon POS is already running.");
    }

    public void Dispose()
    {
        try { _mutex.ReleaseMutex(); }
        finally { _mutex.Dispose(); }
    }
}
