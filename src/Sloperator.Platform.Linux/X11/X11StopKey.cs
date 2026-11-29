using Sloperator.Core.Platform;
using static Sloperator.Platform.Linux.X11.Xlib;

namespace Sloperator.Platform.Linux.X11;

/// <summary>
/// Pause/Break as a system-wide stop on X11, by a passive grab of the key on the root window, on a
/// connection and thread of its own. It is used where the keyboards can't be read directly (see
/// <see cref="Evdev.EvdevStopKey"/>); unlike there, a press is always swallowed, stop or not.
/// </summary>
internal sealed class X11StopKey : IStopKey
{
    public IDisposable Watch(Func<bool> onPressed, Func<bool>? onShiftPressed = null) => new Grab(onPressed, onShiftPressed);

    private sealed unsafe class Grab : IDisposable
    {
        private readonly Func<bool> _onPressed;
        private readonly Func<bool>? _onShiftPressed;
        private volatile bool _stopped;
        private readonly Thread _thread;

        public Grab(Func<bool> onPressed, Func<bool>? onShiftPressed)
        {
            _onPressed = onPressed;
            _onShiftPressed = onShiftPressed;
            _thread = new Thread(Run) { IsBackground = true, Name = "Sloperator stop key" };
            _thread.Start();
        }

        private void Run()
        {
            var display = Open();
            try
            {
                var root = XDefaultRootWindow(display);
                var code = XKeysymToKeycode(display, XStringToKeysym("Pause"));
                if (code == 0)
                    return;
                // With and without Caps Lock and Num Lock, which X11 counts as modifiers; with Shift
                // (the end of a wait) and Ctrl (Ctrl+Pause, which is Break).
                uint[] locks = [0, LockMask, Mod2Mask, LockMask | Mod2Mask];
                uint[] mods = [0, ShiftMask, 4 /* ControlMask */];
                foreach (var m in mods)
                    foreach (var l in locks)
                        XGrabKey(display, code, m | l, root, False, GrabModeAsync, GrabModeAsync);
                XSync(display, False);

                var fd = XConnectionNumber(display);
                var ev = stackalloc byte[XEventSize];
                while (!_stopped)
                {
                    var poll = new Libc.PollFd { Fd = fd, Events = Libc.POLLIN };
                    if (XPending(display) == 0 && Libc.Poll(&poll, 1, 200) <= 0)
                        continue;
                    while (XPending(display) > 0)
                    {
                        XNextEvent(display, ev);
                        if (*(int*)ev != KeyPress)
                            continue;
                        var state = *(uint*)(ev + 80);
                        if ((state & ShiftMask) != 0 && _onShiftPressed is { } shifted)
                            shifted();
                        else
                            _onPressed();
                    }
                }
                foreach (var m in mods)
                    foreach (var l in locks)
                        XUngrabKey(display, code, m | l, root);
            }
            finally
            {
                XCloseDisplay(display);
            }
        }

        public void Dispose() => _stopped = true;
    }
}
