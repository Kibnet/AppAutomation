using AppAutomation.Media;
using AppAutomation.Session.Contracts;
using TUnit.Core;

namespace AppAutomation.TUnit;

internal sealed class FailureMediaAttempt(TestContext context, int number, Task? previousCleanup)
{
    private const string CustomMediaPrefix = "appautomation-";
    private static readonly Lazy<string?> RepositoryRoot = new(FindRepositoryRoot);

    private readonly string _id = Guid.NewGuid().ToString("N");
    private IDesktopFailureCapture? _capture;
    private string? _staging;
    private string? _root;
    private bool _customRoot;
    private string? _message;

    public TestContext Context { get; } = context;
    public int Number { get; } = number;

    internal IDesktopFailureCapture? Start(Func<string?, IDesktopFailureCapture> create, bool recordVideo)
    {
        try
        {
            var output = ResolveOutput();
            _root = output.Root;
            _customRoot = output.IsCustom;
            _staging = Path.Combine(output.StagingRoot, _id);
            Directory.CreateDirectory(_staging);
            var video = recordVideo ? Path.Combine(_staging, "failure.mp4") : null;
            _capture = create(video);
        }
        catch (Exception exception)
        {
            _message = exception.Message;
        }
        return _capture;
    }

    internal async Task DetachAsync()
    {
        try
        {
            if (_capture is not null)
                await _capture.DetachAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _message ??= exception.Message;
        }
    }

    internal async Task<StoredFailureMedia> CompleteAsync(bool persist, CancellationToken runCancellation = default)
    {
        var saved = new List<string>(2);
        try
        {
            if (_capture is null || _staging is null || _root is null)
                return new StoredFailureMedia(saved, _message);
            _capture.RequestStop();
            var result = await _capture.FinishAsync().ConfigureAwait(false);
            if (!persist || runCancellation.IsCancellationRequested)
                return new StoredFailureMedia(saved, null);
            _message ??= result.Error;
            if (result.SavePng is null && result.VideoPath is null)
                return new StoredFailureMedia(saved, _message ?? "No window frame was available.");

            Directory.CreateDirectory(_root);
            // Use the method name only as a label; attempts, including tests
            // with the same method name or arguments, still get unique files.
            var method = Context.Metadata.TestDetails.MethodName ?? string.Empty;
            var label = new string(method.Take(80)
                .Select(static c => IsLabelCharacter(c) ? c : '_').ToArray());
            var prefix = _customRoot ? CustomMediaPrefix : string.Empty;
            var fileStem = Path.Combine(_root, $"{prefix}{(label.Length == 0 ? "failure" : label)}-{_id}");
            if (result.SavePng is { } savePng)
            {
                try
                {
                    var stagedPng = Path.Combine(_staging, "failure.png");
                    savePng(stagedPng);
                    Publish(stagedPng, fileStem + ".png", saved);
                    if (!result.FrameAtStop)
                        AppendMessage($"PNG is the last available frame from the same attempt ({result.FrameCapturedAt:O}).");
                }
                catch (Exception exception)
                {
                    AppendMessage($"PNG unavailable: {exception.Message}");
                }
            }
            if (result.VideoPath is { } video
                && string.Equals(video, Path.Combine(_staging, "failure.mp4"), StringComparison.OrdinalIgnoreCase))
                Publish(video, fileStem + ".mp4", saved);
            return new StoredFailureMedia(saved, _message);
        }
        catch (Exception exception)
        {
            AppendMessage(exception.Message);
            return new StoredFailureMedia(saved, _message);
        }
        finally
        {
            if (_staging is not null)
                CleanupStaging(_staging);
            // A fast retry can finish before the abandoned attempt finishes
            // encoding. Keep its cleanup owned by this test's end-of-result.
            if (previousCleanup is not null)
                await previousCleanup.ConfigureAwait(false);
        }
    }

    internal static void DeleteExpiredMedia()
    {
        try
        {
            var output = ResolveOutput();
            PublishedMediaRetention.DeleteExpired(output.Root, DateTime.UtcNow,
                (label, _) => OwnsLabel(label, output.IsCustom));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // An invalid output location is reported by capture itself, not by maintenance.
        }
    }

    private static bool OwnsLabel(string label, bool customRoot)
    {
        if (customRoot)
        {
            if (!label.StartsWith(CustomMediaPrefix, StringComparison.Ordinal))
                return false;
            label = label[CustomMediaPrefix.Length..];
        }
        return label.Length is > 0 and <= 80 && label.All(IsLabelCharacter);
    }

    private static bool IsLabelCharacter(char c) => char.IsLetterOrDigit(c) || c is '_' or '-';

    private static (string Root, string StagingRoot, bool IsCustom) ResolveOutput()
    {
        var configuredRoot = Environment.GetEnvironmentVariable("APPAUTOMATION_FLAUI_MEDIA_DIR");
        if (!string.IsNullOrWhiteSpace(configuredRoot))
        {
            var root = Path.GetFullPath(configuredRoot, AppContext.BaseDirectory);
            return (root, Path.Combine(root, ".staging"), true);
        }

        var repository = RepositoryRoot.Value;
        var testResults = Path.Combine(repository ?? AppContext.BaseDirectory, "TestResults");
        return (Path.Combine(repository ?? testResults, "AppAutomationMedia"),
            Path.Combine(testResults, ".AppAutomationMedia-staging"), false);
    }

    private static string? FindRepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var gitMarker = Path.Combine(directory.FullName, ".git");
            if (Directory.Exists(gitMarker) || File.Exists(gitMarker))
                return directory.FullName;
        }
        return null;
    }

    private static void Publish(string source, string destination, List<string> paths)
    {
        if (!File.Exists(source) || new FileInfo(source).Length == 0)
            throw new IOException("Capture did not produce a readable file.");
        File.Move(source, destination);
        paths.Add(destination);
    }

    private void AppendMessage(string message) => _message = _message is null ? message : $"{_message} {message}";

    private static void CleanupStaging(string staging)
    {
        try
        {
            File.Delete(Path.Combine(staging, "failure.png"));
            File.Delete(Path.Combine(staging, "failure.mp4"));
            Directory.Delete(staging, recursive: false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal sealed record StoredFailureMedia(IReadOnlyList<string> Paths, string? Message);
