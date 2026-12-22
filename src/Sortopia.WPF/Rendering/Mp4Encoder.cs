using System.Runtime.InteropServices;

namespace Sortopia.WPF.Rendering;

/// <summary>Write timed, top-down BGR32 frames with the Windows Media Foundation H.264 sink.</summary>
internal static class Mp4Encoder
{
    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid H264 = new("34363248-0000-0010-8000-00aa00389b71");
    private static readonly Guid Rgb32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid Bitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid Interlace = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid PixelAspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static readonly Guid Stride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");

    // All calls, including finalization, run on the same worker thread.
    internal static void Write(string path, int width, int height, TimeSpan interval, IEnumerable<(byte[] Pixels, TimeSpan Duration)> frames)
    {
        MFStartup(0x20070, 0);
        IMFSinkWriter? writer = null;
        IMFMediaType? input = null, output = null;
        try
        {
            MFCreateSinkWriterFromURL(path, 0, 0, out writer);
            MFCreateMediaType(out output);
            Configure(output, H264, width, height, interval);
            output.SetUINT32(Bitrate, 8_000_000);
            writer.AddStream(output, out var stream);
            MFCreateMediaType(out input);
            Configure(input, Rgb32, width, height, interval);
            input.SetUINT32(Stride, width * 4);
            writer.SetInputMediaType(stream, input, 0);
            writer.BeginWriting();
            long time = 0;
            foreach (var (pixels, duration) in frames)
            {
                WriteFrame(writer, stream, pixels, time, duration.Ticks);
                time += duration.Ticks;
            }
            writer.FinalizeWriting();
        }
        finally
        {
            if (input is not null) Marshal.ReleaseComObject(input);
            if (output is not null) Marshal.ReleaseComObject(output);
            if (writer is not null) Marshal.ReleaseComObject(writer);
            MFShutdown();
        }
    }

    private static void Configure(IMFMediaType type, Guid format, int width, int height, TimeSpan interval)
    {
        static long Pair(int high, int low) => ((long)high << 32) | (uint)low;
        type.SetGUID(MajorType, Video);
        type.SetGUID(Subtype, format);
        type.SetUINT32(Interlace, 2); // Progressive
        type.SetUINT64(FrameSize, Pair(width, height));
        // Grid speeds are multiples of the shortest interval. Encode one sample per tick at that speed.
        type.SetUINT64(FrameRate, Pair(10_000, (int)(interval.Ticks / 1000)));
        type.SetUINT64(PixelAspect, Pair(1, 1));
    }

    private static void WriteFrame(IMFSinkWriter writer, int stream, byte[] pixels, long time, long duration)
    {
        MFCreateMemoryBuffer(pixels.Length, out var buffer);
        IMFSample? sample = null;
        try
        {
            buffer.Lock(out var address, 0, 0);
            try { Marshal.Copy(pixels, 0, address, pixels.Length); }
            finally { buffer.Unlock(); }
            buffer.SetCurrentLength(pixels.Length);
            MFCreateSample(out sample);
            sample.AddBuffer(buffer);
            sample.SetSampleTime(time);
            sample.SetSampleDuration(duration);
            writer.WriteSample(stream, sample);
        }
        finally
        {
            if (sample is not null) Marshal.ReleaseComObject(sample);
            Marshal.ReleaseComObject(buffer);
        }
    }

    [DllImport("mfplat.dll", PreserveSig = false)] private static extern void MFStartup(int version, int flags);
    [DllImport("mfplat.dll", PreserveSig = false)] private static extern void MFShutdown();
    [DllImport("mfplat.dll", PreserveSig = false)] private static extern void MFCreateMediaType(out IMFMediaType type);
    [DllImport("mfplat.dll", PreserveSig = false)] private static extern void MFCreateMemoryBuffer(int size, out IMFMediaBuffer buffer);
    [DllImport("mfplat.dll", PreserveSig = false)] private static extern void MFCreateSample(out IMFSample sample);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void MFCreateSinkWriterFromURL(string path, nint byteStream, nint attributes, out IMFSinkWriter writer);

    // The COM gaps skip unused slots in mfobjects.h and mfreadwrite.h, including inherited IMFAttributes.
    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaType
    {
        void _VtblGap1_18();
        void SetUINT32(in Guid key, int value);
        void SetUINT64(in Guid key, long value);
        void _VtblGap2_1();
        void SetGUID(in Guid key, in Guid value);
    }

    [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaBuffer
    {
        void Lock(out nint data, nint capacity, nint length);
        void Unlock();
        void _VtblGap1_1();
        void SetCurrentLength(int size);
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSample
    {
        void _VtblGap1_33();
        void SetSampleTime(long time);
        void _VtblGap2_1();
        void SetSampleDuration(long duration);
        void _VtblGap3_3();
        void AddBuffer(IMFMediaBuffer buffer);
    }

    [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSinkWriter
    {
        void AddStream(IMFMediaType type, out int stream);
        void SetInputMediaType(int stream, IMFMediaType type, nint attributes);
        void BeginWriting();
        void WriteSample(int stream, IMFSample sample);
        void _VtblGap1_4();
        void FinalizeWriting();
    }
}
