using System.Runtime.InteropServices;

namespace Convertino.Native;

/// <summary>A COM object called by the position of its methods: Direct3D, Media Foundation and the sound devices need a handful of calls each, not a library.</summary>
unsafe struct ComPtr(IntPtr p) : IDisposable
{
    public IntPtr P = p;
    public readonly bool None => P == IntPtr.Zero;
    public readonly void* This => (void*)P;
    /// <summary>The method at this place in the table, IUnknown's three included.</summary>
    public readonly void* this[int slot] => (*(void***)P)[slot];

    public static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

    public readonly ComPtr As(Guid iid)
    {
        Check(Marshal.QueryInterface(P, in iid, out var o));
        return new(o);
    }

    public void Dispose()
    {
        if (P == IntPtr.Zero) return;
        Marshal.Release(P);
        P = IntPtr.Zero;
    }
}
