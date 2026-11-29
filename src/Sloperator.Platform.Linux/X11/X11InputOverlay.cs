using Sloperator.Core.Platform;
using SkiaSharp;
using static Sloperator.Platform.Linux.X11.Xlib;

namespace Sloperator.Platform.Linux.X11;

/// <summary>
/// The on-screen input log on Linux, as <c>WindowsInputOverlay</c> draws it on Windows: the latest
/// inputs in the bottom-right corner, a ring in the accent colour where the agent clicked, a thin
/// frame round the screen an agent is at work on and the tag under its top edge that says how to
/// stop it. Each is an X11 window, so it shows under X11 and, through XWayland, under KDE Plasma's
/// Wayland session alike.
/// </summary>
/// <remarks>
/// The windows are override-redirect (no window manager frame, focus, taskbar entry or Alt+Tab), with
/// an empty input shape, so clicks go through to what is under them, and a 32-bit visual, so the
/// compositor blends them by their own alpha. Neither X11 nor KWin can keep a window out of a
/// capture, so the screen capture hides them for the moment it takes a picture (<see cref="Hidden"/>).
/// Coordinates come in the screen capture's pixels: X11's own, or KWin's logical ones under Wayland,
/// which XWayland scales by the desktop's scale (1920×1200 X pixels for a 1536×960 workspace at 125%).
/// </remarks>
internal sealed unsafe class X11InputOverlay(Func<ScreenRect>? logicalWorkspace = null) : IInputOverlay, IDisposable
{
    private const double FadeSeconds = 1.5, MarkerSeconds = 3, MarkerFadeSeconds = 1;
    private const int MaxLines = 8, PanelWidth = 460, LineHeight = 34, MarkerSize = 200, FrameWidth = 4;
    private const string StopTag = "Pause/Break stops me";

    /// <summary>How long a hidden window takes to leave the compositor's picture before a capture.</summary>
    private const int HideSettleMs = 50;

    private readonly object _lock = new();
    private readonly List<Entry> _entries = [];
    private readonly AutoResetEvent _wake = new(false);
    private (int X, int Y, DateTime At)? _marker;
    private (object Owner, ScreenRect Screen)? _frame;
    private volatile bool _enabled, _disposed;
    private double _logSeconds = 15;
    private SKColor _markerColor = new(0xFC, 0xC2, 0x1B);
    private Thread? _thread;

    // The X side, used under _xLock: the overlay's thread draws, a capture hides.
    private readonly object _xLock = new();
    private nint _display, _root, _visual, _colormap;
    private bool _composited;
    private Win _log = null!, _markerWin = null!, _tag = null!;
    private Win[] _strips = [];
    private int _hidden;
    private ScreenRect? _frameShown;
    private bool _frameDirty;
    private double _scale = 1, _ui = 1;
    private ScreenRect _logical;
    private (int X, int Y, int Width, int Height) _workArea;
    private long _geometryAt = -1;

    private sealed record Entry(string Text, int Count, DateTime At);

    /// <summary>One overlay window: where it is, whether it shows, and its graphics context.</summary>
    private sealed class Win
    {
        public nint Id, Gc;
        public (int X, int Y, int Width, int Height) At;
        public bool Mapped;
        public byte[] Pixels = [];
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (value)
                EnsureStarted();
            else
                lock (_lock) { _entries.Clear(); _marker = null; _frame = null; }
            _wake.Set();
        }
    }

    public TimeSpan Duration
    {
        get => TimeSpan.FromSeconds(_logSeconds);
        set => _logSeconds = Math.Max(FadeSeconds, value.TotalSeconds);
    }

    public (byte R, byte G, byte B) MarkerColor
    {
        get => (_markerColor.Red, _markerColor.Green, _markerColor.Blue);
        set { _markerColor = new SKColor(value.R, value.G, value.B); lock (_xLock) _frameDirty = true; }
    }

    public void Show(string text, (int X, int Y)? point = null)
    {
        if (!_enabled)
            return;
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            if (_entries.Count > 0 && _entries[^1].Text == text && (now - _entries[^1].At).TotalSeconds < 2)
                _entries[^1] = new Entry(text, _entries[^1].Count + 1, now);
            else
                _entries.Add(new Entry(text, 1, now));
            if (_entries.Count > MaxLines)
                _entries.RemoveAt(0);
            if (point is { } p)
                _marker = (p.X, p.Y, now);
        }
        _wake.Set();
    }

    public void Frame(object owner, ScreenRect? screen)
    {
        lock (_lock)
        {
            if (screen is { } on)
            {
                if (_frame is { } same && ReferenceEquals(same.Owner, owner) && same.Screen == on)
                    return;
                _frame = (owner, on);
            }
            else if (_frame is { } shown && ReferenceEquals(shown.Owner, owner))
                _frame = null;
            else
                return;
        }
        _wake.Set();
    }

    /// <summary>
    /// Takes the overlay off the screen until the result is disposed, for a capture: the model must
    /// not see the log, the ring or the frame. Waits for the compositor to drop them first.
    /// </summary>
    public IDisposable Hidden()
    {
        lock (_xLock)
        {
            _hidden++;
            if (_display == 0)
                return new Unhide(this);
            var any = false;
            foreach (var w in All())
            {
                if (!w.Mapped)
                    continue;
                XUnmapWindow(_display, w.Id);
                w.Mapped = false;
                any = true;
            }
            if (any)
            {
                _frameShown = null;
                XSync(_display, False);
                Thread.Sleep(HideSettleMs);
            }
        }
        return new Unhide(this);
    }

    private sealed class Unhide(X11InputOverlay overlay) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0)
                return;
            lock (overlay._xLock)
                overlay._hidden--;
            overlay._wake.Set();
        }
    }

    private IEnumerable<Win> All() => _log is null ? [] : [_log, _markerWin, _tag, .. _strips];

    private void EnsureStarted()
    {
        if (_thread is not null)
            return;
        _thread = new Thread(Run) { IsBackground = true, Name = "Sloperator input overlay" };
        _thread.Start();
    }

    private void Run()
    {
        try
        {
            lock (_xLock)
                OpenWindows();
        }
        catch
        {
            return; // no X display: no overlay, the agent works on
        }
        var animating = false;
        while (!_disposed)
        {
            _wake.WaitOne(animating ? 40 : Timeout.Infinite);
            try { animating = Render(); }
            catch { animating = false; /* a drawing hiccup must never take the agent down */ }
        }
    }

    private void OpenWindows()
    {
        _display = Open();
        _root = XDefaultRootWindow(_display);
        var screen = XDefaultScreen(_display);
        var info = stackalloc byte[VisualInfoSize];
        if (XMatchVisualInfo(_display, screen, 32, TrueColor, info) == 0)
            throw new InvalidOperationException("No 32-bit visual.");
        _visual = *(nint*)info;
        _colormap = XCreateColormap(_display, _root, _visual, AllocNone);
        _composited = XGetSelectionOwner(_display, XInternAtom(_display, $"_NET_WM_CM_S{screen}", False)) != 0;
        _log = Create("Sloperator input log");
        _markerWin = Create("Sloperator click marker");
        _tag = Create("Sloperator stop tag");
        _strips = [.. Enumerable.Range(0, 4).Select(_ => Create("Sloperator frame"))];
        XSync(_display, False);
    }

    private Win Create(string name)
    {
        var attributes = stackalloc byte[SetWindowAttributesSize];
        new Span<byte>(attributes, SetWindowAttributesSize).Clear();
        *(int*)(attributes + AttrOverrideRedirect) = True;
        *(int*)(attributes + AttrSaveUnder) = True;
        *(nint*)(attributes + AttrColormap) = _colormap;
        var id = XCreateWindow(_display, _root, 0, 0, 1, 1, 0, 32, InputOutput, _visual,
            CWBackPixel | CWBorderPixel | CWOverrideRedirect | CWSaveUnder | CWColormap, attributes);
        XStoreName(_display, id, name);
        SetShape(_display, id, ShapeInput); // empty: clicks go through
        return new Win { Id = id, Gc = XCreateGC(_display, id, 0, null), At = (0, 0, 1, 1) };
    }

    /// <summary>Draws what there is to show; true while something animates.</summary>
    private bool Render()
    {
        var now = DateTime.UtcNow;
        List<(Entry Entry, double Alpha)> lines;
        (int X, int Y, double Age)? marker = null;
        ScreenRect? frame;
        lock (_lock)
        {
            frame = _enabled ? _frame?.Screen : null;
            _entries.RemoveAll(e => (now - e.At).TotalSeconds >= _logSeconds);
            lines = _enabled ? _entries.Select(e => (e, Fade((now - e.At).TotalSeconds))).ToList() : [];
            if (_enabled && _marker is { } m && (now - m.At).TotalSeconds < MarkerSeconds)
                marker = (m.X, m.Y, (now - m.At).TotalSeconds);
        }
        // Where XWayland's pixels lie against KWin's: asked of KWin now and then, not every frame.
        if (_geometryAt < 0 || Environment.TickCount64 - _geometryAt > 5000)
            UpdateGeometry();

        lock (_xLock)
        {
            if (_hidden > 0)
                return lines.Count > 0 || marker is not null;
            if (lines.Count > 0) DrawLog(lines); else Unmap(_log);
            if (marker is { } mk && _composited) DrawMarker(mk.X, mk.Y, mk.Age); else Unmap(_markerWin);
            if (frame != _frameShown || _frameDirty) DrawFrame(frame);
            XFlush(_display);
        }
        return lines.Count > 0 || marker is not null;
    }

    private void UpdateGeometry()
    {
        _geometryAt = Environment.TickCount64;
        int rootWidth, rootHeight;
        lock (_xLock)
        {
            var screen = XDefaultScreen(_display);
            rootWidth = XDisplayWidth(_display, screen);
            rootHeight = XDisplayHeight(_display, screen);
        }
        double scale = 1;
        var logical = new ScreenRect(0, 0, rootWidth, rootHeight);
        if (logicalWorkspace is not null)
        {
            try
            {
                logical = logicalWorkspace();
                if (logical.Width > 0)
                    scale = (double)rootWidth / logical.Width;
            }
            catch
            {
                // KWin didn't answer: the last it said.
                scale = _scale;
                if (_logical.Width > 0)
                    logical = _logical;
            }
        }
        // Text and shapes at the desktop's scale: XWayland's under KWin, Xft.dpi under X11.
        var ui = scale;
        lock (_xLock)
        {
            if (logicalWorkspace is null && XGetDefault(_display, "Xft", "dpi") is var dpi && dpi != 0
                && double.TryParse(System.Runtime.InteropServices.Marshal.PtrToStringUTF8(dpi), System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0)
                ui = d / 96;
            _workArea = WorkArea(rootWidth, rootHeight);
            if (Math.Abs(scale - _scale) > 0.001 || Math.Abs(ui - _ui) > 0.001 || logical != _logical)
                _frameDirty = true;
            _scale = scale;
            _ui = Math.Clamp(ui, 1, 4);
            _logical = logical;
        }
    }

    /// <summary>The primary monitor without the panels (_NET_WORKAREA), in X pixels.</summary>
    private (int X, int Y, int Width, int Height) WorkArea(int rootWidth, int rootHeight)
    {
        (int X, int Y, int Width, int Height) area = (0, 0, rootWidth, rootHeight);
        try
        {
            var monitors = XRRGetMonitors(_display, _root, True, out var count);
            if (monitors != 0)
            {
                for (var i = 0; i < count; i++)
                {
                    var (primary, x, y, w, h) = Monitor(monitors, i);
                    if (primary || i == 0)
                        area = (x, y, w, h);
                }
                XRRFreeMonitors(monitors);
            }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        var work = LongProperty(_display, _root, XInternAtom(_display, "_NET_WORKAREA", False));
        if (work.Length >= 4)
        {
            int left = Math.Max(area.X, (int)work[0]), top = Math.Max(area.Y, (int)work[1]);
            int right = Math.Min(area.X + area.Width, (int)(work[0] + work[2])), bottom = Math.Min(area.Y + area.Height, (int)(work[1] + work[3]));
            if (right - left > 100 && bottom - top > 100)
                area = (left, top, right - left, bottom - top);
        }
        return area;
    }

    private int ToX(int x) => (int)Math.Round((x - _logical.X) * _scale);
    private int ToY(int y) => (int)Math.Round((y - _logical.Y) * _scale);

    private double Fade(double age) =>
        age < _logSeconds - FadeSeconds ? 1 : Math.Clamp((_logSeconds - age) / FadeSeconds, 0, 1);

    private static readonly SKColor LineBack = new(28, 28, 32), MarkerOutline = new(20, 20, 24);

    private static SKTypeface BoldFace() =>
        SKTypeface.FromFamilyName("Noto Sans", SKFontStyle.Bold) ?? SKTypeface.FromFamilyName(null, SKFontStyle.Bold);

    private void DrawLog(List<(Entry Entry, double Alpha)> lines)
    {
        var u = _ui;
        int lineHeight = (int)Math.Round(LineHeight * u), width = (int)Math.Round(PanelWidth * u), margin = (int)Math.Round(16 * u);
        var height = lines.Count * lineHeight + (int)Math.Round(8 * u);
        var x = _workArea.X + _workArea.Width - width - margin;
        var y = _workArea.Y + _workArea.Height - height - margin;
        var boxes = new List<(int, int, int, int)>();
        Paint(_log, x, y, width, height, canvas =>
        {
            using var typeface = BoldFace();
            using var font = new SKFont(typeface, (float)(17 * u));
            using var back = new SKPaint { IsAntialias = true, Color = LineBack.WithAlpha(235) };
            using var text = new SKPaint { IsAntialias = true };
            for (var i = 0; i < lines.Count; i++)
            {
                var (entry, alpha) = lines[i];
                var label = entry.Count > 1 ? $"{entry.Text}  ×{entry.Count}" : entry.Text;
                var w = (int)Math.Min(width, font.MeasureText(label) + 24 * u);
                var top = (int)Math.Round(4 * u) + i * lineHeight;
                var h = lineHeight - (int)Math.Round(6 * u);
                canvas.DrawRect(new SKRect(width - w, top, width, top + h), back);
                boxes.Add((width - w, top, w, h));
                text.Color = SKColors.White.WithAlpha((byte)(255 * alpha));
                canvas.DrawText(label, (float)(width - w + 12 * u), (float)(top + 20 * u), SKTextAlign.Left, font, text);
            }
        });
        // Without a compositor the see-through parts would show black: the window is cut to its boxes.
        if (!_composited)
            SetShape(_display, _log.Id, ShapeBounding, [.. boxes]);
    }

    private void DrawMarker(int px, int py, double age)
    {
        var u = _ui;
        var size = (int)Math.Round(MarkerSize * u);
        var radius = (float)((10 + 78 * Math.Clamp(age / MarkerSeconds, 0, 1)) * u);
        var opacity = (byte)(255 * Math.Clamp((MarkerSeconds - age) / MarkerFadeSeconds, 0, 1));
        Paint(_markerWin, ToX(px) - size / 2, ToY(py) - size / 2, size, size, canvas =>
        {
            using var outline = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = (float)(12 * u), Color = MarkerOutline.WithAlpha(opacity) };
            using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = (float)(6 * u), Color = _markerColor.WithAlpha(opacity) };
            using var dotOutline = new SKPaint { IsAntialias = true, Color = MarkerOutline.WithAlpha(opacity) };
            using var dot = new SKPaint { IsAntialias = true, Color = _markerColor.WithAlpha(opacity) };
            var c = size / 2f;
            canvas.DrawCircle(c, c, radius, outline);
            canvas.DrawCircle(c, c, radius, ring);
            canvas.DrawCircle(c, c, (float)(10 * u), dotOutline);
            canvas.DrawCircle(c, c, (float)(6 * u), dot);
        });
    }

    /// <summary>The frame round <paramref name="screen"/> in four strips, and its tag; none for null.</summary>
    private void DrawFrame(ScreenRect? screen)
    {
        _frameShown = screen;
        _frameDirty = false;
        if (screen is not { } s)
        {
            foreach (var w in _strips)
                Unmap(w);
            Unmap(_tag);
            return;
        }
        int x = ToX(s.X), y = ToY(s.Y), right = ToX(s.X + s.Width), bottom = ToY(s.Y + s.Height);
        int width = right - x, height = bottom - y;
        var f = Math.Max(FrameWidth, (int)Math.Round(FrameWidth * _ui));
        (int X, int Y, int Width, int Height)[] strips =
        [
            (x, y, width, f),
            (x, bottom - f, width, f),
            (x, y + f, f, height - 2 * f),
            (right - f, y + f, f, height - 2 * f),
        ];
        for (var i = 0; i < strips.Length; i++)
        {
            var (sx, sy, sw, sh) = strips[i];
            Paint(_strips[i], sx, sy, sw, sh, canvas => canvas.Clear(_markerColor));
        }

        var u = _ui;
        using var typeface = BoldFace();
        using var font = new SKFont(typeface, (float)(15 * u));
        var tagWidth = (int)Math.Ceiling(font.MeasureText(StopTag) + 32 * u);
        var tagHeight = (int)Math.Round(30 * u);
        Paint(_tag, x + (width - tagWidth) / 2, y, tagWidth, tagHeight, canvas =>
        {
            using var back = new SKPaint { IsAntialias = true, Color = _markerColor };
            using var text = new SKPaint { IsAntialias = true, Color = MarkerOutline };
            var r = (float)(8 * u);
            canvas.DrawRoundRect(new SKRect(0, -r, tagWidth, tagHeight), r, r, back);
            canvas.DrawText(StopTag, tagWidth / 2f, (tagHeight + font.Metrics.CapHeight) / 2, SKTextAlign.Center, font, text);
        });
    }

    private void Unmap(Win w)
    {
        if (!w.Mapped)
            return;
        XUnmapWindow(_display, w.Id);
        w.Mapped = false;
    }

    /// <summary>Places the window (only when it moves or shows), draws into it and puts the pixels up.</summary>
    private void Paint(Win w, int x, int y, int width, int height, Action<SKCanvas> draw)
    {
        if (width <= 0 || height <= 0)
            return;
        if (w.At != (x, y, width, height))
        {
            XMoveResizeWindow(_display, w.Id, x, y, (uint)width, (uint)height);
            w.At = (x, y, width, height);
        }
        if (w.Pixels.Length != width * height * 4)
            w.Pixels = new byte[width * height * 4];
        fixed (byte* bits = w.Pixels)
        {
            using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), (nint)bits, width * 4);
            surface.Canvas.Clear(SKColors.Transparent);
            draw(surface.Canvas);
            surface.Canvas.Flush();
        }
        if (!w.Mapped)
        {
            XMapRaised(_display, w.Id);
            w.Mapped = true;
        }
        PutPixels(_display, w.Id, w.Gc, _visual, w.Pixels, width, height);
    }

    public void Dispose()
    {
        _disposed = true;
        _wake.Set();
    }
}
