using Sloperator.Core.Platform;

namespace Sloperator.Platform.Linux.X11;

/// <summary>
/// Keeps Sloperator's windows out of the agent's way on X11: one a click lands on goes below the
/// other windows for that action, and the keyboard focus goes from it to the window under it.
/// </summary>
internal sealed class X11HostWindow(X11Screen screen) : IHostWindow
{
    public IDisposable StepAside(params (int X, int Y)[] points)
    {
        var moved = screen.OwnWindows().Where(w => points.Any(p => w.Bounds.Contains(p.X, p.Y))).Select(w => w.Handle).ToList();
        if (moved.Count == 0)
            return Restore.None;
        foreach (var window in moved)
            screen.Restack(window, above: false);
        Thread.Sleep(60); // the window under it becomes the one the click lands on
        return new Restore(screen, moved);
    }

    public void YieldFocus()
    {
        var active = screen.ActiveWindow();
        if (active == 0 || !screen.IsOwn(active))
            return;
        // The frontmost window that isn't Sloperator's: from a chat window, keys went into another one.
        if (screen.GetWindows() is [var next, ..])
        {
            screen.Activate(next.Handle);
            Thread.Sleep(60);
        }
    }

    private sealed class Restore(X11Screen screen, List<nint> windows) : IDisposable
    {
        public static readonly IDisposable None = new Restore(null!, []);

        public void Dispose()
        {
            if (windows.Count == 0)
                return;
            // A moment for the target to react (open a menu, take focus) before Sloperator comes back on top.
            Thread.Sleep(150);
            for (var i = windows.Count - 1; i >= 0; i--)
                screen.Restack(windows[i], above: true);
        }
    }
}
