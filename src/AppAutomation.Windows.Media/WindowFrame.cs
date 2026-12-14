using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.Versioning;

namespace AppAutomation.Windows.Media;

internal sealed class WindowFrame(int width, int height)
{
    internal const int MaximumPixels = 16_777_216;

    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Pixels { get; } = new byte[checked(width * height * 4)];
    public TimeSpan SystemRelativeTime { get; set; }
    public DateTimeOffset CapturedAt { get; set; }

    [SupportedOSPlatform("windows")]
    public unsafe void SavePng(string path, Func<bool>? beginPublication = null)
    {
        var destination = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(directory);
        using var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppRgb);
        var image = bitmap.LockBits(new Rectangle(0, 0, Width, Height),
            ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            var rowBytes = Width * 4;
            for (var y = 0; y < Height; y++)
                Pixels.AsSpan(y * rowBytes, rowBytes)
                    .CopyTo(new Span<byte>((byte*)image.Scan0 + y * image.Stride, rowBytes));
        }
        finally
        {
            bitmap.UnlockBits(image);
        }

        var temporaryPath = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var published = false;
        try
        {
            using (output)
            {
                bitmap.Save(output, ImageFormat.Png);
            }

            if (beginPublication is not null && !beginPublication())
                return;

            File.Move(temporaryPath, destination);
            published = true;
        }
        finally
        {
            if (!published)
            {
                try { File.Delete(temporaryPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
