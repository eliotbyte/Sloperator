using System.Runtime.InteropServices;
using System.Text;

namespace Sloperator.Platform.Linux.X11;

/// <summary>Xlib, XTest, XRandR and XFixes: what the X11 backend calls, for 64-bit Linux.</summary>
internal static unsafe partial class Xlib
{
    private const string X11 = "libX11.so.6", Xtst = "libXtst.so.6", Xrandr = "libXrandr.so.2", Xfixes = "libXfixes.so.3";

    public const int ZPixmap = 2;
    public const ulong AllPlanes = ~0UL;
    public const int False = 0, True = 1;
    public const int KeyPress = 2, KeyRelease = 3, ClientMessage = 33;
    public const long KeyPressMask = 1L << 0;
    public const int GrabModeAsync = 1;
    public const uint ShiftMask = 1, LockMask = 2, Mod2Mask = 16; // Mod2 is Num Lock on every common layout
    public const long SubstructureRedirectMask = 1L << 20, SubstructureNotifyMask = 1L << 19;
    public const uint XkbUseCoreKbd = 0x0100;
    public const ulong AnyPropertyType = 0;
    public const int XA_CARDINAL = 6, XA_WINDOW = 33, XA_ATOM = 4;

    /// <summary>The size of an XEvent: a union of 24 longs.</summary>
    public const int XEventSize = 24 * 8;

    [LibraryImport(X11)] public static partial int XInitThreads();
    [LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)] public static partial nint XOpenDisplay(string? name);
    [LibraryImport(X11)] public static partial int XCloseDisplay(nint display);
    [LibraryImport(X11)] public static partial nint XDefaultRootWindow(nint display);
    [LibraryImport(X11)] public static partial int XDefaultScreen(nint display);
    [LibraryImport(X11)] public static partial int XDisplayWidth(nint display, int screen);
    [LibraryImport(X11)] public static partial int XDisplayHeight(nint display, int screen);
    [LibraryImport(X11)] public static partial int XFlush(nint display);
    [LibraryImport(X11)] public static partial int XSync(nint display, int discard);
    [LibraryImport(X11)] public static partial int XFree(nint data);
    [LibraryImport(X11)] public static partial int XPending(nint display);
    [LibraryImport(X11)] public static partial int XNextEvent(nint display, void* ev);
    [LibraryImport(X11)] public static partial int XConnectionNumber(nint display);
    [LibraryImport(X11)] public static partial nint XSetErrorHandler(delegate* unmanaged<nint, nint, int> handler);

    [LibraryImport(X11)]
    public static partial nint XGetImage(nint display, nint drawable, int x, int y, uint width, uint height, ulong planeMask, int format);

    [LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint XInternAtom(nint display, string name, int onlyIfExists);

    [LibraryImport(X11)]
    public static partial int XGetWindowProperty(nint display, nint window, nint property, nint offset, nint length, int delete, nint type,
        out nint actualType, out int actualFormat, out nint items, out nint bytesAfter, out nint data);

    [LibraryImport(X11)]
    public static partial int XGetGeometry(nint display, nint drawable, out nint root, out int x, out int y, out uint width, out uint height, out uint border, out uint depth);

    [LibraryImport(X11)]
    public static partial int XTranslateCoordinates(nint display, nint from, nint to, int x, int y, out int toX, out int toY, out nint child);

    [LibraryImport(X11)]
    public static partial int XQueryPointer(nint display, nint window, out nint root, out nint child, out int rootX, out int rootY, out int winX, out int winY, out uint mask);

    [LibraryImport(X11)] public static partial int XRaiseWindow(nint display, nint window);
    [LibraryImport(X11)] public static partial int XLowerWindow(nint display, nint window);
    [LibraryImport(X11)] public static partial int XSendEvent(nint display, nint window, int propagate, long mask, void* ev);
    [LibraryImport(X11)] public static partial int XSelectInput(nint display, nint window, long mask);

    [LibraryImport(X11)] public static partial byte XKeysymToKeycode(nint display, nint keysym);
    [LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)] public static partial nint XStringToKeysym(string name);
    [LibraryImport(X11)] public static partial int XDisplayKeycodes(nint display, out int min, out int max);
    [LibraryImport(X11)] public static partial nint XGetKeyboardMapping(nint display, byte first, int count, out int keysymsPerKeycode);
    [LibraryImport(X11)] public static partial int XChangeKeyboardMapping(nint display, int first, int keysymsPerKeycode, nint* keysyms, int count);
    [LibraryImport(X11)] public static partial nint XkbKeycodeToKeysym(nint display, byte keycode, int group, int level);
    [LibraryImport(X11)] public static partial int XkbGetState(nint display, uint device, void* state);

    [LibraryImport(X11)] public static partial int XGrabKey(nint display, int keycode, uint modifiers, nint window, int ownerEvents, int pointerMode, int keyboardMode);
    [LibraryImport(X11)] public static partial int XUngrabKey(nint display, int keycode, uint modifiers, nint window);

    [LibraryImport(Xtst)] public static partial int XTestFakeMotionEvent(nint display, int screen, int x, int y, ulong delay);
    [LibraryImport(Xtst)] public static partial int XTestFakeButtonEvent(nint display, uint button, int isPress, ulong delay);
    [LibraryImport(Xtst)] public static partial int XTestFakeKeyEvent(nint display, uint keycode, int isPress, ulong delay);

    [LibraryImport(Xrandr)] public static partial nint XRRGetMonitors(nint display, nint window, int getActive, out int count);
    [LibraryImport(Xrandr)] public static partial void XRRFreeMonitors(nint monitors);

    [LibraryImport(Xfixes)] public static partial nint XFixesGetCursorImage(nint display);

    // ---- structures, by offset (64-bit) -----------------------------------------------------------

    /// <summary>XImage's fields Sloperator reads.</summary>
    public static (int Width, int Height, nint Data, int BytesPerLine, int BitsPerPixel) ImageInfo(nint image) =>
        (*(int*)image, *(int*)(image + 4), *(nint*)(image + 16), *(int*)(image + 44), *(int*)(image + 48));

    /// <summary>XDestroyImage is a macro: the image's own destroy_image function (f.destroy_image, after create_image).</summary>
    public static void DestroyImage(nint image)
    {
        var destroy = (delegate* unmanaged<nint, int>)*(nint*)(image + 96);
        destroy(image);
    }

    /// <summary>XRRMonitorInfo: name, primary, automatic, noutput, x, y, width, height, mwidth, mheight, outputs.</summary>
    public const int MonitorInfoSize = 56;

    public static (bool Primary, int X, int Y, int Width, int Height) Monitor(nint monitors, int i)
    {
        var m = monitors + i * MonitorInfoSize;
        return (*(int*)(m + 8) != 0, *(int*)(m + 20), *(int*)(m + 24), *(int*)(m + 28), *(int*)(m + 32));
    }

    // ---- properties ---------------------------------------------------------------------------------

    /// <summary>A window property of 32-bit items (CARDINAL, WINDOW, ATOM: longs in Xlib's buffer); empty when it has none.</summary>
    public static nint[] LongProperty(nint display, nint window, nint property)
    {
        if (XGetWindowProperty(display, window, property, 0, 4096, False, (nint)AnyPropertyType, out _, out var format, out var count, out _, out var data) != 0 || data == 0)
            return [];
        try
        {
            if (format != 32)
                return [];
            var items = new nint[count];
            for (var i = 0; i < count; i++)
                items[i] = ((nint*)data)[i];
            return items;
        }
        finally
        {
            XFree(data);
        }
    }

    /// <summary>A text property (UTF8_STRING or STRING); null when the window has none.</summary>
    public static string? TextProperty(nint display, nint window, nint property)
    {
        if (XGetWindowProperty(display, window, property, 0, 4096, False, (nint)AnyPropertyType, out _, out var format, out var count, out _, out var data) != 0 || data == 0)
            return null;
        try
        {
            return format == 8 && count > 0 ? Encoding.UTF8.GetString((byte*)data, (int)count) : null;
        }
        finally
        {
            XFree(data);
        }
    }

    /// <summary>
    /// Sends a client message to the root window, as EWMH asks pagers and tools to ask the window
    /// manager for things (activate, restack): <paramref name="data"/> are its five longs.
    /// </summary>
    public static void RootMessage(nint display, nint window, nint type, params long[] data)
    {
        var ev = stackalloc byte[XEventSize];
        new Span<byte>(ev, XEventSize).Clear();
        *(int*)ev = ClientMessage;
        *(int*)(ev + 16) = True; // send_event
        *(nint*)(ev + 24) = display;
        *(nint*)(ev + 32) = window;
        *(nint*)(ev + 40) = type;
        *(int*)(ev + 48) = 32;
        for (var i = 0; i < Math.Min(5, data.Length); i++)
            *(long*)(ev + 56 + i * 8) = data[i];
        XSendEvent(display, XDefaultRootWindow(display), False, SubstructureRedirectMask | SubstructureNotifyMask, ev);
    }

    /// <summary>
    /// An X error on one of Sloperator's own connections doesn't end the process (Xlib's default handler
    /// exits): a window gone between two calls is common. The handler is the process's, so an error on
    /// another connection (Avalonia's) goes to the handler that was there before.
    /// </summary>
    [UnmanagedCallersOnly]
    private static int OnError(nint display, nint error)
    {
        if (Own.ContainsKey(display) || _previous == 0)
            return 0;
        return ((delegate* unmanaged<nint, nint, int>)_previous)(display, error);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, bool> Own = new();
    private static nint _previous;
    private static int _initialized;

    /// <summary>Opens a connection of its own (one per thread that uses it), threads and errors set up once.</summary>
    public static nint Open()
    {
        if (Interlocked.Exchange(ref _initialized, 1) == 0)
        {
            XInitThreads();
            _previous = XSetErrorHandler(&OnError);
        }
        var display = XOpenDisplay(null);
        if (display == 0)
            throw new InvalidOperationException($"Can't open the X display \"{Environment.GetEnvironmentVariable("DISPLAY")}\".");
        Own[display] = true;
        return display;
    }
}
