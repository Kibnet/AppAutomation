using System.Diagnostics;
using AppAutomation.Media;
using AppAutomation.Windows.Media;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace AppAutomation.Recorder.Avalonia;

internal sealed partial class RecorderSession
{
    private WindowMediaRecording? _mediaVideo;
    private Window? _mediaOverlay;
    private string? _mediaDirectory;
    private string? _lastMediaCleanupDirectory;
    private DateOnly? _lastMediaCleanupDay;
    private bool _mediaSaving;
    private bool _screenshotPending;

    internal bool IsMediaSupported => WindowMediaRecording.IsSupported && GetMediaHandle(_window) != 0;
    internal bool IsMediaVideoRecording => _mediaVideo is not null;
    internal bool CanToggleMediaVideo => !_isDisposed && IsMediaSupported && !_mediaSaving;
    internal bool CanCaptureScreenshot => !_isDisposed && IsMediaSupported && !_screenshotPending;
    internal string? MediaDirectory => _mediaDirectory;
    internal string? MediaStatus { get; private set; }

    internal void SetMediaOverlay(Window? window)
    {
        _mediaOverlay = window;
        if (window is not null && IsMediaSupported)
            QueueMediaCleanup(ResolveMediaDirectory());
    }

    internal async Task ToggleMediaVideoAsync()
    {
        if (!CanToggleMediaVideo)
            return;

        if (_mediaVideo is not null)
        {
            await StopMediaVideoAsync();
            return;
        }

        try
        {
            var path = Path.Combine(EnsureMediaDirectory(), $"video-{Guid.NewGuid():N}.partial.mp4");
            var recording = StartMediaCapture(path);
            _mediaVideo = recording;
            SetMediaStatus("Starting video…");
            var started = await recording.Started.WaitAsync(TimeSpan.FromSeconds(2));
            if (!ReferenceEquals(_mediaVideo, recording))
                return;
            if (started)
                SetMediaStatus("● Recording video");
            else
                await StopMediaVideoAsync();
        }
        catch (Exception exception)
        {
            if (_mediaVideo is not null)
                await StopMediaVideoAsync();
            SetMediaStatus($"Video could not start: {exception.Message}");
        }
    }

    internal async Task StopMediaVideoAsync()
    {
        if (_mediaVideo is not { } recording)
            return;
        _mediaVideo = null;
        _mediaSaving = true;
        var stepNumber = StepCount;
        recording.RequestStop();
        SetMediaStatus("Saving video…");
        try
        {
            var result = await recording.FinishAsync();
            if (result.VideoPath is { } path && File.Exists(path))
            {
                var output = path[..^".partial.mp4".Length] + ".mp4";
                await Task.Run(() => File.Move(path, output));
                await WriteMediaMarkerAsync("Video", output, stepNumber);
                SetMediaStatus(result.Error is null ? $"Video saved: {output}" : $"Video saved with a warning: {output}. {result.Error}");
            }
            else
            {
                SetMediaStatus($"Video not saved: {result.Error ?? "no video was captured."}");
            }
        }
        catch (Exception exception)
        {
            SetMediaStatus($"Video not saved: {exception.Message}");
        }
        finally
        {
            _mediaSaving = false;
            NotifyMediaChanged();
        }
    }

    internal async Task CaptureMediaScreenshotAsync(Control? focused = null)
    {
        if (!CanCaptureScreenshot)
            return;
        _screenshotPending = true;
        var stepNumber = StepCount;
        SetMediaStatus("Capturing screenshot…");
        try
        {
            var path = Path.Combine(EnsureMediaDirectory(), $"screenshot-{Guid.NewGuid():N}.png");
            // Native Avalonia popups don't activate their HWND and aren't part of the root's capture.
            var popup = focused is not null && TopLevel.GetTopLevel(focused) is PopupRoot popupRoot
                ? GetMediaHandle(popupRoot) : 0;
            if (popup == 0 && _mediaVideo is { } video)
            {
                await video.SaveScreenshotAsync(path);
            }
            else
            {
                await using var snapshot = StartMediaCapture(videoPath: null, ownedScreenshotWindow: popup);
                await snapshot.SaveScreenshotAsync(path);
            }
            await WriteMediaMarkerAsync("Screenshot", path, stepNumber);
            SetMediaStatus($"Screenshot saved: {path}");
        }
        catch (Exception exception)
        {
            SetMediaStatus($"Screenshot not saved: {exception.Message}");
        }
        finally
        {
            _screenshotPending = false;
            NotifyMediaChanged();
        }
    }

    internal void OpenMediaFolder()
    {
        if (_mediaDirectory is not { } directory || !Directory.Exists(directory))
            return;
        QueueMediaCleanup(directory);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            SetMediaStatus($"Cannot open the media folder: {exception.Message}");
        }
    }

    private WindowMediaRecording StartMediaCapture(string? videoPath, nint ownedScreenshotWindow = 0) =>
        WindowMediaRecording.Start(GetMediaHandle(_window), Environment.ProcessId, videoPath,
            GetMediaHandle(_mediaOverlay), ownedScreenshotWindow);

    private string EnsureMediaDirectory()
    {
        var directory = _mediaDirectory ??= ResolveMediaDirectory();
        QueueMediaCleanup(directory);
        return directory;
    }

    private string ResolveMediaDirectory()
    {
        var root = Path.GetDirectoryName(DiagnosticLogFilePath);
        if (string.IsNullOrEmpty(root))
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppAutomation", "Recorder");
        return Path.Combine(root, "media");
    }

    private void QueueMediaCleanup(string directory)
    {
        var nowUtc = DateTime.UtcNow;
        var day = DateOnly.FromDateTime(nowUtc);
        if (_lastMediaCleanupDay == day && _lastMediaCleanupDirectory == directory)
            return;

        _lastMediaCleanupDay = day;
        _lastMediaCleanupDirectory = directory;
        _ = Task.Run(() => DeleteExpiredMedia(directory, nowUtc));
    }

    internal static void DeleteExpiredMedia(string directory, DateTime nowUtc) =>
        PublishedMediaRetention.DeleteExpired(directory, nowUtc, static (label, extension) =>
            (label, extension) is ("screenshot", ".png") or ("video", ".mp4"));

    private static nint GetMediaHandle(TopLevel? window) =>
        window?.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle ? handle.Handle : 0;

    private Task WriteMediaMarkerAsync(string kind, string path, int stepNumber) => !_diagnosticWriter.IsEnabled
        ? Task.CompletedTask
        : Task.Run(() => _diagnosticWriter.Append(RecorderDiagnosticsEventIds.MediaSaved,
            $"{kind}: {path}{Environment.NewLine}LastStep: {(stepNumber == 0 ? "none" : stepNumber.ToString())}"));

    private void SetMediaStatus(string message)
    {
        MediaStatus = message;
        NotifyMediaChanged();
    }

    private void NotifyMediaChanged()
    {
        if (!_isDisposed)
            SessionChanged?.Invoke(this, EventArgs.Empty);
    }
}
