using AppAutomation.Session.Contracts;
using AppAutomation.Windows.Media;
using FlaUI.Core.AutomationElements;

namespace AppAutomation.FlaUI.Session;

internal sealed class FlaUiFailureCapture : IDesktopFailureCapture
{
    private readonly WindowMediaRecording _recording;
    private readonly bool _missedStart;

    public FlaUiFailureCapture(Window window, int processId, string? temporaryVideoPath)
    {
        if (!window.Properties.NativeWindowHandle.TryGetValue(out var handle) || handle == 0)
            throw new InvalidOperationException("The FlaUI session did not expose a native capture window.");
        _recording = WindowMediaRecording.Start(handle, processId, temporaryVideoPath, includeOwnedPopupsInVideo: true);
        // Arm the source before returning to the test, not waiting for a rendered frame.
        // A blocked capture driver must not consume the existing UI operation budget.
        _missedStart = !_recording.Started.Wait(TimeSpan.FromSeconds(2));
        if (_missedStart)
            _recording.RequestStop();
    }

    public void RequestStop() => _recording.RequestStop();
    public Task DetachAsync() => _recording.DetachAsync();

    public async Task<DesktopFailureCaptureResult> FinishAsync()
    {
        var result = await _recording.FinishAsync().ConfigureAwait(false);
        return new DesktopFailureCaptureResult(_missedStart ? null : result.VideoPath,
            result.FrameCapturedAt.HasValue ? result.SavePng : null,
            result.FrameAtStop, result.FrameCapturedAt,
            _missedStart ? "Capture was not ready before the test started." : result.Error);
    }
}
