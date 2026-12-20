using System.Windows.Threading;

namespace ApexVLauncher;

internal sealed class RpfOperationDispatcher : IDisposable
{
    private readonly TaskCompletionSource<Dispatcher> _dispatcherReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _thread;

    public RpfOperationDispatcher()
    {
        _thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            _dispatcherReady.SetResult(dispatcher);
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "APEX-V RPF worker"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public async Task<T> InvokeAsync<T>(Func<T> operation)
    {
        Dispatcher dispatcher = await _dispatcherReady.Task;
        return await dispatcher.InvokeAsync(operation, DispatcherPriority.Background).Task;
    }

    public void Dispose()
    {
        Dispatcher dispatcher = _dispatcherReady.Task.GetAwaiter().GetResult();
        dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
    }
}
