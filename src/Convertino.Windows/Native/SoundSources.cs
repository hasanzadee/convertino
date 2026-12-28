using System.Runtime.InteropServices;
using Convertino.Services;

namespace Convertino.Native;

/// <summary>What the computer plays, or the microphone, from the Windows sound system. It does the conversion to 48 kHz stereo itself.</summary>
sealed unsafe class SoundSource : ISoundSource
{
    [DllImport("ole32.dll")] static extern int CoCreateInstance(in Guid cls, IntPtr outer, int context, in Guid iid, out IntPtr o);
    static readonly Guid Enumerator = new("bcde0395-e52f-467c-8e3d-c4579291692e"), IEnumerator = new("a95664d2-9614-4f35-a746-de8db63617e6"),
        AudioClient = new("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2"), Capture = new("c8adbd64-e71e-48a0-a4de-185c395cd317"), Float = new("00000003-0000-0010-8000-00aa00389b71");

    ComPtr _client, _capture;
    Thread? _thread;
    volatile bool _end;

    /// <summary>Opens the device without listening yet, so a missing or blocked one is known before the recording starts.</summary>
    public SoundSource(bool microphone)
    {
        try
        {
            ComPtr.Check(CoCreateInstance(Enumerator, IntPtr.Zero, 1, IEnumerator, out var e));
            using var all = new ComPtr(e);
            IntPtr d, c, s;
            ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, int, int, IntPtr*, int>)all[4])(all.This, microphone ? 1 : 0, 0, &d));
            using var device = new ComPtr(d);
            var iid = AudioClient;
            ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, Guid*, int, void*, IntPtr*, int>)device[3])(device.This, &iid, 1, null, &c));
            _client = new(c);
            // WAVEFORMATEXTENSIBLE: float, 2 channels, 48 kHz
            var f = stackalloc byte[40];
            new Span<byte>(f, 40).Clear();
            *(ushort*)f = 0xfffe; *(ushort*)(f + 2) = 2; *(int*)(f + 4) = Recorder.SoundRate; *(int*)(f + 8) = Recorder.SoundRate * 8; *(ushort*)(f + 12) = 8;
            *(ushort*)(f + 14) = 32; *(ushort*)(f + 16) = 22; *(ushort*)(f + 18) = 32; *(uint*)(f + 20) = 3; *(Guid*)(f + 24) = Float;
            const uint convert = 0x80000000, goodQuality = 0x08000000, loopback = 0x00020000;
            ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, int, uint, long, long, void*, void*, int>)_client[3])(_client.This, 0, convert | goodQuality | (microphone ? 0 : loopback), 2_000_000, 0, f, null));
            iid = Capture;
            ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, Guid*, IntPtr*, int>)_client[14])(_client.This, &iid, &s));
            _capture = new(s);
        }
        catch (Exception ex)
        {
            Dispose();
            Log.Error(microphone ? "recording: microphone" : "recording: sound", ex);
            throw new InvalidOperationException(microphone ? L.En("The microphone can't be used: check that one is connected and allowed in the Windows privacy settings") : L.En("The sound of the computer can't be recorded: no speakers or headphones are set up"), ex);
        }
    }

    public void Start(SoundLane lane)
    {
        ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, int>)_client[10])(_client.This));
        _thread = new Thread(() => Listen(lane)) { IsBackground = true, Name = "Convertino recorder sound", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    void Listen(SoundLane lane)
    {
        try
        {
            while (!_end)
            {
                int ready;
                ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, int*, int>)_capture[5])(_capture.This, &ready));
                if (ready == 0) { Thread.Sleep(10); continue; }
                float* data;
                int n;
                uint flags;
                ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, float**, int*, uint*, void*, void*, int>)_capture[3])(_capture.This, &data, &n, &flags, null, null));
                const uint silent = 2;
                if (n > 0) lane.Add((flags & silent) != 0 ? new float[n * 2] : new ReadOnlySpan<float>(data, n * 2));
                ComPtr.Check(((delegate* unmanaged[Stdcall]<void*, int, int>)_capture[4])(_capture.This, n));
            }
        }
        // headphones pulled out: the rest of the recording is silent, the picture goes on
        catch (Exception ex) { Log.Error("recording: sound stopped", ex); }
    }

    public void Dispose()
    {
        _end = true;
        _thread?.Join();
        if (!_client.None && _thread != null) ((delegate* unmanaged[Stdcall]<void*, int>)_client[11])(_client.This);
        _capture.Dispose();
        _client.Dispose();
    }
}
