using System.Runtime.InteropServices;
using Convertino.Services;

namespace Convertino.Native;

/// <summary>MP4 with the H.264 and AAC encoders that come with Windows (Media Foundation), for recording without ffmpeg.</summary>
sealed unsafe class MfWriter : IVideoWriter
{
    const int Version = 0x20070; // MF_VERSION
    const long Second = 10_000_000;
    static readonly Guid
        MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d"), FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"),
        PixelAspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"), Interlace = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"),
        AvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e"), Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036"),
        Range = new("c21b8ee5-b956-4071-8daf-325edf5cab11"), Matrix = new("3e23d450-2c75-4d25-a00e-b91670d12327"),
        Primaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935"), Transfer = new("5fb0fce9-be5c-4935-a811-ec838f8eed93"),
        Stride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"), SampleSize = new("dad3ab78-1990-408b-bce2-eba673dacc10"),
        Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"), SamplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"),
        BitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"), BlockAlign = new("322de230-9eeb-43bd-ab7a-ff412251541d"),
        BytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731"),
        Video = new("73646976-0000-0010-8000-00aa00389b71"), Audio = new("73647561-0000-0010-8000-00aa00389b71"),
        H264 = new("34363248-0000-0010-8000-00aa00389b71"), Nv12Type = new("3231564e-0000-0010-8000-00aa00389b71"),
        Aac = new("00001610-0000-0010-8000-00aa00389b71"), Pcm = new("00000001-0000-0010-8000-00aa00389b71"),
        Hardware = new("a634a91c-822b-41b9-a494-4de4643612b0"), Container = new("150ff23f-4abc-478b-ac4f-e1916fba1cca"), Mp4 = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a"),
        RateMode = new("1c0608e9-370c-4710-8a58-cb6181c42423"), Quality = new("fcbf57a3-7ea5-4b0c-9644-69b40c39c391");

    [DllImport("mfplat.dll")] static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll")] static extern int MFShutdown();
    [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IntPtr attributes, int size);
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfplat.dll")] static extern int MFCreateSample(out IntPtr sample);
    [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(int size, out IntPtr buffer);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] static extern int MFCreateSinkWriterFromURL(string url, IntPtr stream, IntPtr attributes, out IntPtr writer);

    readonly int _size;
    readonly int _video, _audio = -1;
    ComPtr _writer;
    long _pictures, _samples;
    bool _started;

    public MfWriter(string path, int w, int h, bool sound)
    {
        _size = w * h * 3 / 2;
        try { ComPtr.Check(MFStartup(Version, 0)); }
        catch (DllNotFoundException) { throw new InvalidOperationException(L.En("This Windows comes without video encoders. Install the Media Feature Pack from its optional features, or ffmpeg")); }
        _started = true;
        try
        {
            ComPtr.Check(MFCreateAttributes(out var a, 2));
            using var options = new ComPtr(a);
            Set(options, Hardware, 1);
            Set(options, Container, Mp4);
            ComPtr.Check(MFCreateSinkWriterFromURL(path, IntPtr.Zero, options.P, out var writer));
            _writer = new(writer);

            using var outVideo = VideoType(w, h, H264);
            // text needs more than camera pictures; frames that don't change cost next to nothing anyway
            Set(outVideo, AvgBitrate, (int)Math.Clamp(w * (long)h * 5, 2_000_000, 24_000_000));
            Set(outVideo, Profile, 77); // main
            _video = Add(outVideo);
            using var inVideo = VideoType(w, h, Nv12Type);
            Set(inVideo, Stride, w);
            Set(inVideo, SampleSize, _size);
            // the same sharpness throughout and small files when little moves; an encoder that can't (some graphics cards) keeps to the bitrate
            ComPtr.Check(MFCreateAttributes(out var q, 2));
            using var quality = new ComPtr(q);
            Set(quality, RateMode, 3);
            Set(quality, Quality, 75);
            if (TryInput(_video, inVideo, quality) < 0) Input(_video, inVideo);
            if (sound)
            {
                using var outAudio = AudioType(Aac);
                Set(outAudio, BytesPerSecond, 20_000);
                _audio = Add(outAudio);
                using var inAudio = AudioType(Pcm);
                Set(inAudio, BlockAlign, 4);
                Set(inAudio, BytesPerSecond, Recorder.SoundRate * 4);
                Input(_audio, inAudio);
            }
            ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, int>)_writer[5])(_writer.This)); // BeginWriting
        }
        catch { Dispose(); throw; }
    }

    static ComPtr VideoType(int w, int h, Guid subtype)
    {
        ComPtr.Check(MFCreateMediaType(out var p));
        var t = new ComPtr(p);
        Set(t, MajorType, Video);
        Set(t, Subtype, subtype);
        Set(t, FrameSize, (long)w << 32 | (uint)h);
        Set(t, FrameRate, (long)Recorder.Fps << 32 | 1);
        Set(t, PixelAspect, 1L << 32 | 1);
        Set(t, Interlace, 2);  // progressive
        Set(t, Range, 2);      // 16–235
        Set(t, Matrix, 1);     // BT.709, and the two below
        Set(t, Primaries, 2);
        Set(t, Transfer, 5);
        return t;
    }

    static ComPtr AudioType(Guid subtype)
    {
        ComPtr.Check(MFCreateMediaType(out var p));
        var t = new ComPtr(p);
        Set(t, MajorType, Audio);
        Set(t, Subtype, subtype);
        Set(t, Channels, 2);
        Set(t, SamplesPerSecond, Recorder.SoundRate);
        Set(t, BitsPerSample, 16);
        return t;
    }

    static void Set(ComPtr a, Guid key, int value) => ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, Guid*, int, int>)a[21])(a.This, &key, value));
    static void Set(ComPtr a, Guid key, long value) => ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, Guid*, long, int>)a[22])(a.This, &key, value));
    static void Set(ComPtr a, Guid key, Guid value) => ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, Guid*, Guid*, int>)a[24])(a.This, &key, &value));

    int Add(ComPtr type)
    {
        int index;
        ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, void*, int*, int>)_writer[3])(_writer.This, type.This, &index));
        return index;
    }

    int TryInput(int stream, ComPtr type, ComPtr how) => ((delegate* unmanaged[Stdcall]<void*, int, void*, void*, int>)_writer[4])(_writer.This, stream, type.This, how.This);
    void Input(int stream, ComPtr type) => ComPtr.Check(TryInput(stream, type, default));

    void Write(int stream, ReadOnlySpan<byte> data, long time, long duration)
    {
        ComPtr.Check(MFCreateMemoryBuffer(data.Length, out var b));
        using var buffer = new ComPtr(b);
        byte* to;
        ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, byte**, int*, int*, int>)buffer[3])(buffer.This, &to, null, null));
        data.CopyTo(new Span<byte>(to, data.Length));
        ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, int>)buffer[4])(buffer.This));
        ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, int, int>)buffer[6])(buffer.This, data.Length));
        ComPtr.Check(MFCreateSample(out var s));
        using var sample = new ComPtr(s);
        ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, void*, int>)sample[42])(sample.This, buffer.This));
        ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, long, int>)sample[36])(sample.This, time));
        ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, long, int>)sample[38])(sample.This, duration));
        // waits while the encoder is behind, so samples don't pile up
        ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, int, void*, int>)_writer[6])(_writer.This, stream, sample.This));
    }

    public void Picture(byte[] nv12)
    {
        long at = _pictures * Second / Recorder.Fps, next = ++_pictures * Second / Recorder.Fps;
        Write(_video, nv12.AsSpan(0, _size), at, next - at);
    }

    public void Sound(ReadOnlySpan<short> stereo)
    {
        if (_audio < 0) return;
        long at = _samples * Second / Recorder.SoundRate;
        _samples += stereo.Length / 2;
        Write(_audio, MemoryMarshal.AsBytes(stereo), at, _samples * Second / Recorder.SoundRate - at);
    }

    public void Finish()
    {
        ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, int>)_writer[11])(_writer.This)); // Finalize
    }

    public void Dispose()
    {
        _writer.Dispose();
        if (_started) MFShutdown();
        _started = false;
    }
}
