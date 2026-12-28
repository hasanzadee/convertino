using System.Runtime.InteropServices;
using Avalonia.Controls;
using Convertino.Native;
using Convertino.Services;
using Convertino.Ui;

namespace Convertino;

/// <summary>Recording an area on macOS with the system's own screencapture, as area captures are taken; <see cref="CommandRecording"/> does the rest.</summary>
static class MacRecording
{
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")] [return: MarshalAs(UnmanagedType.I1)] static extern bool CGPreflightScreenCaptureAccess();
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")] [return: MarshalAs(UnmanagedType.I1)] static extern bool CGRequestScreenCaptureAccess();

    static Action? _cancelPick;

    public static void Set(TopLevel host)
    {
        RecordHost.Current = new RecordHost
        {
            Pick = () =>
            {
                Allowed();
                return AreaPicker.Pick(host, w => MacWindow.Float(w, MacWindow.PopUpMenuLevel), cancel => _cancelPick = cancel);
            },
            Open = (area, o) => new CommandRecording("/usr/sbin/screencapture", part => Arguments(area, o, part), o),
            CanMic = true, // screencapture has no way to take what the computer plays
            MicAllowed = MicAllowed,
            Prepare = w => w.Opened += (_, _) => { MacWindow.Float(w, MacWindow.StatusLevel); Hide(w); },
        };
    }

    /// <summary>-V is its own limit, should the loop that watches it be killed as well.</summary>
    static IEnumerable<string> Arguments(Spot area, RecordOptions o, string part)
    {
        var most = (o.Gif ? Recorder.MostGif : Recorder.MostVideo).TotalSeconds + 5;
        return ["-v", FormattableString.Invariant($"-V{most:0}"), "-x", "-R", FormattableString.Invariant($"{area.X},{area.Y},{area.W},{area.H}"), .. o.Pointer ? ["-C"] : Array.Empty<string>(), .. o.Mic ? ["-g"] : Array.Empty<string>(), part];
    }

    public static void CancelPick() => _cancelPick?.Invoke();

    /// <summary>What the system answers for the microphone, without asking the user: 0 not asked yet, 1 forbidden by whoever runs the Mac, 2 refused, 3 allowed.</summary>
    internal static bool? MicAllowed()
    {
        try
        {
            NativeLibrary.Load("/System/Library/Frameworks/AVFoundation.framework/AVFoundation");
            return (int)ObjC.Send(ObjC.Class("AVCaptureDevice"), "authorizationStatusForMediaType:", ObjC.NSString("soun")) switch { 3 => true, 1 or 2 => false, _ => null };
        }
        catch (Exception ex) { Log.Error("recording: microphone", ex); return null; }
    }

    /// <summary>Left out of recordings by the versions of macOS that still listen to it; the bar stays beside the area anyway.</summary>
    static void Hide(Window w)
    {
        try { if (MacWindow.NSWindow(w) is { } ns && ns != IntPtr.Zero) ObjC.Send(ns, "setSharingType:", (nint)0); }
        catch (Exception ex) { Log.Error("recording: bar", ex); }
    }

    /// <summary>Without the permission macOS records an empty desktop; its own question comes once, later only the settings help.</summary>
    static void Allowed()
    {
        try { if (CGPreflightScreenCaptureAccess() || CGRequestScreenCaptureAccess()) return; }
        catch (EntryPointNotFoundException) { return; }
        throw new InvalidOperationException(L.En("Allow Convertino in System Settings → Privacy & Security → Screen Recording, then open Convertino again"));
    }
}
