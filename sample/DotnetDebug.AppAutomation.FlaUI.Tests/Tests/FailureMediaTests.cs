using System.Buffers.Binary;
using System.Drawing;
using System.Runtime.Versioning;
using System.Text;
using AppAutomation.FlaUI.Session;
using AppAutomation.Session.Contracts;
using AppAutomation.Windows.Media;
using DotnetDebug.AppAutomation.FlaUI.Tests.Infrastructure;
using DotnetDebug.AppAutomation.TestHost;
using TUnit.Assertions;
using TUnit.Core;

namespace DotnetDebug.AppAutomation.FlaUI.Tests.Tests.UIAutomationTests;

public sealed class FailureMediaTests
{
    private bool _failDuringCleanup;

    [Test]
    [NotInParallel("DesktopUi")]
    public async Task FailedPlacementRetainsMediaFromTheWindowThatOpened()
    {
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_FAILURE_MEDIA_DESKTOP_SMOKE") != "1")
        {
            Skip.Test("Opt-in sample for failure media during desktop launch.");
            return;
        }

        DesktopUiAvailabilityGuard.SkipIfUnavailable();
        var directory = Directory.CreateTempSubdirectory("appautomation-failed-placement-");
        var video = Path.Combine(directory.FullName, "failure.mp4");
        var png = Path.Combine(directory.FullName, "failure.png");
        var previousRegistration = DesktopFailureMedia.Register;
        IDesktopFailureCapture? capture = null;
        DesktopFailureMedia.Register = create => capture = create(video);
        try
        {
            var options = DotnetDebugAppLaunchHost.CreateDesktopLaunchOptions(buildBeforeLaunch: false,
                windowPlacement: new DesktopWindowPlacement { Monitor = DesktopMonitorSelector.FromIndex(int.MaxValue) });
            var failure = Assert.Throws<InvalidOperationException>(() =>
            {
                using var session = DesktopAppSession.Launch(options);
            });
            await Assert.That(failure?.Message).Contains("Requested monitor");
            var result = await (capture ?? throw new InvalidOperationException("The launch did not reach a capture window."))
                .FinishAsync();
            await Assert.That(result.Error).IsNull();
            await Assert.That(result.VideoPath).IsEqualTo(video);
            (result.SavePng ?? throw new InvalidOperationException("The window closed before its first frame."))(png);
            await Assert.That(new FileInfo(video).Length).IsGreaterThan(0);
            await Assert.That(new FileInfo(png).Length).IsGreaterThan(0);
        }
        finally
        {
            DesktopFailureMedia.Register = previousRegistration;
            if (capture is not null)
                await capture.FinishAsync();
            File.Delete(png);
            File.Delete(video);
            directory.Delete(recursive: false);
        }
    }

    [Test]
    public async Task PopupCaptureAcceptsOnlyWindowsOwnedByTheCurrentSessionWindow()
    {
        var windows = new Dictionary<nint, (uint ProcessId, nint Owner)>
        {
            [2] = (10, 1),
            [3] = (10, 2),
            [4] = (20, 1),
            [5] = (10, 0),
            [6] = (10, 4)
        };
        bool IsOwned(nint window, nint excluded = 0) =>
            WindowCaptureScope.HasVerifiedOwner(window, 1, excluded, 10, handle => windows[handle]);

        await Assert.That(IsOwned(2)).IsTrue();
        await Assert.That(IsOwned(3)).IsTrue();
        await Assert.That(IsOwned(4)).IsFalse();
        await Assert.That(IsOwned(5)).IsFalse();
        await Assert.That(IsOwned(6)).IsFalse();
        await Assert.That(IsOwned(3, excluded: 2)).IsFalse();
    }

    [Test]
    public async Task PopupVideoDrawsLayersOverTheWindowWithoutChangingTheScreenshotFrame()
    {
        var main = new WindowFrame(3, 2);
        Array.Fill(main.Pixels, (byte)40);
        var popup = new WindowFrame(3, 1);
        new byte[] { 0, 0, 240, 255, 0, 0, 0, 0, 0, 60, 0, 255 }.CopyTo(popup.Pixels, 0);
        var frontPopup = new WindowFrame(1, 1);
        new byte[] { 64, 0, 0, 128 }.CopyTo(frontPopup.Pixels, 0);

        var mainBounds = new Rectangle(-100, 40, 3, 2);
        var video = VideoWindowComposition.Compose(main, mainBounds,
            [
                new VideoWindowLayer(new Rectangle(-99, 41, 1, 1), frontPopup),
                new VideoWindowLayer(new Rectangle(-99, 41, 3, 1), popup)
            ], reusable: null);

        await Assert.That(video.Width).IsEqualTo(4);
        await Assert.That(video.Height).IsEqualTo(2);
        // Outside the base window the canvas is blank unless an owned popup supplies a pixel.
        await Assert.That(video.Pixels.AsSpan(12, 4).ToArray()).IsEquivalentTo(new byte[] { 0, 0, 0, 0 });
        await Assert.That(video.Pixels[20]).IsEqualTo((byte)64);
        await Assert.That(video.Pixels[22]).IsEqualTo((byte)120);
        await Assert.That(video.Pixels[26]).IsEqualTo((byte)40);
        await Assert.That(video.Pixels[29]).IsEqualTo((byte)60);
        await Assert.That(main.Pixels.All(static component => component == 40)).IsTrue();
        await Assert.That(ReferenceEquals(VideoWindowComposition.Compose(main, mainBounds, [], video), main)).IsTrue();
    }

    [Test]
    public async Task WindowsEncoderWritesPngAndH264WithoutOpeningAWindow()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
            return;

        var directory = Directory.CreateTempSubdirectory("appautomation-encoding-");
        var png = Path.Combine(directory.FullName, "frame.png");
        var mp4 = Path.Combine(directory.FullName, "clip.mp4");
        try
        {
            EncodeSyntheticFrames(png, mp4);
            var pngBytes = await File.ReadAllBytesAsync(png);
            var videoBytes = await File.ReadAllBytesAsync(mp4);
            var video = Encoding.Latin1.GetString(videoBytes);
            await Assert.That(Convert.ToHexString(pngBytes.AsSpan(0, 8))).IsEqualTo("89504E470D0A1A0A");
            await Assert.That(video).Contains("ftyp");
            await Assert.That(video).Contains("avc1");
            await Assert.That(video).Contains("mdat");
            var description = video.IndexOf("stsd", StringComparison.Ordinal);
            await Assert.That(description).IsGreaterThanOrEqualTo(0);
            // The first sample entry follows the stsd type, version/flags and entry count.
            var entry = description + 12;
            await Assert.That(video.Substring(entry + 4, 4)).IsEqualTo("avc1");
            await Assert.That(BinaryPrimitives.ReadUInt16BigEndian(videoBytes.AsSpan(entry + 32, 2))).IsEqualTo((ushort)1920);
            await Assert.That(BinaryPrimitives.ReadUInt16BigEndian(videoBytes.AsSpan(entry + 34, 2))).IsEqualTo((ushort)1080);
        }
        finally
        {
            File.Delete(png);
            File.Delete(mp4);
            directory.Delete(recursive: false);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ScreenshotTimeoutAndPublicationAgreeOnTheResult(bool publicationStarted)
    {
        var directory = Directory.CreateTempSubdirectory("appautomation-screenshot-");
        var path = Path.Combine(directory.FullName, "screenshot.png");
        var testBudget = TimeSpan.FromSeconds(10);
        var readyToPublish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new ScreenshotRequests();

        void WritePng(WindowFrame frame, string output, Func<bool> beginPublication) => frame.SavePng(output, () =>
        {
            var accepted = publicationStarted && beginPublication();
            readyToPublish.SetResult();
            resume.Task.WaitAsync(testBudget).GetAwaiter().GetResult();
            return publicationStarted ? accepted : beginPublication();
        });

        try
        {
            using var timeout = new CancellationTokenSource();
            var screenshot = requests.SaveAsync(path, timeout.Token);
            var worker = Task.Run(() => requests.SavePending(new WindowFrame(8, 8), WritePng));
            try
            {
                await readyToPublish.Task.WaitAsync(testBudget);
                timeout.Cancel();
                if (publicationStarted)
                    await Assert.That(screenshot.IsCompleted).IsFalse();
                else
                    await Assert.ThrowsAsync<OperationCanceledException>(() => screenshot.WaitAsync(testBudget));

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    requests.SaveAsync(path, CancellationToken.None).WaitAsync(testBudget));
                await Assert.That(File.Exists(path)).IsFalse();
            }
            finally
            {
                resume.TrySetResult();
                await worker.WaitAsync(testBudget);
            }

            if (publicationStarted)
                await screenshot.WaitAsync(testBudget);

            await Assert.That(File.Exists(path)).IsEqualTo(publicationStarted);
            await Assert.That(directory.EnumerateFiles().Count()).IsEqualTo(publicationStarted ? 1 : 0);

            using var nextTimeout = new CancellationTokenSource();
            var nextScreenshot = requests.SaveAsync(path, nextTimeout.Token);
            nextTimeout.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => nextScreenshot.WaitAsync(testBudget));
        }
        finally
        {
            File.Delete(path);
            directory.Delete(recursive: false);
        }
    }

    [Test]
    [Arguments("pass")]
    [Arguments("fail")]
    [Arguments("retry-passes")]
    [Arguments("cleanup-failure")]
    [Retry(1)]
    public void FinalResultSmoke(string outcome)
    {
        // This smoke is run as a separate MTP invocation: the failing
        // parameter is intentional and is not part of an ordinary green run.
        if (Environment.GetEnvironmentVariable("APPAUTOMATION_FAILURE_MEDIA_SMOKE") != "1")
            return;

        var attempt = TestContext.Current!.Execution.CurrentRetryAttempt;
        var media = DesktopFailureMedia.Register?.Invoke(path => new SyntheticCapture(path, $"{outcome}:{attempt}"));
        if (media is null)
            throw new InvalidOperationException("The FlaUI test host did not register failure media.");
        TestContext.Current.Output.WriteLine($"Test's own output: {outcome}:{attempt}");
        TestContext.Current.Output.ErrorOutput.WriteLine($"Test's own stderr: {outcome}:{attempt}");
        _failDuringCleanup = outcome == "cleanup-failure";
        if (outcome == "fail" || outcome == "retry-passes" && attempt == 0)
            throw new InvalidOperationException($"Intentional smoke failure: {outcome}:{attempt}");
    }

    [After(Test)]
    public void FailOnlyWhenTheSmokeRequestsIt()
    {
        if (_failDuringCleanup)
            throw new InvalidOperationException("Intentional cleanup failure after a passing test body.");
    }

    [SupportedOSPlatform("windows8.0")]
    private static void EncodeSyntheticFrames(string png, string mp4)
    {
        using var apartment = new WindowsCaptureApartment();
        var frame = new WindowFrame(96, 64);
        Array.Fill(frame.Pixels, (byte)0x80);
        frame.SavePng(png);
        var largeWindow = new WindowFrame(2560, 1392);
        Array.Fill(largeWindow.Pixels, (byte)0x80);
        using var encoder = new MediaFoundationMp4Writer(mp4);
        for (var index = 0; index < 5; index++)
        {
            encoder.WriteFrame(index == 0 ? frame : largeWindow, index * TimeSpan.TicksPerSecond / 10, TimeSpan.TicksPerSecond / 10);
        }
        encoder.Finish();
    }

    private sealed class SyntheticCapture(string? video, string marker) : IDesktopFailureCapture
    {
        public void RequestStop() { }
        public Task DetachAsync() => Task.CompletedTask;
        public Task<DesktopFailureCaptureResult> FinishAsync()
        {
            if (video is not null)
                File.WriteAllText(video, marker);
            return Task.FromResult(new DesktopFailureCaptureResult(video, path => File.WriteAllText(path, marker),
                FrameAtStop: true, FrameCapturedAt: DateTimeOffset.UtcNow, Error: null));
        }
    }
}
