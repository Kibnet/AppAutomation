using System;
using System.IO;

namespace AppAutomation.Media;

internal static class PublishedMediaRetention
{
    internal static void DeleteExpired(string directory, DateTime nowUtc, Func<string, string, bool> ownsLabel)
    {
        try
        {
            var root = new DirectoryInfo(directory);
            if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0)
                return;

            var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in root.EnumerateFiles("*", options))
            {
                var extension = file.Extension;
                if (extension is not (".png" or ".mp4"))
                    continue;

                var stem = Path.GetFileNameWithoutExtension(file.Name);
                if (stem.Length <= 33 || stem[^33] != '-' || !Guid.TryParseExact(stem.AsSpan(^32), "N", out _)
                    || !ownsLabel(stem[..^33], extension))
                    continue;

                try
                {
                    var createdUtc = file.CreationTimeUtc;
                    if (createdUtc < nowUtc && createdUtc.AddMonths(1) <= nowUtc)
                        file.Delete();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Locked or inaccessible files are left for a later cleanup.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Retention must not prevent Recorder capture or a FlaUI run.
        }
    }
}
