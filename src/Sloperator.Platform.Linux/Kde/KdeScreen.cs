using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;
using SkiaSharp;
using Sloperator.Core.Platform;
using Tmds.DBus.Protocol;

namespace Sloperator.Platform.Linux.Kde;

/// <summary>
/// The desktop of KDE Plasma under Wayland, from KWin: its screens, windows and pointer through
/// scripts (<see cref="KWinScripts"/>), its pictures through KWin's screenshot interface
/// (org.kde.KWin.ScreenShot2), or Spectacle, KDE's screenshot tool, where KWin doesn't let Sloperator
/// use that. Coordinates are KWin's (logical pixels: physical ones divided by the screen's scale).
/// </summary>
/// <remarks>
/// KWin gives its screenshot interface to programs a desktop file names in
/// X-KDE-DBUS-Restricted-Interfaces; Sloperator writes one for itself (<see cref="DesktopFile"/>).
/// </remarks>
internal sealed class KdeScreen(KWinScripts scripts) : IScreenCapture
{
    private readonly object _gate = new();
    private Desktop? _desktop;
    private long _desktopAt;
    private readonly Dictionary<string, nint> _handles = [];
    private readonly Dictionary<nint, string> _ids = [];
    private bool _screenshotRefused;

    /// <summary>What a script found: KWin's screens, its windows (frontmost first), the active one, the pointer.</summary>
    internal sealed record Desktop(IReadOnlyList<ScreenRect> Screens, IReadOnlyList<KWindow> Windows, string? Active, (int X, int Y)? Cursor);

    internal sealed record KWindow(string Id, string Title, ScreenRect Bounds, int Pid, string? Program);

    private const string QueryScript = """
        const order = workspace.stackingOrder || [];
        const current = workspace.currentDesktop;
        const out = { windows: [], screens: [], active: null, cursor: null };
        if (workspace.cursorPos) out.cursor = { x: workspace.cursorPos.x, y: workspace.cursorPos.y };
        for (const s of (workspace.screens || [])) out.screens.push({ x: s.geometry.x, y: s.geometry.y, w: s.geometry.width, h: s.geometry.height });
        const active = workspace.activeWindow || workspace.activeClient;
        if (active) out.active = String(active.internalId);
        for (let i = order.length - 1; i >= 0; i--) {
            const w = order[i];
            if (!w || w.deleted || w.minimized || !(w.normalWindow || w.dialog) || w.skipTaskbar) continue;
            if (!w.onAllDesktops && w.desktops && current && !w.desktops.some(d => d === current || (d && current && d.id === current.id))) continue;
            const g = w.frameGeometry;
            out.windows.push({ id: String(w.internalId), title: w.caption || "", x: g.x, y: g.y, w: g.width, h: g.height, pid: w.pid || 0 });
        }
        reply(out);
        """;

    /// <summary>The desktop as KWin has it now; asked again after 150 ms, as one run of a script takes about that.</summary>
    internal Desktop Query(bool fresh = false)
    {
        lock (_gate)
        {
            if (!fresh && _desktop is not null && Environment.TickCount64 - _desktopAt < 150)
                return _desktop;
            var node = scripts.Run(QueryScript) as JsonObject ?? throw new InvalidOperationException("KWin's script gave nothing back.");
            var screens = (node["screens"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(s => new ScreenRect(Int(s["x"]), Int(s["y"]), Int(s["w"]), Int(s["h"]))).Where(r => r.Width > 0 && r.Height > 0).ToList();
            var windows = (node["windows"] as JsonArray ?? []).OfType<JsonObject>().Select(w =>
            {
                var pid = Int(w["pid"]);
                return new KWindow((string?)w["id"] ?? "", (string?)w["title"] ?? "",
                    new ScreenRect(Int(w["x"]), Int(w["y"]), Int(w["w"]), Int(w["h"])), pid, pid > 0 ? X11.X11Screen.ProgramOf(pid) : null);
            }).ToList();
            (int, int)? cursor = node["cursor"] is JsonObject c ? (Int(c["x"]), Int(c["y"])) : null;
            _desktop = new Desktop(screens, windows, (string?)node["active"], cursor);
            _desktopAt = Environment.TickCount64;
            return _desktop;
        }

        static int Int(JsonNode? n) => n is JsonValue v ? (int)Math.Round(v.GetValue<double>()) : 0;
    }

    public IReadOnlyList<ScreenRect> GetScreens()
    {
        var screens = Query().Screens;
        // KWin lists the screen the pointer is on first in some versions: put the one at 0,0 first, then left to right.
        return screens.OrderByDescending(s => s.X == 0 && s.Y == 0).ThenBy(s => s.X).ThenBy(s => s.Y).ToList();
    }

    /// <summary>All screens together, KWin's workspace.</summary>
    internal ScreenRect Bounds()
    {
        var screens = Query().Screens;
        if (screens.Count == 0)
            return new ScreenRect(0, 0, 1920, 1080);
        int left = screens.Min(s => s.X), top = screens.Min(s => s.Y);
        return new ScreenRect(left, top, screens.Max(s => s.X + s.Width) - left, screens.Max(s => s.Y + s.Height) - top);
    }

    public IReadOnlyList<ScreenWindow> GetWindows() =>
        Query().Windows.Where(w => w.Pid != Environment.ProcessId && w.Title.Length > 0).Select(ToScreenWindow).ToList();

    /// <summary>Sloperator's own windows, frontmost first.</summary>
    internal IReadOnlyList<ScreenWindow> OwnWindows() =>
        Query().Windows.Where(w => w.Pid == Environment.ProcessId).Select(ToScreenWindow).ToList();

    private ScreenWindow ToScreenWindow(KWindow w)
    {
        lock (_gate)
        {
            if (!_handles.TryGetValue(w.Id, out var handle))
            {
                handle = _handles.Count + 1;
                _handles[w.Id] = handle;
                _ids[handle] = w.Id;
            }
            return new ScreenWindow(w.Title, w.Bounds, handle, w.Program);
        }
    }

    internal string? IdOf(nint handle)
    {
        lock (_gate)
            return _ids.GetValueOrDefault(handle);
    }

    public void BringToFront(ScreenWindow window)
    {
        if (IdOf(window.Handle) is not { } id)
            return;
        Act(id, "if (workspace.raiseWindow) workspace.raiseWindow(w); else { const above = w.keepAbove; w.keepAbove = true; w.keepAbove = above; }");
        Thread.Sleep(100);
    }

    /// <summary>Runs <paramref name="action"/> on the window with KWin's id <paramref name="id"/> (as <c>w</c>).</summary>
    internal void Act(string id, string action)
    {
        scripts.Run($$"""
            const list = workspace.windowList ? workspace.windowList() : workspace.clientList();
            const w = list.find(x => String(x.internalId) === {{System.Text.Json.JsonSerializer.Serialize(id, Json.Default.String)}});
            if (w) { {{action}} }
            reply(!!w);
            """);
        lock (_gate)
            _desktop = null;
    }

    public RawImage Capture(ScreenRect region, bool includeCursor)
    {
        var bounds = Bounds();
        var whole = Workspace(includeCursor, bounds);
        // The region in the workspace picture, which starts at the workspace's corner.
        int x = Math.Clamp(region.X - bounds.X, 0, whole.Width), y = Math.Clamp(region.Y - bounds.Y, 0, whole.Height);
        int w = Math.Min(region.Width, whole.Width - x), h = Math.Min(region.Height, whole.Height - y);
        if (w <= 0 || h <= 0)
            return new RawImage(region.Width, region.Height, new byte[region.Width * region.Height * 4]);
        return x == 0 && y == 0 && w == whole.Width && h == whole.Height ? whole : whole.Crop(x, y, w, h);
    }

    /// <summary>A picture of the whole workspace, at its logical size.</summary>
    private RawImage Workspace(bool includeCursor, ScreenRect bounds)
    {
        RawImage? picture = null;
        if (!_screenshotRefused)
        {
            // Refused (no desktop file that allows it), or not there (KWin compositing without OpenGL
            // has no screenshot interface): Spectacle from then on.
            try { picture = FromKWin(includeCursor); }
            catch (DBusErrorReplyException)
            {
                _screenshotRefused = true;
            }
        }
        picture ??= FromSpectacle(includeCursor);
        return picture.Width == bounds.Width && picture.Height == bounds.Height ? picture : Resize(picture, bounds.Width, bounds.Height);
    }

    private static unsafe RawImage FromKWin(bool includeCursor)
    {
        var fds = stackalloc int[2];
        if (Libc.Pipe2(fds, Libc.O_CLOEXEC) != 0)
            throw new IOException("Can't make a pipe for KWin's screenshot.");
        using var read = new SafeFileHandle(fds[0], ownsHandle: true);
        var write = new SafeFileHandle(fds[1], ownsHandle: true);
        // KWin writes the pixels after it answers, and blocks once the pipe is full: read as it writes.
        var pixels = Task.Run(() =>
        {
            using var stream = new FileStream(read, FileAccess.Read, 1 << 16);
            using var all = new MemoryStream();
            stream.CopyTo(all);
            return all.ToArray();
        });
        Dictionary<string, VariantValue> results;
        try
        {
            results = SessionBus.Call("org.kde.KWin", "/org/kde/KWin/ScreenShot2", "org.kde.KWin.ScreenShot2", "CaptureWorkspace", "a{sv}h",
                (ref MessageWriter w) =>
                {
                    var dict = w.WriteDictionaryStart();
                    w.WriteDictionaryEntryStart();
                    w.WriteString("include-cursor");
                    w.WriteVariantBool(includeCursor);
                    w.WriteDictionaryEntryStart();
                    w.WriteString("native-resolution");
                    w.WriteVariantBool(false);
                    w.WriteDictionaryEnd(dict);
                    w.WriteHandle(write);
                },
                m => m.GetBodyReader().ReadDictionaryOfStringToVariantValue());
        }
        finally
        {
            // Sloperator's end of the pipe closed, so the read ends where KWin's writing does.
            write.Dispose();
        }
        if (!pixels.Wait(TimeSpan.FromSeconds(10)))
            throw new TimeoutException("KWin's screenshot didn't come.");
        var data = pixels.Result;
        var width = (int)results["width"].GetUInt32();
        var height = (int)results["height"].GetUInt32();
        var stride = (int)results["stride"].GetUInt32();
        var format = results.TryGetValue("format", out var f) ? f.GetUInt32() : 6u;
        // QImage's RGB32, ARGB32 and ARGB32_Premultiplied are BGRA in memory on a little-endian PC.
        if (format is not (4 or 5 or 6))
            throw new NotSupportedException($"KWin's screenshot came in QImage format {format}.");
        var bgra = new byte[width * height * 4];
        for (var row = 0; row < height && row * stride + width * 4 <= data.Length; row++)
            Buffer.BlockCopy(data, row * stride, bgra, row * width * 4, width * 4);
        if (format == 4)
            for (var i = 3; i < bgra.Length; i += 4)
                bgra[i] = 255;
        return new RawImage(width, height, bgra);
    }

    private static RawImage FromSpectacle(bool includeCursor)
    {
        var file = Path.Combine(Path.GetTempPath(), $"sloperator-shot-{Guid.NewGuid():N}.png");
        var psi = new ProcessStartInfo("spectacle") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "--background", "--nonotify", "--fullscreen", "--output", file })
            psi.ArgumentList.Add(arg);
        if (includeCursor)
            psi.ArgumentList.Add("--pointer");
        try
        {
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Spectacle didn't start.");
            if (!process.WaitForExit(15_000))
            {
                process.Kill();
                throw new TimeoutException("Spectacle took more than 15 s for a screenshot.");
            }
            if (!File.Exists(file))
                throw new InvalidOperationException("Spectacle made no screenshot: " + process.StandardError.ReadToEnd().Trim());
            using var bitmap = SKBitmap.Decode(file) ?? throw new InvalidOperationException("Spectacle's screenshot can't be read.");
            return ToRaw(bitmap);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException(
                "Can't take a screenshot: KWin doesn't let Sloperator use its screenshot interface and Spectacle isn't installed (sudo apt install kde-spectacle).");
        }
        finally
        {
            try { File.Delete(file); }
            catch (IOException) { }
        }
    }

    private static RawImage ToRaw(SKBitmap bitmap)
    {
        using var bgra = bitmap.ColorType == SKColorType.Bgra8888 ? null : bitmap.Copy(SKColorType.Bgra8888);
        var source = bgra ?? bitmap;
        var bytes = new byte[source.Width * source.Height * 4];
        var stride = source.RowBytes;
        var pixels = source.GetPixelSpan();
        for (var row = 0; row < source.Height; row++)
            pixels.Slice(row * stride, source.Width * 4).CopyTo(bytes.AsSpan(row * source.Width * 4));
        return new RawImage(source.Width, source.Height, bytes);
    }

    private static unsafe RawImage Resize(RawImage image, int width, int height)
    {
        fixed (byte* p = image.Bgra)
        {
            using var source = new SKBitmap();
            source.InstallPixels(new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Premul), (nint)p, image.Stride);
            using var resized = source.Resize(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), new SKSamplingOptions(SKCubicResampler.Mitchell));
            return ToRaw(resized);
        }
    }

    /// <summary>
    /// The desktop file that lets Sloperator use KWin's screenshot interface without asking: KWin
    /// looks for the program's executable among the desktop files' Exec lines.
    /// </summary>
    internal static class DesktopFile
    {
        public static void Ensure()
        {
            if (Environment.ProcessPath is not { } exe || Path.GetFileNameWithoutExtension(exe) is "dotnet")
                return;
            var share = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } data ? data
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            var dir = Path.Combine(share, "applications");
            var file = Path.Combine(dir, "dev.sloperator.Sloperator.desktop");
            // KDE's task manager shows the icon of the desktop file it matches a window to, not the window's own.
            var icon = Icon(Path.Combine(share, "icons", "hicolor", "256x256", "apps", "dev.sloperator.Sloperator.png")) ?? "utilities-terminal";
            var text = $"""
                [Desktop Entry]
                Type=Application
                Name=Sloperator
                Exec="{exe}"
                Icon={icon}
                Terminal=false
                Categories=Utility;
                X-KDE-DBUS-Restricted-Interfaces=org.kde.KWin.ScreenShot2
                """;
            try
            {
                if (File.Exists(file) && File.ReadAllText(file) == text)
                    return;
                Directory.CreateDirectory(dir);
                File.WriteAllText(file, text);
                // KDE reads desktop files from its cache (sycoca), which didn't notice the new one by
                // itself: the task manager went on showing the old icon until it was rebuilt.
                foreach (var tool in new[] { "kbuildsycoca6", "kbuildsycoca5" })
                {
                    if (!LinuxPlatform.OnPath(tool))
                        continue;
                    try { Process.Start(new ProcessStartInfo(tool) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })?.Dispose(); }
                    catch (System.ComponentModel.Win32Exception) { }
                    break;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>Sloperator's icon (the app's 256 px PNG, built in) written to <paramref name="path"/>; null where it can't be.</summary>
        private static string? Icon(string path)
        {
            try
            {
                using var stream = typeof(DesktopFile).Assembly.GetManifestResourceStream("Sloperator.Linux.icon.png");
                if (stream is null)
                    return null;
                using var bytes = new MemoryStream();
                stream.CopyTo(bytes);
                if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes.ToArray()))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path, bytes.ToArray());
                }
                return path;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }
}
