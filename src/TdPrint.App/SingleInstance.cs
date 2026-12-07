namespace TdPrint.App;

/// <summary>单实例：第二个进程通知第一个进程显示窗口后退出。</summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\TdPrint.SingleInstance";
    private const string ShowEventName = @"Local\TdPrint.ShowWindow";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle _registration;

    private SingleInstance(Mutex mutex, EventWaitHandle showEvent, Action onShow)
    {
        _mutex = mutex;
        _showEvent = showEvent;
        _registration = ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public static SingleInstance? TryAcquire(Action onShow)
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName, out var created);
        var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        if (!created)
        {
            showEvent.Set();
            showEvent.Dispose();
            mutex.Dispose();
            return null;
        }
        return new SingleInstance(mutex, showEvent, onShow);
    }

    public void Dispose()
    {
        _registration.Unregister(null);
        _showEvent.Dispose();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
