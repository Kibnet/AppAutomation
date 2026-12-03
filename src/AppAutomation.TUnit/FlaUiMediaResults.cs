using System.Collections.Concurrent;
using AppAutomation.Session.Contracts;
using Microsoft.Testing.Platform.Extensions.Messages;
using TUnit.Core;

namespace AppAutomation.TUnit;

internal sealed class FlaUiMediaResults(bool recordVideo)
{
    internal static Func<TestContext, Task>? BeforeWindowCleanup { get; set; }
    private readonly ConcurrentDictionary<(string Session, string Test), FailureMediaAttempt> _attempts = new();

    internal IDesktopFailureCapture? BeginForCurrentTest(Func<string?, IDesktopFailureCapture> create)
    {
        if (TestContext.Current is not { } context || !context.Execution.ReportResult
            || TestSessionContext.Current is not { } session)
            return null;

        var id = (session.Id, context.Metadata.TestDetails.TestId);
        var number = context.Execution.CurrentRetryAttempt;
        Task? previousCleanup = null;
        if (_attempts.TryGetValue(id, out var previous))
        {
            if (ReferenceEquals(previous.Context, context) && previous.Number == number)
                return null;
            if (!_attempts.TryRemove(new KeyValuePair<(string, string), FailureMediaAttempt>(id, previous)))
                return null;
            previousCleanup = previous.CompleteAsync(persist: false);
        }

        var attempt = new FailureMediaAttempt(context, number, previousCleanup);
        if (!_attempts.TryAdd(id, attempt))
            return null;
        return attempt.Start(create, recordVideo);
    }

    internal async Task DetachBeforeCleanupAsync(TestContext context)
    {
        if (TestSessionContext.Current is { } session
            && _attempts.TryGetValue((session.Id, context.Metadata.TestDetails.TestId), out var attempt)
            && ReferenceEquals(attempt.Context, context)
            && attempt.Number == context.Execution.CurrentRetryAttempt)
            await attempt.DetachAsync().ConfigureAwait(false);
    }

    internal async Task<TestNodeUpdateMessage> CompleteAsync(TestNodeUpdateMessage update, CancellationToken runCancellation)
    {
        var node = update.TestNode;
        if (node.Properties.FirstOrDefault<TestNodeStateProperty>() is not { } state
            || state is DiscoveredTestNodeStateProperty or InProgressTestNodeStateProperty
            || !_attempts.TryRemove((update.SessionUid.Value, node.Uid.Value), out var attempt))
            return update;

        // A host cancellation can reach TUnit as a terminal failure. A
        // per-test timeout does not cancel the MTP request.
        var failed = !runCancellation.IsCancellationRequested
            && state is FailedTestNodeStateProperty or ErrorTestNodeStateProperty or TimeoutTestNodeStateProperty;
        var persist = failed && attempt.Context.Execution.CurrentRetryAttempt == attempt.Number;
        try
        {
            var result = await attempt.CompleteAsync(persist, runCancellation).ConfigureAwait(false);
            return persist ? WithMedia(update, result) : update;
        }
        catch (Exception exception)
        {
            return failed && !runCancellation.IsCancellationRequested
                ? WithMedia(update, new StoredFailureMedia([], exception.Message)) : update;
        }
    }

    internal async Task DiscardUnreportedAsync(string sessionId)
    {
        foreach (var entry in _attempts)
            if (string.Equals(entry.Key.Session, sessionId, StringComparison.Ordinal) && _attempts.TryRemove(entry))
                await entry.Value.CompleteAsync(persist: false).ConfigureAwait(false);
    }

    private static TestNodeUpdateMessage WithMedia(TestNodeUpdateMessage update, StoredFailureMedia media)
    {
        if (media.Paths.Count == 0 && media.Message is null)
            return update;

        var node = update.TestNode;
        var originalOutput = node.Properties.FirstOrDefault<StandardOutputProperty>()?.StandardOutput;
        var lines = media.Paths.Select(static path => $"UI failure artifact: {path}").ToList();
        if (media.Message is not null)
            lines.Add($"UI failure media: {media.Message}");
        var output = string.Join(Environment.NewLine, lines);
        var properties = new PropertyBag(node.Properties.AsEnumerable().Where(static property => property is not StandardOutputProperty));
        properties.Add(new StandardOutputProperty(string.IsNullOrEmpty(originalOutput) ? output :
            $"{originalOutput.TrimEnd('\r', '\n')}{Environment.NewLine}{output}"));

        // Do not hand media files to preconfigured CI attachment publishers.
        if (Environment.GetEnvironmentVariable("CI") is null
            && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null
            && Environment.GetEnvironmentVariable("TF_BUILD") is null)
        {
            foreach (var path in media.Paths)
            {
                var name = Path.GetExtension(path) == ".png" ? "FlaUI failure screenshot" : "FlaUI failure video";
                properties.Add(new FileArtifactProperty(new FileInfo(path), name, path));
            }
        }

        return new TestNodeUpdateMessage(update.SessionUid, new TestNode
        {
            Uid = node.Uid,
            DisplayName = node.DisplayName,
            Properties = properties,
        }, update.ParentTestNodeUid);
    }
}
