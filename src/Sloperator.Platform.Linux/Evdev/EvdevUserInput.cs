using System.Collections.Concurrent;
using Sloperator.Core.Platform;
using static Sloperator.Platform.Linux.InputCodes;

namespace Sloperator.Platform.Linux.Evdev;

/// <summary>
/// The user's own mouse and keyboard, from the kernel's devices (<see cref="EvdevHub"/>), while a
/// run watches. Locked, the keyboards (and with <c>mouse</c> the mice) are grabbed: what the user
/// does goes nowhere, but Pause, which ends the lock and still reaches the stop key.
/// </summary>
/// <remarks>
/// A key held down when the lock starts would have its release grabbed too, and the desktop would
/// take it for stuck down; so the lock waits a moment for held keys to be let go, and leaves the
/// keyboards alone if they aren't.
/// </remarks>
internal sealed class EvdevUserInput(Func<bool> pointerOnSloperator) : IUserInput
{
    private readonly object _gate = new();
    private IDisposable? _listening;
    private int _watchers;
    private long _lastInput = Environment.TickCount64;
    private long _presses;
    private readonly ConcurrentDictionary<ushort, long> _held = new();
    private IDisposable? _grab;

    public IDisposable Watch()
    {
        lock (_gate)
        {
            if (_watchers++ == 0)
                _listening = EvdevHub.Instance.Listen(OnEvent);
        }
        return new Unwatch(this);
    }

    private sealed class Unwatch(EvdevUserInput input) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0)
                return;
            lock (input._gate)
            {
                if (--input._watchers == 0)
                {
                    input._listening?.Dispose();
                    input._listening = null;
                }
            }
        }
    }

    private void OnEvent(InputEvent ev)
    {
        switch (ev.Type)
        {
            case EV_KEY:
                Volatile.Write(ref _lastInput, Environment.TickCount64);
                if (ev.Value == 1)
                {
                    _held[ev.Code] = Environment.TickCount64;
                    Interlocked.Increment(ref _presses);
                    // Pause ends a lock, as on Windows; the stop key sees it as well.
                    if (ev.Code == KEY_PAUSE)
                        EndLock();
                }
                else if (ev.Value == 0)
                {
                    _held.TryRemove(ev.Code, out _);
                }
                break;
            case EV_REL:
                Volatile.Write(ref _lastInput, Environment.TickCount64);
                if (ev.Code is REL_WHEEL or REL_HWHEEL)
                    Interlocked.Increment(ref _presses);
                break;
            case EV_ABS:
                Volatile.Write(ref _lastInput, Environment.TickCount64);
                break;
        }
    }

    public TimeSpan SinceLastInput => TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64 - Volatile.Read(ref _lastInput)));

    public bool Holding => !_held.IsEmpty;

    public bool OnSloperator => pointerOnSloperator();

    public long Presses => Interlocked.Read(ref _presses);

    public IDisposable Lock(bool mouse = true)
    {
        // Held keys let go of first, for half a second at most (see the remarks).
        for (var waited = 0; Holding && waited < 500; waited += 20)
            Thread.Sleep(20);
        if (Holding)
            return Nothing.Instance;
        lock (_gate)
        {
            _grab?.Dispose();
            _grab = EvdevHub.Instance.Grab(mouse);
            return new Unlock(this, _grab);
        }
    }

    private void EndLock()
    {
        lock (_gate)
        {
            _grab?.Dispose();
            _grab = null;
        }
    }

    private sealed class Unlock(EvdevUserInput input, IDisposable grab) : IDisposable
    {
        public void Dispose()
        {
            lock (input._gate)
            {
                grab.Dispose();
                if (ReferenceEquals(input._grab, grab))
                    input._grab = null;
            }
        }
    }

    private sealed class Nothing : IDisposable
    {
        public static readonly Nothing Instance = new();
        public void Dispose() { }
    }
}
