using System.Runtime.InteropServices;
using System.Text;
using static Sloperator.Platform.Linux.InputCodes;

namespace Sloperator.Platform.Linux.Evdev;

/// <summary>
/// The user's keyboards and mice as the kernel reports them (/dev/input/event*), read on a thread of
/// its own while anything listens: below X11 and Wayland alike, so the same code sees the user's
/// input, and can lock it out (EVIOCGRAB), under both. Reading them takes membership of the
/// "input" group. Sloperator's own virtual devices (<see cref="Uinput.UinputInput"/>) are left out,
/// so the agent's input never counts as the user's.
/// </summary>
internal sealed unsafe class EvdevHub
{
    public static readonly EvdevHub Instance = new();

    /// <summary>The name Sloperator's own uinput devices start with.</summary>
    public const string OwnDevicePrefix = "Sloperator virtual";

    private readonly object _gate = new();
    private readonly List<Action<InputEvent>> _listeners = [];
    private readonly Dictionary<string, Device> _devices = [];
    private Thread? _thread;
    private bool _grabKeyboards, _grabMice;

    private sealed record Device(string Path, int Fd, bool Keyboard, bool Mouse);

    /// <summary>Whether any keyboard or mouse can be read: Sloperator runs in the "input" group (or as root).</summary>
    public static bool Available => Directory.Exists("/dev/input")
        && Directory.EnumerateFiles("/dev/input", "event*").Any(p => Libc.Access(p, Libc.R_OK) == 0);

    /// <summary>Calls <paramref name="listener"/> (on the hub's thread) for every event of the user's devices until disposed.</summary>
    public IDisposable Listen(Action<InputEvent> listener)
    {
        lock (_gate)
        {
            _listeners.Add(listener);
            if (_thread is null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "Sloperator input devices" };
                _thread.Start();
            }
        }
        return new Unlisten(this, listener);
    }

    private sealed class Unlisten(EvdevHub hub, Action<InputEvent> listener) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
                lock (hub._gate)
                    hub._listeners.Remove(listener);
        }
    }

    /// <summary>
    /// Takes the user's keyboards (and mice, with <paramref name="mice"/>) for Sloperator alone until
    /// disposed: what they do then goes to nothing but the listeners.
    /// </summary>
    public IDisposable Grab(bool mice)
    {
        lock (_gate)
        {
            _grabKeyboards = true;
            _grabMice = mice;
            foreach (var d in _devices.Values)
                ApplyGrab(d);
        }
        return new Ungrab(this);
    }

    private sealed class Ungrab(EvdevHub hub) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0)
                return;
            lock (hub._gate)
            {
                hub._grabKeyboards = hub._grabMice = false;
                foreach (var d in hub._devices.Values)
                    hub.ApplyGrab(d);
            }
        }
    }

    private void ApplyGrab(Device d)
    {
        var grab = d.Keyboard && _grabKeyboards || d.Mouse && !d.Keyboard && _grabMice;
        Libc.Ioctl(d.Fd, EVIOCGRAB, grab ? 1 : 0);
    }

    private void Run()
    {
        var buffer = new byte[InputEventSize * 64];
        var lastScan = 0L;
        while (true)
        {
            List<Action<InputEvent>> listeners;
            Device[] devices;
            lock (_gate)
            {
                if (_listeners.Count == 0)
                {
                    foreach (var d in _devices.Values)
                        Libc.Close(d.Fd);
                    _devices.Clear();
                    _thread = null;
                    return;
                }
                // Devices plugged in later (a USB mouse) are picked up every two seconds.
                if (Environment.TickCount64 - lastScan > 2000)
                {
                    Scan();
                    lastScan = Environment.TickCount64;
                }
                listeners = [.. _listeners];
                devices = [.. _devices.Values];
            }
            if (devices.Length == 0)
            {
                Thread.Sleep(500);
                continue;
            }

            var polls = new Libc.PollFd[devices.Length];
            for (var i = 0; i < devices.Length; i++)
                polls[i] = new Libc.PollFd { Fd = devices[i].Fd, Events = Libc.POLLIN };
            int ready;
            fixed (Libc.PollFd* p = polls)
                ready = Libc.Poll(p, (nuint)polls.Length, 250);
            if (ready <= 0)
                continue;
            for (var i = 0; i < devices.Length; i++)
            {
                if ((polls[i].Revents & Libc.POLLIN) == 0)
                {
                    // POLLERR / POLLHUP: unplugged.
                    if (polls[i].Revents != 0)
                        Drop(devices[i]);
                    continue;
                }
                nint read;
                fixed (byte* p = buffer)
                    read = Libc.Read(devices[i].Fd, p, buffer.Length);
                if (read <= 0)
                {
                    if (Marshal.GetLastPInvokeError() is not (Libc.EAGAIN or Libc.EINTR))
                        Drop(devices[i]);
                    continue;
                }
                for (var at = 0; at + InputEventSize <= read; at += InputEventSize)
                {
                    var ev = MemoryMarshal.Read<InputEvent>(buffer.AsSpan(at, InputEventSize));
                    foreach (var listener in listeners)
                    {
                        try { listener(ev); }
                        catch (Exception) { /* a listener's fault never stops the others */ }
                    }
                }
            }
        }
    }

    private void Drop(Device d)
    {
        lock (_gate)
        {
            if (_devices.Remove(d.Path))
                Libc.Close(d.Fd);
        }
    }

    /// <summary>Opens the keyboards and mice not open yet; the rest (power buttons, Sloperator's own devices) are left alone.</summary>
    private void Scan()
    {
        if (!Directory.Exists("/dev/input"))
            return;
        foreach (var path in Directory.EnumerateFiles("/dev/input", "event*"))
        {
            if (_devices.ContainsKey(path))
                continue;
            var fd = Libc.Open(path, Libc.O_RDONLY | Libc.O_NONBLOCK | Libc.O_CLOEXEC);
            if (fd < 0)
                continue;
            var name = Name(fd);
            var keys = Bits(fd, EV_KEY, KEY_MAX);
            var keyboard = Has(keys, KEY_A); // a letter: a keyboard, not a power button or a lid switch
            var mouse = Has(keys, BTN_LEFT);
            if (name.StartsWith(OwnDevicePrefix, StringComparison.Ordinal) || !keyboard && !mouse)
            {
                Libc.Close(fd);
                continue;
            }
            var device = new Device(path, fd, keyboard, mouse);
            _devices[path] = device;
            ApplyGrab(device);
        }
    }

    private static string Name(int fd)
    {
        var buffer = stackalloc byte[256];
        var length = Libc.Ioctl(fd, EVIOCGNAME(256), buffer);
        return length > 0 ? Encoding.UTF8.GetString(buffer, Math.Max(0, length - 1)) : "";
    }

    private static byte[] Bits(int fd, int type, int max)
    {
        var bits = new byte[max / 8 + 1];
        fixed (byte* p = bits)
            Libc.Ioctl(fd, EVIOCGBIT(type, bits.Length), p);
        return bits;
    }

    private static bool Has(byte[] bits, int code) => code / 8 < bits.Length && (bits[code / 8] & (1 << (code % 8))) != 0;
}
