using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;

namespace AppAutomation.Windows.Media;

[SupportedOSPlatform("windows8.0")]
internal sealed unsafe class MediaFoundationMp4Writer : IDisposable
{
    public const int FramesPerSecond = 10;
    private const int VideoWidth = 1920;
    private const int VideoHeight = 1080;
    private const int VideoStride = VideoWidth * 4;
    private const uint TargetBitRate = 8_000_000;

    private readonly uint _streamIndex;
    private nint _writer;
    private bool _initialized;

    public MediaFoundationMp4Writer(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        // Reserve our own output. A pre-existing file is never opened or
        // deleted by cleanup of a failed encoder initialization.
        using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }

        try
        {
            PInvoke.MFStartup(0x00020070, 0).ThrowOnFailure(); // MF_VERSION, MFSTARTUP_FULL
            _initialized = true;
            IMFSinkWriter* writer = null;
            PInvoke.MFCreateSinkWriterFromURL(path, null, null, &writer).ThrowOnFailure();
            _writer = (nint)writer;
            IMFMediaType* output = null;
            IMFMediaType* input = null;
            try
            {
                PInvoke.MFCreateMediaType(&output).ThrowOnFailure();
                SetVideoFormat(output, PInvoke.MFVideoFormat_H264);
                output->SetUINT32(PInvoke.MF_MT_AVG_BITRATE, TargetBitRate);
                uint index = 0;
                writer->AddStream(output, &index);
                _streamIndex = index;

                PInvoke.MFCreateMediaType(&input).ThrowOnFailure();
                SetVideoFormat(input, PInvoke.MFVideoFormat_RGB32);
                input->SetUINT32(PInvoke.MF_MT_DEFAULT_STRIDE, VideoStride);
                writer->SetInputMediaType(index, input, null);
                writer->BeginWriting();
            }
            finally
            {
                NativeCom.Release((nint)input);
                NativeCom.Release((nint)output);
            }
        }
        catch
        {
            Dispose();
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    public void WriteFrame(WindowFrame frame, long timestamp, long duration)
    {
        const int length = VideoStride * VideoHeight;
        IMFMediaBuffer* buffer = null;
        IMFSample* sample = null;
        try
        {
            PInvoke.MFCreateMemoryBuffer((uint)length, &buffer).ThrowOnFailure();
            byte* target = null;
            buffer->Lock(&target, null, null);
            try
            {
                CopyFrame(frame, new Span<byte>(target, length));
            }
            finally
            {
                buffer->Unlock();
            }
            buffer->SetCurrentLength((uint)length);
            PInvoke.MFCreateSample(&sample).ThrowOnFailure();
            sample->AddBuffer(buffer);
            sample->SetSampleTime(timestamp);
            sample->SetSampleDuration(duration);
            ((IMFSinkWriter*)_writer)->WriteSample(_streamIndex, sample);
        }
        finally
        {
            NativeCom.Release((nint)sample);
            NativeCom.Release((nint)buffer);
        }
    }

    public void Finish() => ((IMFSinkWriter*)_writer)->Finalize();

    private void SetVideoFormat(IMFMediaType* type, Guid subtype)
    {
        type->SetGUID(PInvoke.MF_MT_MAJOR_TYPE, PInvoke.MFMediaType_Video);
        type->SetGUID(PInvoke.MF_MT_SUBTYPE, subtype);
        type->SetUINT32(PInvoke.MF_MT_INTERLACE_MODE, (uint)MFVideoInterlaceMode.MFVideoInterlace_Progressive);
        type->SetUINT64(PInvoke.MF_MT_FRAME_SIZE, Pack(VideoWidth, VideoHeight));
        type->SetUINT64(PInvoke.MF_MT_FRAME_RATE, Pack(FramesPerSecond, 1));
        type->SetUINT64(PInvoke.MF_MT_PIXEL_ASPECT_RATIO, Pack(1, 1));
    }

    private static ulong Pack(uint high, uint low) => ((ulong)high << 32) | low;

    private void CopyFrame(WindowFrame frame, Span<byte> output)
    {
        if (frame.Width == VideoWidth && frame.Height == VideoHeight)
        {
            frame.Pixels.CopyTo(output);
            return;
        }

        output.Clear();
        var sourceStride = frame.Width * 4;
        var ratio = Math.Min(1, Math.Min((double)VideoWidth / frame.Width, (double)VideoHeight / frame.Height));
        var scaledWidth = Math.Clamp((int)(ratio * frame.Width), 1, VideoWidth);
        var scaledHeight = Math.Clamp((int)(ratio * frame.Height), 1, VideoHeight);
        var left = (VideoWidth - scaledWidth) / 2;
        var top = (VideoHeight - scaledHeight) / 2;
        if (ratio == 1)
        {
            for (var y = 0; y < frame.Height; y++)
                frame.Pixels.AsSpan(y * sourceStride, sourceStride)
                    .CopyTo(output.Slice((top + y) * VideoStride + left * 4, sourceStride));
            return;
        }

        fixed (byte* source = frame.Pixels, destination = output)
        {
            using var inputBitmap = new Bitmap(frame.Width, frame.Height, sourceStride, PixelFormat.Format32bppRgb, (nint)source);
            using var outputBitmap = new Bitmap(VideoWidth, VideoHeight, VideoStride, PixelFormat.Format32bppRgb, (nint)destination);
            using var graphics = Graphics.FromImage(outputBitmap);
            using var sampling = new ImageAttributes();
            sampling.SetWrapMode(WrapMode.TileFlipXY);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(inputBitmap, new Rectangle(left, top, scaledWidth, scaledHeight),
                0, 0, frame.Width, frame.Height, GraphicsUnit.Pixel, sampling);
        }
    }

    public void Dispose()
    {
        NativeCom.Release(ref _writer);
        if (_initialized)
        {
            _initialized = false;
            PInvoke.MFShutdown();
        }
    }
}
