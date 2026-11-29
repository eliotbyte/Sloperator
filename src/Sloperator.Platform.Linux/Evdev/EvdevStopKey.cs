using Sloperator.Core.Platform;
using static Sloperator.Platform.Linux.InputCodes;

namespace Sloperator.Platform.Linux.Evdev;

/// <summary>
/// Pause/Break as a system-wide stop, read from the user's keyboards (<see cref="EvdevHub"/>), so
/// it works under X11 and Wayland alike, whatever window has focus. Sloperator's own key presses
/// come from its own virtual device, which the hub leaves out, so the agent never stops itself.
/// The key still reaches the focused window: the kernel's devices can be read or taken whole, not
/// a key at a time.
/// </summary>
internal sealed class EvdevStopKey : IStopKey
{
    public IDisposable Watch(Func<bool> onPressed, Func<bool>? onShiftPressed = null)
    {
        var shifts = new HashSet<ushort>();
        return EvdevHub.Instance.Listen(ev =>
        {
            if (ev.Type != EV_KEY)
                return;
            if (ev.Code is KEY_LEFTSHIFT or KEY_RIGHTSHIFT)
            {
                lock (shifts)
                {
                    if (ev.Value == 0) shifts.Remove(ev.Code);
                    else shifts.Add(ev.Code);
                }
                return;
            }
            if (ev.Code != KEY_PAUSE || ev.Value != 1)
                return;
            bool shifted;
            lock (shifts)
                shifted = shifts.Count > 0;
            if (shifted && onShiftPressed is not null)
                onShiftPressed();
            else
                onPressed();
        });
    }
}
