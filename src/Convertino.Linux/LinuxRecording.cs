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
        if (RegionCapture.Wayland || input == null)
        {
            RecordHost.Missing = L.En("Looking for a way to record the screen…");
            _ = Wayland(input);
            return;
        }
        RecordHost.Current = new RecordHost
        {
            Pick = async () => await RegionCapture.PickArea(input, host, unmanaged) is { } r ? new Spot(r.X, r.Y, r.Width, r.Height) : null,
            Open = (area, o) => Recorder.Open(area.W, area.H, o, () => new X11Screen(area, o.Pointer), mic => new PulseSound(mic)),
            CanSound = PulseSound.Available, CanMic = PulseSound.Available,
            Prepare = unmanaged,
            TakeKeyboard = w => { if (w.TryGetPlatformHandle()?.Handle is { } h && h != IntPtr.Zero) X11.Focus(input.Display, h); },
        };
    }

    /// <summary>The portal may have to start first, so it is asked in the background; then the shortcut and the menu item appear.</summary>
    static async Task Wayland(X11Input? input)
    {
        if (await ScreenCast.Problem() is { } why) { RecordHost.Missing = why; Log.Info("recording: " + why); return; }
        RecordHost.Current = new RecordHost
        {
            Pick = () => Task.FromResult<Spot?>(default(Spot)),
            Open = (_, o) =>
            {
                var cast = ScreenCast.Open(o.Pointer);
                try { return Recorder.Open(cast.Width, cast.Height, o, () => cast, mic => new PulseSound(mic)); }
                catch { cast.Dispose(); throw; }
            },
            CanSound = PulseSound.Available, CanMic = PulseSound.Available,
            // an ordinary window here: the desktop gives the keyboard to no other kind
            TakeKeyboard = w => { if (input != null && w.TryGetPlatformHandle()?.Handle is { } h && h != IntPtr.Zero) X11.Focus(input.Display, h); },
        };
        Hotkey.Changed();
    }
}
