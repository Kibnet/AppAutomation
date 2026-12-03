namespace AppAutomation.Windows.Media;

internal sealed class ScreenshotRequests
{
    private readonly object _gate = new();
    private Request? _pending;
    private bool _closed;

    internal async Task SaveAsync(string path, CancellationToken cancellationToken)
    {
        Request request;
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_closed)
                throw new InvalidOperationException("The capture session has already ended.");
            if (_pending is not null)
                throw new InvalidOperationException("A screenshot is already in progress.");

            _pending = request = new Request(path, cancellationToken);
        }

        using var cancellation = cancellationToken.Register(() =>
        {
            lock (_gate)
                CancelPending(request);
        });
        await request.Completion.Task.ConfigureAwait(false);
    }

    internal void SavePending(WindowFrame frame, Action<WindowFrame, string, Func<bool>> writePng)
    {
        Request request;
        lock (_gate)
        {
            if (_pending is not { State: RequestState.Queued } pending)
                return;
            if (pending.Cancellation.IsCancellationRequested)
            {
                CancelPending(pending);
                return;
            }

            request = pending;
            request.State = RequestState.Writing;
        }

        Exception? failure = null;
        try
        {
            writePng(frame, request.Path, () => TryBeginPublication(request));
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        lock (_gate)
            Complete(request, failure);
    }

    internal void Close()
    {
        lock (_gate)
        {
            _closed = true;
            if (_pending is { State: RequestState.Queued } pending)
                Complete(pending, new InvalidOperationException("No screenshot was captured before the window capture ended."));
        }
    }

    private bool TryBeginPublication(Request request)
    {
        lock (_gate)
        {
            if (request.State != RequestState.Writing)
                return false;
            if (request.Cancellation.IsCancellationRequested)
            {
                CancelPending(request);
                return false;
            }

            request.State = RequestState.Publishing;
            return true;
        }
    }

    private void CancelPending(Request request)
    {
        if (!ReferenceEquals(_pending, request) || request.State is RequestState.Publishing or RequestState.Cancelled)
            return;

        if (request.State == RequestState.Queued)
            _pending = null;
        request.State = RequestState.Cancelled;
        request.Completion.SetCanceled(request.Cancellation);
    }

    private void Complete(Request request, Exception? failure)
    {
        _pending = null;
        if (request.State == RequestState.Cancelled)
            return;

        if (failure is not null)
            request.Completion.SetException(failure);
        else
            request.Completion.SetResult();
    }

    private enum RequestState { Queued, Writing, Publishing, Cancelled }

    private sealed class Request(string path, CancellationToken cancellation)
    {
        internal string Path { get; } = path;
        internal CancellationToken Cancellation { get; } = cancellation;
        internal RequestState State { get; set; }
        internal TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
