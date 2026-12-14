using System.Drawing;

namespace AppAutomation.Windows.Media;

internal readonly record struct VideoWindowLayer(Rectangle Bounds, WindowFrame Frame);

internal static class VideoWindowComposition
{
    internal static bool IsSupportedSize(Rectangle bounds) =>
        bounds.Width > 0 && bounds.Height > 0 && (long)bounds.Width * bounds.Height <= WindowFrame.MaximumPixels;

    internal static WindowFrame Compose(WindowFrame main, Rectangle mainBounds,
        IReadOnlyList<VideoWindowLayer> frontToBack, WindowFrame? reusable)
    {
        if (frontToBack.Count == 0)
            return main;

        var bounds = mainBounds;
        foreach (var layer in frontToBack)
        {
            var extended = Rectangle.Union(bounds, layer.Bounds);
            if (IsSupportedSize(extended))
                bounds = extended;
        }

        var result = reusable is not null && reusable.Width == bounds.Width && reusable.Height == bounds.Height
            ? reusable : new WindowFrame(bounds.Width, bounds.Height);
        result.CapturedAt = main.CapturedAt;
        result.SystemRelativeTime = main.SystemRelativeTime;
        // Areas outside the application windows are blank, not sampled from the desktop.
        if (bounds != mainBounds)
            Array.Clear(result.Pixels);
        CopyWindow(result, bounds, new VideoWindowLayer(mainBounds, main), blend: false);
        for (var index = frontToBack.Count - 1; index >= 0; index--)
            CopyWindow(result, bounds, frontToBack[index], blend: true);

        return result;
    }

    private static void CopyWindow(WindowFrame output, Rectangle outputBounds, VideoWindowLayer layer, bool blend)
    {
        var overlap = Rectangle.Intersect(outputBounds, layer.Bounds);
        if (overlap.Width <= 0 || overlap.Height <= 0)
            return;

        var sourceOffset = (overlap.Left - layer.Bounds.Left) * 4;
        var destinationOffset = (overlap.Left - outputBounds.Left) * 4;
        var bytes = overlap.Width * 4;
        for (var y = overlap.Top; y < overlap.Bottom; y++)
        {
            var source = layer.Frame.Pixels.AsSpan((y - layer.Bounds.Top) * layer.Frame.Width * 4 + sourceOffset, bytes);
            var destination = output.Pixels.AsSpan((y - outputBounds.Top) * output.Width * 4 + destinationOffset, bytes);
            if (blend)
                BlendRow(source, destination);
            else
                source.CopyTo(destination);
        }
    }

    private static void BlendRow(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        // Window textures use premultiplied BGRA, including transparent popup corners.
        for (var pixel = 0; pixel < source.Length; pixel += 4)
        {
            var alpha = source[pixel + 3];
            if (alpha == 0)
                continue;
            if (alpha == 255)
            {
                source.Slice(pixel, 4).CopyTo(destination.Slice(pixel, 4));
                continue;
            }

            for (var channel = pixel; channel < pixel + 3; channel++)
                destination[channel] = (byte)Math.Min(255, source[channel] + (destination[channel] * (255 - alpha) + 127) / 255);
        }
    }
}
