using System.Runtime.InteropServices;

namespace Sloperator.Platform.Linux.X11;

/// <summary>What the input overlay (<see cref="X11InputOverlay"/>) calls: ARGB windows, input shapes and images.</summary>
internal static unsafe partial class Xlib
{
    private const string X11Lib = "libX11.so.6", XfixesLib = "libXfixes.so.3";

    public const int TrueColor = 4, InputOutput = 1, AllocNone = 0;
    public const int ShapeBounding = 0, ShapeInput = 2;
    public const ulong CWBackPixel = 1 << 1, CWBorderPixel = 1 << 3, CWOverrideRedirect = 1 << 9, CWSaveUnder = 1 << 10, CWColormap = 1 << 13;

    /// <summary>The size of XSetWindowAttributes (64-bit), and the offsets of the fields set.</summary>
    public const int SetWindowAttributesSize = 112;
    public const int AttrBackgroundPixel = 8, AttrBorderPixel = 24, AttrSaveUnder = 64, AttrOverrideRedirect = 88, AttrColormap = 96;

    /// <summary>The size of XVisualInfo (64-bit); its visual is the first field.</summary>
    public const int VisualInfoSize = 64;

    [LibraryImport(X11Lib)] public static partial int XMatchVisualInfo(nint display, int screen, int depth, int @class, void* info);
    [LibraryImport(X11Lib)] public static partial nint XCreateColormap(nint display, nint window, nint visual, int alloc);
    [LibraryImport(X11Lib)] public static partial nint XCreateWindow(nint display, nint parent, int x, int y, uint width, uint height, uint border, int depth, uint @class, nint visual, ulong valueMask, void* attributes);
    [LibraryImport(X11Lib)] public static partial int XMapRaised(nint display, nint window);
    [LibraryImport(X11Lib)] public static partial int XUnmapWindow(nint display, nint window);
    [LibraryImport(X11Lib)] public static partial int XMoveResizeWindow(nint display, nint window, int x, int y, uint width, uint height);
    [LibraryImport(X11Lib)] public static partial nint XCreateGC(nint display, nint drawable, ulong valueMask, void* values);
    [LibraryImport(X11Lib)] public static partial nint XCreateImage(nint display, nint visual, uint depth, int format, int offset, void* data, uint width, uint height, int bitmapPad, int bytesPerLine);
    [LibraryImport(X11Lib)] public static partial int XPutImage(nint display, nint drawable, nint gc, nint image, int srcX, int srcY, int destX, int destY, uint width, uint height);
    [LibraryImport(X11Lib)] public static partial nint XGetSelectionOwner(nint display, nint selection);
    [LibraryImport(X11Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial nint XGetDefault(nint display, string program, string option);
    [LibraryImport(X11Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial int XStoreName(nint display, nint window, string name);

    [LibraryImport(XfixesLib)] public static partial nint XFixesCreateRegion(nint display, short* rectangles, int count);
    [LibraryImport(XfixesLib)] public static partial void XFixesDestroyRegion(nint display, nint region);
    [LibraryImport(XfixesLib)] public static partial void XFixesSetWindowShapeRegion(nint display, nint window, int kind, int x, int y, nint region);

    /// <summary>Sets a window's input or bounding shape to these rectangles (x, y, width, height); none for an empty one.</summary>
    public static void SetShape(nint display, nint window, int kind, params (int X, int Y, int Width, int Height)[] rects)
    {
        // XRectangle: short x, y; unsigned short width, height.
        var buffer = stackalloc short[Math.Max(1, rects.Length) * 4];
        for (var i = 0; i < rects.Length; i++)
        {
            buffer[i * 4] = (short)rects[i].X;
            buffer[i * 4 + 1] = (short)rects[i].Y;
            buffer[i * 4 + 2] = (short)(ushort)rects[i].Width;
            buffer[i * 4 + 3] = (short)(ushort)rects[i].Height;
        }
        var region = XFixesCreateRegion(display, buffer, rects.Length);
        XFixesSetWindowShapeRegion(display, window, kind, 0, 0, region);
        XFixesDestroyRegion(display, region);
    }

    /// <summary>
    /// Puts 32-bit premultiplied BGRA pixels into a window of depth 32. The XImage only borrows the
    /// pixels: its data pointer is cleared before XDestroyImage, which would free it.
    /// </summary>
    public static void PutPixels(nint display, nint window, nint gc, nint visual, byte[] pixels, int width, int height)
    {
        fixed (byte* data = pixels)
        {
            var image = XCreateImage(display, visual, 32, ZPixmap, 0, data, (uint)width, (uint)height, 32, width * 4);
            if (image == 0)
                return;
            XPutImage(display, window, gc, image, 0, 0, 0, 0, (uint)width, (uint)height);
            *(nint*)(image + 16) = 0;
            DestroyImage(image);
        }
    }
}
