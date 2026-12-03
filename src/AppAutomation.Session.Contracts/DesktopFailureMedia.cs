using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("AppAutomation.TUnit")]
[assembly: InternalsVisibleTo("AppAutomation.FlaUI")]
[assembly: InternalsVisibleTo("DotnetDebug.AppAutomation.FlaUI.Tests")]

namespace AppAutomation.Session.Contracts;

// The registered test host supplies the current attempt, storage policy, and
// final outcome. The desktop provider knows only how to capture its own window.
internal static class DesktopFailureMedia
{
    internal static Func<Func<string?, IDesktopFailureCapture>, IDesktopFailureCapture?>? Register { get; set; }
}

internal interface IDesktopFailureCapture
{
    void RequestStop();
    Task DetachAsync();
    Task<DesktopFailureCaptureResult> FinishAsync();
}

internal sealed record DesktopFailureCaptureResult(
    string? VideoPath, Action<string>? SavePng, bool FrameAtStop, DateTimeOffset? FrameCapturedAt, string? Error);
