using System.Diagnostics;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace AppAutomation.Windows.Media;

/// <summary>Captures only the supplied native window or its verified owned window, never the desktop.</summary>
internal sealed class WindowMediaRecording : IAsyncDisposable
{
    private static readonly TimeSpan FinishBudget = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DetachBudget = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan FinalFrameGrace = TimeSpan.FromMilliseconds(250);
    private static int s_stalledWorkers;

    private readonly TaskCompletionSource<bool> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _detached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ScreenshotRequests _screenshots = new();
    private readonly Task<WindowMediaResult> _worker;
    private readonly Lazy<Task<WindowMediaResult>> _finish;
    private readonly string? _videoPath;
    private bool _ownsVideo;
    private long _stopRequestedAt;

    private WindowMediaRecording(nint handle, int processId, string? videoPath, nint excludedWindow, nint ownedScreenshotWindow)
    {
        _videoPath = videoPath;
        _worker = Task.Factory.StartNew(() => Capture(handle, processId, excludedWindow, ownedScreenshotWindow), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        _finish = new Lazy<Task<WindowMediaResult>>(FinishCoreAsync);
    }

    /// <summary>Indicates that this process has an interactive Windows capture environment.</summary>
    public static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) && Environment.UserInteractive;

    /// <summary>Starts asynchronously. A null MP4 path keeps a single current frame without encoding video.</summary>
    public static WindowMediaRecording Start(nint window, int processId, string? videoPath = null, nint excludedWindow = 0,
        nint ownedScreenshotWindow = 0)
    {
        if (!IsSupported)
            throw new PlatformNotSupportedException("Window capture requires an interactive Windows 10 1903 or later session.");
        if (window == 0 || processId <= 0)
            throw new ArgumentException("Window capture requires a valid window and its owning process.");
        if (ownedScreenshotWindow != 0 && videoPath is not null)
            throw new ArgumentException("An explicit owned window can only be used for screenshots.");
        if (Volatile.Read(ref s_stalledWorkers) != 0)
            throw new InvalidOperationException("A previous window capture did not stop in time.");
        return new WindowMediaRecording(window, processId, videoPath, excludedWindow, ownedScreenshotWindow);
    }

    /// <summary>True when the capture source is armed, not when the first frame is rendered.</summary>
    public Task<bool> Started => _started.Task;

    private long StopRequestedAt => Volatile.Read(ref _stopRequestedAt);

    /// <summary>Requests a snapshot on the capture worker; does not activate or resize the window.</summary>
    public async Task SaveScreenshotAsync(string path)
    {
        if (StopRequestedAt != 0 || _detached.Task.IsCompleted)
            throw new InvalidOperationException("The capture session is not running.");

        using var timeout = new CancellationTokenSource(FinishBudget);
        try
        {
            await _screenshots.SaveAsync(path, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (exception.CancellationToken == timeout.Token)
        {
            throw new TimeoutException("The screenshot did not finish in time.", exception);
        }
    }

    /// <summary>Requests a final sample before detaching the source.</summary>
    public void RequestStop() => Interlocked.CompareExchange(ref _stopRequestedAt, Stopwatch.GetTimestamp(), 0);

    /// <summary>Stops acquisition and gives the worker a bounded chance to sample the final frame.</summary>
    public async Task DetachAsync()
    {
        RequestStop();
        await _detached.Task.WaitAsync(DetachBudget).ConfigureAwait(false);
    }

    /// <summary>Waits for finalization without indefinitely delaying the caller or publishing an incomplete file.</summary>
    public Task<WindowMediaResult> FinishAsync() => _finish.Value;

    public async ValueTask DisposeAsync() => _ = await FinishAsync().ConfigureAwait(false);

    private async Task<WindowMediaResult> FinishCoreAsync()
    {
        RequestStop();
        try
        {
            return await _worker.WaitAsync(FinishBudget).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Interlocked.Increment(ref s_stalledWorkers);
            _ = RemoveAbandonedVideoAsync();
            return new WindowMediaResult(null, null, false, "Window capture did not finish in time.");
        }
    }

    private async Task RemoveAbandonedVideoAsync()
    {
        try
        {
            await _worker.ConfigureAwait(false);
            RemoveIncompleteVideo();
        }
        finally
        {
            Interlocked.Decrement(ref s_stalledWorkers);
        }
    }

    private WindowMediaResult Capture(nint handle, int processId, nint excludedWindow, nint ownedScreenshotWindow)
    {
        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
                return CaptureOnWindows(handle, (uint)processId, excludedWindow, ownedScreenshotWindow);
            return new WindowMediaResult(null, null, false, "Window capture is unavailable.");
        }
        catch (Exception exception)
        {
            RemoveIncompleteVideo();
            return new WindowMediaResult(null, null, false, exception.Message);
        }
        finally
        {
            _started.TrySetResult(false);
            _detached.TrySetResult();
            _screenshots.Close();
        }
    }

    [SupportedOSPlatform("windows10.0.18362")]
    private WindowMediaResult CaptureOnWindows(nint handle, uint processId, nint excludedWindow, nint ownedScreenshotWindow)
    {
        using var apartment = new WindowsCaptureApartment();
        var root = new WindowIdentity(handle, processId);
        var target = ownedScreenshotWindow == 0 ? handle : root.RequireOwnedWindow(ownedScreenshotWindow, excludedWindow);
        var frameRevision = 0;
        WindowFrame? frame = null;
        MediaFoundationMp4Writer? writer = null;
        string? failure = null;
        string? savedVideo = null;
        var frameAtStop = false;
        var elapsed = Stopwatch.StartNew();
        var lastSample = -1L;
        var frameDuration = TimeSpan.TicksPerSecond / MediaFoundationMp4Writer.FramesPerSecond;
        try
        {
            try
            {
                using var capture = new NativeGraphicsCapture(target);
                _started.TrySetResult(true);
                while (true)
                {
                    var stopRequestedAt = StopRequestedAt;
                    var stoppingBeforeRead = stopRequestedAt != 0;
                    if (stoppingBeforeRead && Stopwatch.GetElapsedTime(stopRequestedAt) >= FinalFrameGrace)
                        break;

                    if (!root.IsAlive)
                    {
                        failure = "The captured window closed before the capture ended.";
                        break;
                    }

                    var current = ownedScreenshotWindow == 0 ? root.GetActiveTarget(excludedWindow)
                        : root.RequireOwnedWindow(ownedScreenshotWindow, excludedWindow);
                    if (current != target)
                    {
                        capture.OpenWindow(current);
                        target = current;
                    }
                    var updated = capture.ReadFrame(frame);
                    if (updated is not null)
                    {
                        frame = updated;
                        frameRevision = capture.SourceRevision;
                    }

                    var currentFrame = frameRevision == capture.SourceRevision ? frame : null;
                    if (currentFrame is not null)
                        _screenshots.SavePending(currentFrame, static (source, path, publish) => source.SavePng(path, publish));

                    var isFreshAtStop = stoppingBeforeRead && currentFrame is not null
                        && currentFrame.SystemRelativeTime >= Stopwatch.GetElapsedTime(0, stopRequestedAt);
                    var isFinalSample = stoppingBeforeRead && currentFrame is not null && (isFreshAtStop || updated is null);

                    if (currentFrame is not null && _videoPath is not null && failure is null
                        && (stoppingBeforeRead ? isFinalSample : updated is not null))
                    {
                        try
                        {
                            if (writer is null)
                            {
                                writer = new MediaFoundationMp4Writer(_videoPath);
                                _ownsVideo = true;
                                elapsed.Restart();
                            }
                            var time = lastSample < 0 ? 0 : Math.Max(elapsed.Elapsed.Ticks, lastSample + 1);
                            writer.WriteFrame(currentFrame, time, frameDuration);
                            lastSample = time;
                        }
                        catch (Exception exception)
                        {
                            failure = $"MP4 encoding failed: {exception.Message}";
                            writer?.Dispose();
                            writer = null;
                            RemoveIncompleteVideo();
                        }
                    }

                    if (isFinalSample)
                    {
                        frameAtStop = isFreshAtStop;
                        break;
                    }

                    if (!stoppingBeforeRead || updated is null)
                        Thread.Sleep(StopRequestedAt != 0 ? 15 : _videoPath is null ? 60 : 100);
                }
            }
            catch (Exception exception)
            {
                failure = exception.Message;
            }
            finally
            {
                _detached.TrySetResult();
            }

            if (writer is not null)
            {
                try
                {
                    writer.Finish();
                    savedVideo = _videoPath;
                }
                catch (Exception exception)
                {
                    failure = $"MP4 finalization failed: {exception.Message}";
                }
            }
        }
        finally
        {
            writer?.Dispose();
            if (savedVideo is null)
                RemoveIncompleteVideo();
        }

        if (frame is null)
            failure ??= "No frame was available for this window.";
        return new WindowMediaResult(frame, savedVideo, frameAtStop, failure);
    }

    private void RemoveIncompleteVideo()
    {
        if (_videoPath is null || !_ownsVideo)
            return;
        try { File.Delete(_videoPath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [SupportedOSPlatform("windows5.0")]
    private readonly unsafe struct WindowIdentity
    {
        private readonly HWND _root;
        private readonly uint _processId;
        private readonly uint _threadId;

        public WindowIdentity(nint handle, uint processId)
        {
            _root = new HWND((void*)handle);
            _processId = processId;
            _threadId = PInvoke.GetWindowThreadProcessId(_root, out var actualProcess);
            if (_threadId == 0 || actualProcess != processId)
                throw new InvalidOperationException("The window no longer belongs to the capture session.");
        }

        public bool IsAlive =>
            PInvoke.GetWindowThreadProcessId(_root, out var owner) == _threadId && owner == _processId;

        public nint GetActiveTarget(nint excluded)
        {
            var foreground = (nint)PInvoke.GetForegroundWindow().Value;
            return IsCapturableOwnedWindow(foreground, excluded) ? foreground : (nint)_root.Value;
        }

        public nint RequireOwnedWindow(nint window, nint excluded) => IsCapturableOwnedWindow(window, excluded)
            ? window : throw new InvalidOperationException("The selected owned window is no longer available for capture.");

        private bool IsCapturableOwnedWindow(nint window, nint excluded)
        {
            var candidate = new HWND((void*)window);
            if (candidate == _root || window == excluded
                || !PInvoke.IsWindowVisible(candidate) || PInvoke.IsIconic(candidate)
                || PInvoke.GetWindowThreadProcessId(candidate, out var owner) == 0 || owner != _processId)
                return false;

            var parent = candidate;
            for (var depth = 0; depth < 16; depth++)
            {
                parent = PInvoke.GetWindow(parent, GET_WINDOW_CMD.GW_OWNER);
                if (parent == HWND.Null || (nint)parent.Value == excluded)
                    break;
                if (parent == _root)
                    return true;
            }
            return false;
        }
    }
}

/// <summary>Only finalized video and a frame from the same capture session are exposed.</summary>
internal sealed class WindowMediaResult
{
    private readonly WindowFrame? _frame;

    internal WindowMediaResult(WindowFrame? frame, string? videoPath, bool frameAtStop, string? error)
    {
        _frame = frame;
        VideoPath = videoPath;
        FrameAtStop = frameAtStop;
        Error = error;
    }

    public string? VideoPath { get; }
    public bool FrameAtStop { get; }
    public string? Error { get; }
    public DateTimeOffset? FrameCapturedAt => _frame?.CapturedAt;

    public void SavePng(string path)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        (_frame ?? throw new InvalidOperationException("There is no captured frame.")).SavePng(path);
    }
}
