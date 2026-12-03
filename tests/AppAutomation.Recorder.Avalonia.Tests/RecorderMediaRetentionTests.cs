using TUnit.Assertions;
using TUnit.Core;

namespace AppAutomation.Recorder.Avalonia.Tests;

public sealed class RecorderMediaRetentionTests
{
    [Test]
    public async Task DeletesOnlyPublishedMediaAtTheCalendarMonthBoundary()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("The media retention test sets Windows file creation times.");
            return;
        }

        var creation = new DateTime(2026, 1, 31, 12, 0, 0, DateTimeKind.Utc);
        var expiry = new DateTime(2026, 2, 28, 12, 0, 0, DateTimeKind.Utc);
        var directory = Directory.CreateTempSubdirectory("appautomation-media-retention-");
        var nested = directory.CreateSubdirectory("nested");
        var files = new List<string>();
        try
        {
            var oldScreenshot = Write(directory, $"screenshot-{Guid.NewGuid():N}.png", creation);
            var oldVideo = Write(directory, $"video-{Guid.NewGuid():N}.mp4", creation);
            var freshVideo = Write(directory, $"video-{Guid.NewGuid():N}.mp4", creation.AddDays(1));
            var activeVideo = Write(directory, $"video-{Guid.NewGuid():N}.partial.mp4", creation);
            var unrelated = Write(directory, $"holiday-{Guid.NewGuid():N}.png", creation);
            var nestedScreenshot = Write(nested, $"screenshot-{Guid.NewGuid():N}.png", creation);

            RecorderSession.DeleteExpiredMedia(directory.FullName, expiry.AddTicks(-1));
            await Assert.That(File.Exists(oldScreenshot)).IsTrue();
            await Assert.That(File.Exists(oldVideo)).IsTrue();

            RecorderSession.DeleteExpiredMedia(directory.FullName, expiry);
            await Assert.That(File.Exists(oldScreenshot)).IsFalse();
            await Assert.That(File.Exists(oldVideo)).IsFalse();
            await Assert.That(File.Exists(freshVideo)).IsTrue();
            await Assert.That(File.Exists(activeVideo)).IsTrue();
            await Assert.That(File.Exists(unrelated)).IsTrue();
            await Assert.That(File.Exists(nestedScreenshot)).IsTrue();
        }
        finally
        {
            foreach (var file in files)
                File.Delete(file);
            nested.Delete();
            directory.Delete();
        }

        string Write(DirectoryInfo target, string name, DateTime createdUtc)
        {
            var path = Path.Combine(target.FullName, name);
            files.Add(path);
            File.WriteAllText(path, "fixture");
            File.SetLastWriteTimeUtc(path, expiry.AddMinutes(-1));
            File.SetCreationTimeUtc(path, createdUtc);
            return path;
        }
    }
}
