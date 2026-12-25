using Avalonia.Controls;
using Convertino.Native;
using Convertino.Overlay;
using Convertino.Services;
using Convertino.Ui;

namespace Convertino;

/// <summary>What recording the screen needs on Linux: ffmpeg for the video; on X11 nothing more, on Wayland the desktop's own way.</summary>
static class LinuxRecording
{
    public static void Set(X11Input? input, TopLevel host, Action<Window>? unmanaged)
    {
        if (!Media.Available) { RecordHost.Missing = L.En("Recording the screen needs ffmpeg"); return; }
        if (RegionCapture.Wayland || input == null) { RecordHost.Missing = L.En("Recording the screen isn't possible in this session"); return; }
        RecordHost.Current = new RecordHost
        {
            Pick = async () => await RegionCapture.PickArea(input, host, unmanaged) is { } r ? new Spot(r.X, r.Y, r.Width, r.Height) : null,
            Open = (area, o) => Recorder.Open(area.W, area.H, o, () => new X11Screen(area, o.Pointer), mic => new PulseSound(mic)),
            CanSound = PulseSound.Available, CanMic = PulseSound.Available,
            Prepare = unmanaged,
            TakeKeyboard = w => { if (w.TryGetPlatformHandle()?.Handle is { } h && h != IntPtr.Zero) X11.Focus(input.Display, h); },
        };
    }
}
