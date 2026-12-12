namespace Pagurian;

internal sealed class SingleInstanceGuard : IDisposable
{
    public const string InstanceName = @"Local\Pagurian.Instance";

    private readonly Mutex _mutex;
    private bool _disposed;

    private SingleInstanceGuard(Mutex mutex) => _mutex = mutex;

    public static SingleInstanceGuard? TryAcquire(string name, TimeSpan wait)
    {
        var mutex = new Mutex(initiallyOwned: false, name);
        try
        {
            bool acquired;
            try
            {
                acquired = mutex.WaitOne(wait);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (acquired)
                return new SingleInstanceGuard(mutex);

            mutex.Dispose();
            return null;
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        try
        {
            _mutex.ReleaseMutex();
        }
        finally
        {
            _mutex.Dispose();
        }
    }
}
