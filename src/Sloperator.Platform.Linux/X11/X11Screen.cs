using Sloperator.Core.Platform;
using static Sloperator.Platform.Linux.X11.Xlib;

namespace Sloperator.Platform.Linux.X11;

/// <summary>
/// The X11 desktop: monitors from XRandR, pictures from the root window (XGetImage), the cursor
/// from XFixes, and the windows the window manager lists (EWMH's _NET_CLIENT_LIST_STACKING).
/// Coordinates are the root window's pixels, which on X11 are the screen's physical ones.
/// </summary>
/// <remarks>
/// Unlike on Windows, Sloperator's own windows aren't left out of a capture: X11 has no way to keep
/// a window out of another program's picture of the screen.
/// </remarks>
internal sealed unsafe class X11Screen : IScreenCapture, IDisposable
{
    private readonly object _gate = new();
    private readonly nint _display = Open();
    private readonly nint _root;
    private readonly Atoms _atoms;

    public X11Screen()
    {
        _root = XDefaultRootWindow(_display);
        _atoms = new Atoms(_display);
    }

    public IReadOnlyList<ScreenRect> GetScreens()
    {
        lock (_gate)
        {
            var list = new List<(ScreenRect Rect, bool Primary)>();
            try
            {
                var monitors = XRRGetMonitors(_display, _root, True, out var count);
                if (monitors != 0)
                {
                    for (var i = 0; i < count; i++)
                    {
                        var (primary, x, y, w, h) = Monitor(monitors, i);
                        if (w > 0 && h > 0)
                            list.Add((new ScreenRect(x, y, w, h), primary));
                    }
                    XRRFreeMonitors(monitors);
                }
            }
            // No XRandR (an old or a nested X server): the one screen X11 reports.
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }

            if (list.Count == 0)
            {
                var screen = XDefaultScreen(_display);
                return [new ScreenRect(0, 0, XDisplayWidth(_display, screen), XDisplayHeight(_display, screen))];
            }
            // The primary first, then left to right and top to bottom: the same numbering every call.
            return list.OrderByDescending(m => m.Primary).ThenBy(m => m.Rect.X).ThenBy(m => m.Rect.Y).Select(m => m.Rect).ToList();
        }
    }

    public RawImage Capture(ScreenRect region, bool includeCursor)
    {
        lock (_gate)
        {
            var image = XGetImage(_display, _root, region.X, region.Y, (uint)region.Width, (uint)region.Height, AllPlanes, ZPixmap);
            if (image == 0)
                throw new InvalidOperationException($"X11 gave no picture of {region.Width}x{region.Height} at {region.X},{region.Y}.");
            var bgra = new byte[region.Width * region.Height * 4];
            try
            {
                var (width, height, data, stride, bits) = ImageInfo(image);
                if (bits != 32)
                    throw new NotSupportedException($"The X display has {bits} bits a pixel; Sloperator reads 24-bit colour (32 bits a pixel) only.");
                fixed (byte* dst = bgra)
                {
                    for (var y = 0; y < Math.Min(height, region.Height); y++)
                    {
                        var row = (uint*)(data + y * stride);
                        var outRow = (uint*)(dst + y * region.Width * 4);
                        for (var x = 0; x < Math.Min(width, region.Width); x++)
                            outRow[x] = row[x] | 0xFF000000; // BGRX in memory: opaque BGRA
                    }
                }
            }
            finally
            {
                DestroyImage(image);
            }
            if (includeCursor)
                DrawCursor(bgra, region);
            return new RawImage(region.Width, region.Height, bgra);
        }
    }

    /// <summary>The pointer as XFixes has it (ARGB, premultiplied), blended into the picture.</summary>
    private void DrawCursor(byte[] bgra, ScreenRect region)
    {
        nint cursor;
        try { cursor = XFixesGetCursorImage(_display); }
        catch (DllNotFoundException) { return; }
        if (cursor == 0)
            return;
        try
        {
            int cx = *(short*)cursor, cy = *(short*)(cursor + 2);
            int w = *(ushort*)(cursor + 4), h = *(ushort*)(cursor + 6), hotX = *(ushort*)(cursor + 8), hotY = *(ushort*)(cursor + 10);
            var pixels = *(nint*)(cursor + 24); // unsigned long per pixel, ARGB in its low 32 bits
            for (var y = 0; y < h; y++)
            {
                var sy = cy - hotY + y - region.Y;
                if (sy < 0 || sy >= region.Height) continue;
                for (var x = 0; x < w; x++)
                {
                    var sx = cx - hotX + x - region.X;
                    if (sx < 0 || sx >= region.Width) continue;
                    var argb = (uint)((ulong*)pixels)[y * w + x];
                    var a = argb >> 24;
                    if (a == 0) continue;
                    var i = (sy * region.Width + sx) * 4;
                    for (var c = 0; c < 3; c++)
                    {
                        var src = (argb >> (8 * c)) & 0xFF; // premultiplied B, G, R
                        bgra[i + c] = (byte)Math.Min(255, src + bgra[i + c] * (255 - a) / 255);
                    }
                }
            }
        }
        finally
        {
            XFree(cursor);
        }
    }

    public IReadOnlyList<ScreenWindow> GetWindows()
    {
        lock (_gate)
            return ListWindows(own: false);
    }

    /// <summary>
    /// The managed windows, the frontmost first: normal ones and dialogs, not minimized, on the current
    /// desktop, with a title; other programs' (<paramref name="own"/> false) or Sloperator's own.
    /// </summary>
    internal List<ScreenWindow> ListWindows(bool own)
    {
        var windows = new List<ScreenWindow>();
        var desktop = LongProperty(_display, _root, _atoms.CurrentDesktop) is [var d, ..] ? d : -1;
        var stacking = LongProperty(_display, _root, _atoms.ClientListStacking);
        var pid = Environment.ProcessId;
        for (var i = stacking.Length - 1; i >= 0; i--)
        {
            var w = stacking[i];
            var types = LongProperty(_display, w, _atoms.WindowType);
            if (types.Any(t => t == _atoms.TypeDesktop || t == _atoms.TypeDock))
                continue;
            if (LongProperty(_display, w, _atoms.State).Contains(_atoms.StateHidden))
                continue;
            if (desktop >= 0 && LongProperty(_display, w, _atoms.Desktop) is [var on, ..] && on != desktop && (uint)on != 0xFFFFFFFF)
                continue;
            var windowPid = LongProperty(_display, w, _atoms.Pid) is [var p, ..] ? (int)p : 0;
            if ((windowPid == pid) != own)
                continue;
            var title = TextProperty(_display, w, _atoms.Name) ?? TextProperty(_display, w, _atoms.LegacyName);
            if (string.IsNullOrEmpty(title) && !own)
                continue;
            if (Bounds(w) is not { } bounds)
                continue;
            windows.Add(new ScreenWindow(title ?? "", bounds, w, windowPid > 0 ? ProgramOf(windowPid) : null));
        }
        return windows;
    }

    /// <summary>Where a client window shows on screen, its window manager's frame (title bar and borders) included.</summary>
    internal ScreenRect? Bounds(nint window)
    {
        if (XGetGeometry(_display, window, out _, out _, out _, out var width, out var height, out _, out _) == 0)
            return null;
        if (XTranslateCoordinates(_display, window, _root, 0, 0, out var x, out var y, out _) == 0)
            return null;
        if (LongProperty(_display, window, _atoms.FrameExtents) is [var left, var right, var top, var bottom])
            return new ScreenRect(x - (int)left, y - (int)top, (int)width + (int)(left + right), (int)height + (int)(top + bottom));
        return width > 0 && height > 0 ? new ScreenRect(x, y, (int)width, (int)height) : null;
    }

    /// <summary>The program of process <paramref name="pid"/>: its executable's name, as /proc has it.</summary>
    internal static string? ProgramOf(int pid)
    {
        try { return File.ReadAllText($"/proc/{pid}/comm").Trim(); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>Asks the window manager to put the window over the others, without activating it (EWMH _NET_RESTACK_WINDOW, from a pager).</summary>
    public void BringToFront(ScreenWindow window)
    {
        if (window.Handle == 0)
            return;
        lock (_gate)
            Restack(window.Handle, above: true);
        Thread.Sleep(100); // a frame or two for the screen to show it where it was covered
    }

    internal void Restack(nint window, bool above)
    {
        const long Above = 0, Below = 1, SourcePager = 2;
        RootMessage(_display, window, _atoms.RestackWindow, SourcePager, 0, above ? Above : Below);
        if (above) XRaiseWindow(_display, window); else XLowerWindow(_display, window);
        XFlush(_display);
    }

    /// <summary>Makes a window the active one (EWMH _NET_ACTIVE_WINDOW, from a pager, which the window manager doesn't refuse as it may an app).</summary>
    internal void Activate(nint window)
    {
        lock (_gate)
        {
            RootMessage(_display, window, _atoms.ActiveWindow, 2, 0, 0);
            XFlush(_display);
        }
    }

    /// <summary>The window the window manager has as the active one; 0 for none.</summary>
    internal nint ActiveWindow()
    {
        lock (_gate)
            return LongProperty(_display, _root, _atoms.ActiveWindow) is [var w, ..] ? w : 0;
    }

    /// <summary>Whether a window is one of Sloperator's own (its _NET_WM_PID).</summary>
    internal bool IsOwn(nint window)
    {
        lock (_gate)
            return LongProperty(_display, window, _atoms.Pid) is [var p, ..] && (int)p == Environment.ProcessId;
    }

    /// <summary>Sloperator's own windows on screen, top to bottom.</summary>
    internal List<ScreenWindow> OwnWindows()
    {
        lock (_gate)
            return ListWindows(own: true);
    }

    /// <summary>Where the pointer is, in root window pixels.</summary>
    internal (int X, int Y) Pointer()
    {
        lock (_gate)
            return XQueryPointer(_display, _root, out _, out _, out var x, out var y, out _, out _, out _) != 0 ? (x, y) : (0, 0);
    }

    public void Dispose() => XCloseDisplay(_display);

    /// <summary>The EWMH atoms, interned once.</summary>
    private sealed class Atoms(nint display)
    {
        public readonly nint ClientListStacking = XInternAtom(display, "_NET_CLIENT_LIST_STACKING", False);
        public readonly nint ActiveWindow = XInternAtom(display, "_NET_ACTIVE_WINDOW", False);
        public readonly nint RestackWindow = XInternAtom(display, "_NET_RESTACK_WINDOW", False);
        public readonly nint CurrentDesktop = XInternAtom(display, "_NET_CURRENT_DESKTOP", False);
        public readonly nint Desktop = XInternAtom(display, "_NET_WM_DESKTOP", False);
        public readonly nint Name = XInternAtom(display, "_NET_WM_NAME", False);
        public readonly nint LegacyName = XInternAtom(display, "WM_NAME", False);
        public readonly nint Pid = XInternAtom(display, "_NET_WM_PID", False);
        public readonly nint State = XInternAtom(display, "_NET_WM_STATE", False);
        public readonly nint StateHidden = XInternAtom(display, "_NET_WM_STATE_HIDDEN", False);
        public readonly nint WindowType = XInternAtom(display, "_NET_WM_WINDOW_TYPE", False);
        public readonly nint TypeDesktop = XInternAtom(display, "_NET_WM_WINDOW_TYPE_DESKTOP", False);
        public readonly nint TypeDock = XInternAtom(display, "_NET_WM_WINDOW_TYPE_DOCK", False);
        public readonly nint FrameExtents = XInternAtom(display, "_NET_FRAME_EXTENTS", False);
    }
}
